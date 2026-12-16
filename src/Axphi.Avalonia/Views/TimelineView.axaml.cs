using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Avalonia.Interactivity;
using Axphi.Presentation.Timeline;

namespace Axphi.Views;

/// <summary>
/// 时间线面板: 组合时间尺、轨道头、关键帧区域三个自绘控件, 同步滚动条,
/// 管理浮动输入框 (改名、输入数值、编辑表达式) 和右键菜单。
/// </summary>
public partial class TimelineView : UserControl
{
    /// <summary>吸附细分 (每拍几份): 只有 2 的幂。三连音等连音用拍号行 / 拍尺右键的"变成连音"生成派生尺子。</summary>
    private static readonly int[] Divisions = [1, 2, 4, 8, 16, 32];

    private TimelineViewModel? _vm;
    private bool _syncingScroll;
    private Action<string>? _commitEdit;

    /// <summary>正在编辑表达式的属性行 (null 表示没有在编辑)。</summary>
    private PropertyRow? _exprRow;

    public TimelineView()
    {
        InitializeComponent();

        Graph.SizeChanged += (_, e) => _vm?.SetViewport(e.NewSize.Width, e.NewSize.Height);
        HScroll.Scroll += (_, _) => { if (!_syncingScroll) _vm?.ScrollTo(ms: HScroll.Value); };
        VScroll.Scroll += (_, _) => { if (!_syncingScroll) _vm?.ScrollTo(y: VScroll.Value); };

        DivisionCombo.ItemsSource = Divisions.Select(d => $"1/{d}").ToList();
        DivisionCombo.SelectionChanged += (_, _) =>
        {
            if (_vm is null || DivisionCombo.SelectedIndex < 0) return;
            _vm.Snapper.BeatDivision = Divisions[DivisionCombo.SelectedIndex];
            _vm.Invalidate();
        };
        SnapToggle.IsCheckedChanged += (_, _) => { if (_vm is not null) _vm.Snapper.Enabled = SnapToggle.IsChecked == true; };

        EditBox.KeyDown += OnEditBoxKeyDown;
        EditBox.LostFocus += (_, _) => CommitEdit();
        Header.ContextMenuRequested += (_, a) => { if (_vm is not null) ShowMenu(_vm.HeaderContextActions(a.Position.X, a.Position.Y), radio: false); };
        Ruler.ContextMenuRequested += (_, x) => { if (_vm is not null) ShowMenu(_vm.RulerContextActions(x), radio: false, Ruler); };
        Graph.ContextMenuRequested += (_, p) =>
        {
            if (_vm is null) return;
            if ((_vm.MeterPointContextActions(p.X, p.Y) ?? _vm.GraphContextActions(p.X, p.Y)) is { Count: > 0 } actions)
                ShowMenu(actions, radio: false, Graph);
        };

        ExprBox.AddHandler(KeyDownEvent, OnExprBoxKeyDown, RoutingStrategies.Tunnel);
        ExprBox.LostFocus += (_, _) => CommitExpressionEdit();
        ExprBox.TextChanged += (_, _) => UpdateExpressionSyntax();

        AddHandler(KeyDownEvent, OnKeyDownTunnel, RoutingStrategies.Tunnel);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null)
        {
            _vm.Invalidated -= OnInvalidated;
            _vm.RenameRequested -= OnRenameRequested;
            _vm.ValueEditRequested -= OnValueEditRequested;
            _vm.InValueEditRequested -= OnInValueEditRequested;
            _vm.AudioValueEditRequested -= OnAudioValueEditRequested;
            _vm.ParentMenuRequested -= OnParentMenuRequested;
            _vm.ExpressionEditRequested -= OnExpressionEditRequested;
            _vm.PromptRequested -= OnPromptRequested;
        }
        CancelExpressionEdit();
        _vm = DataContext as TimelineViewModel;
        Ruler.ViewModel = Header.ViewModel = Graph.ViewModel = _vm;
        if (_vm is null) return;

        _vm.HeaderWidth = Root.ColumnDefinitions[0].Width.Value;
        _vm.Invalidated += OnInvalidated;
        _vm.RenameRequested += OnRenameRequested;
        _vm.ValueEditRequested += OnValueEditRequested;
        _vm.InValueEditRequested += OnInValueEditRequested;
        _vm.AudioValueEditRequested += OnAudioValueEditRequested;
        _vm.ParentMenuRequested += OnParentMenuRequested;
        _vm.ExpressionEditRequested += OnExpressionEditRequested;
        _vm.PromptRequested += OnPromptRequested;
        ExprHelp.Text = TimelineViewModel.ExpressionHelp;
        SnapToggle.IsChecked = _vm.Snapper.Enabled;
        DivisionCombo.SelectedIndex = Array.IndexOf(Divisions, _vm.Snapper.BeatDivision);
        if (Graph.Bounds.Width > 0) _vm.SetViewport(Graph.Bounds.Width, Graph.Bounds.Height);
        SyncScrollBars();
    }

    private void OnInvalidated(object? sender, EventArgs e)
    {
        SyncScrollBars();
        PlaceExpressionEditor();
    }

    private void SyncScrollBars()
    {
        if (_vm is null) return;
        _syncingScroll = true;
        try
        {
            double viewMs = _vm.ViewportWidth / _vm.PxPerMs;
            HScroll.Minimum = _vm.MinScrollMs;
            HScroll.Maximum = Math.Max(_vm.MinScrollMs, _vm.MaxScrollMs);
            HScroll.ViewportSize = viewMs;
            HScroll.SmallChange = viewMs / 20;
            HScroll.LargeChange = viewMs * 0.9;
            HScroll.Value = _vm.ScrollMs;

            VScroll.Minimum = 0;
            VScroll.Maximum = _vm.MaxScrollY;
            VScroll.ViewportSize = _vm.ViewportHeight;
            VScroll.SmallChange = TimelineViewModel.RowHeight;
            VScroll.LargeChange = _vm.ViewportHeight * 0.9;
            VScroll.Value = _vm.ScrollY;
            VScroll.IsVisible = _vm.MaxScrollY > 0;
        }
        finally
        {
            _syncingScroll = false;
        }
    }

    // ---------------- 浮动输入框 ----------------

    private void OnRenameRequested(object? sender, TimelineRow row)
    {
        if (_vm is null) return;
        var l = _vm.Layout;
        double x = l.NameX(row.Depth) - 4;
        ShowEditBox(x, row, _vm.HeaderWidth - x - 6, row.Name, text => _vm.Rename(row, text));
    }

    private void OnValueEditRequested(object? sender, (PropertyRow Row, int Component) e)
    {
        if (_vm is null) return;
        var (row, comp) = e;
        int comps = ValueFormat.ScrubComponents(row.Property.ValueType);
        var (x, w) = _vm.ValueBoxOf(row, inValue: false, comp);
        bool split = _vm.SplitKeyframeAtPlayhead(row) is not null;
        string text = TimelineViewModel.ComponentText(row, _vm.CurrentValue(row), comps == 2 ? comp : -1);
        ShowEditBox(x - 4, row, split ? w + 4 : comps == 2 && comp >= 0 ? w : _vm.HeaderWidth - x, text,
            t => _vm.TrySetValueFromText(row, t, comps == 2 ? comp : -1), fitText: true);
    }

    /// <summary>输入双向关键帧的进入值: 输入框盖在数值区左半边 (Vec2 的一个分量) 上。</summary>
    private void OnInValueEditRequested(object? sender, (PropertyRow Row, int Component) e)
    {
        if (_vm is null || _vm.SplitKeyframeAtPlayhead(e.Row)?.BoxedInValue is not { } current) return;
        var (row, comp) = e;
        int comps = ValueFormat.ScrubComponents(row.Property.ValueType);
        var (x, w) = _vm.ValueBoxOf(row, inValue: true, comp);
        ShowEditBox(x - 4, row, w + 4, TimelineViewModel.ComponentText(row, current, comps == 2 ? comp : -1),
            t => _vm.TrySetInValueFromText(row, t, comps == 2 ? comp : -1), fitText: true);
    }

    private void OnAudioValueEditRequested(object? sender, HeaderZone zone)
    {
        if (_vm is null) return;
        bool volume = zone == HeaderZone.AudioVolume;
        // 偏移在音频行上, 音量在它展开后的音量行上
        var row = volume ? _vm.Rows.OfType<AudioVolumeRow>().FirstOrDefault() : (TimelineRow?)_vm.Rows.OfType<AudioRow>().FirstOrDefault();
        if (row is null) return;
        var l = _vm.Layout;
        var audio = _vm.Audio;
        string text = volume ? TimeFormat.Number(Math.Round(audio.Volume * 100, 1)) : TimeFormat.Number(audio.OffsetMs);
        ShowEditBox(l.ValueX - 4, row, l.ValueWidth, text, t => _vm.TrySetAudioValueFromText(zone, t), fitText: true);
    }

    /// <summary>输入拍号、连音等分数: 输入框盖在拍号行的数值上, 提示文字用工具提示显示。</summary>
    private void OnPromptRequested(object? sender, TimelinePrompt prompt)
    {
        if (_vm is null) return;
        var l = _vm.Layout;
        ShowEditBox(l.ValueX - 4, prompt.Row, l.ValueWidth, prompt.Text, prompt.Commit, fitText: true);
        ToolTip.SetTip(EditBox, prompt.Hint);
        ToolTip.SetIsOpen(EditBox, true);
    }

    /// <param name="fitText">输入数值: 输入框跟着文字宽 (最宽 <paramref name="width"/>), 不盖住旁边的分量; 否则 (改名) 占满 <paramref name="width"/>。</param>
    private void ShowEditBox(double x, TimelineRow row, double width, string text, Action<string> commit, double yOffset = 0,
        bool fitText = false)
    {
        if (_vm is null) return;
        // 输入框 (样式 TextBox.inline) 比行矮, 竖直居中在行里; 左移 4 抵消边框和内边距, 文字和原来的数值对齐
        double y = row.Top + yOffset - _vm.ScrollY + (TimelineViewModel.RowHeight - EditBox.Height) / 2;
        Canvas.SetLeft(EditBox, x);
        Canvas.SetTop(EditBox, y);
        EditBox.Width = fitText ? double.NaN : Math.Max(40, width);
        EditBox.MinWidth = fitText ? 28 : 0;
        EditBox.MaxWidth = fitText ? Math.Max(40, width) : double.PositiveInfinity;
        EditBox.Text = text;
        _commitEdit = commit;
        EditBox.IsVisible = true;
        EditBox.Focus();
        EditBox.SelectAll();
    }

    private void CommitEdit()
    {
        if (_commitEdit is not { } commit) return;
        _commitEdit = null;
        HideEditBox();
        commit(EditBox.Text ?? string.Empty);
        Header.Focus();
    }

    private void CancelEdit()
    {
        _commitEdit = null;
        HideEditBox();
        Header.Focus();
    }

    private void HideEditBox()
    {
        EditBox.IsVisible = false;
        ToolTip.SetIsOpen(EditBox, false);
        ToolTip.SetTip(EditBox, null);
    }

    private void OnEditBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { CommitEdit(); e.Handled = true; }
        else if (e.Key == Key.Escape) { CancelEdit(); e.Handled = true; }
    }

    // ---------------- 表达式编辑框 ----------------

    private void OnExpressionEditRequested(object? sender, ExpressionRow row)
    {
        if (_vm is null) return;
        if (_exprRow is not null) CommitExpressionEdit();
        // 提交上一个可能重建了行: 按属性重新找
        if (_vm.ExpressionRowOf(row.Property) is not { } current) return;
        _exprRow = current.PropertyRow;
        ExprBox.Text = current.Target.ExpressionText;
        UpdateExpressionSyntax();
        ExprEditor.IsVisible = true;
        PlaceExpressionEditor();
        ExprBox.Focus();
        ExprBox.SelectAll();
    }

    /// <summary>编辑框盖在表达式行上 (随滚动移动); 行消失了 (例如被撤销) 就放弃编辑。</summary>
    private void PlaceExpressionEditor()
    {
        if (_vm is null || _exprRow is null) return;
        if (_vm.ExpressionRowOf(_exprRow.Property) is not { } row)
        {
            CancelExpressionEdit();
            return;
        }
        Canvas.SetLeft(ExprEditor, 3);
        Canvas.SetTop(ExprEditor, row.Top - _vm.ScrollY + 1);
        ExprEditor.Width = Math.Max(120, Graph.Bounds.Width - 6);
        ExprBox.MinHeight = Math.Max(20, row.Height - 4);
    }

    private void UpdateExpressionSyntax()
    {
        if (_vm is null || _exprRow is null) return;
        var error = _vm.CheckExpressionSyntax(ExprBox.Text ?? string.Empty);
        ExprSyntaxError.Text = error;
        ExprSyntaxError.IsVisible = error is not null;
    }

    private void CommitExpressionEdit()
    {
        if (_vm is null || _exprRow is not { } row) return;
        _exprRow = null; // 先清掉: 隐藏编辑框会再次触发失去焦点, 提交引起的重绘也不再摆放编辑框
        ExprEditor.IsVisible = false;
        _vm.CommitExpression(row, ExprBox.Text ?? string.Empty);
        Graph.Focus();
    }

    private void CancelExpressionEdit()
    {
        if (_exprRow is null) return;
        _exprRow = null;
        ExprEditor.IsVisible = false;
        Graph.Focus();
    }

    private void OnExprBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CancelExpressionEdit();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            CommitExpressionEdit();
            e.Handled = true;
        }
    }

    // ---------------- 菜单与按键 ----------------

    /// <summary>
    /// 判定线行的父级下拉: "无" + 其他判定线, 当前父级打点。
    /// 像下拉框一样总在父级列的正下方、左对齐弹出 (不跟着鼠标点在哪里)。
    /// </summary>
    private void OnParentMenuRequested(object? sender, LineRow row)
    {
        if (_vm is null) return;
        var l = _vm.Layout;
        var anchor = new Rect(l.ValueX - 4, row.Top - _vm.ScrollY, l.ValueWidth + 4, row.Height);
        var menu = new ContextMenu
        {
            ItemsSource = MenuItems(_vm.ParentChoices(row.Line), radio: true),
            Placement = PlacementMode.AnchorAndGravity,
            PlacementRect = anchor,
            PlacementAnchor = PopupAnchor.BottomLeft,
            PlacementGravity = PopupGravity.BottomRight,
            MinWidth = anchor.Width,
        };
        menu.Open(Header);
    }

    private void ShowMenu(IReadOnlyList<TimelineAction> actions, bool radio, Control? target = null) =>
        new ContextMenu { ItemsSource = MenuItems(actions, radio) }.Open(target ?? Header);

    private static List<Control> MenuItems(IReadOnlyList<TimelineAction> actions, bool radio)
    {
        var items = new List<Control>();
        foreach (var a in actions)
        {
            if (a.IsSeparator) { items.Add(new Separator()); continue; }
            var mi = new MenuItem { Header = a.Header, IsEnabled = a.IsEnabled };
            if (a.Children is { } children)
            {
                // 子菜单: 当前项 (例如当前拍号) 打勾
                mi.ItemsSource = MenuItems(children, radio: children.Any(c => c.IsChecked));
                items.Add(mi);
                continue;
            }
            if (radio)
            {
                mi.ToggleType = MenuItemToggleType.Radio;
                mi.IsChecked = a.IsChecked;
            }
            var exec = a.Execute!;
            mi.Click += (_, _) => exec();
            items.Add(mi);
        }
        return items;
    }

    /// <summary>Esc 取消正在进行的拖动 (回滚)。</summary>
    private void OnKeyDownTunnel(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _vm?.IsInteracting == true)
        {
            _vm.CancelInteraction();
            e.Handled = true;
        }
    }
}
