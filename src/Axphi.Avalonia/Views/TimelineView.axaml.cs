using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit.Rendering;
using Axphi.Controls.Expressions;
using Axphi.Presentation.Timeline;

namespace Axphi.Views;

/// <summary>
/// 时间线面板: 组合时间尺、轨道头、关键帧区域三个自绘控件, 同步滚动条,
/// 管理浮动输入框 (改名、输入数值、编辑表达式) 和右键菜单。
/// </summary>
public partial class TimelineView : UserControl, ITimelineHost
{
    /// <summary>吸附细分 (每拍几份): 只有 2 的幂。三连音等连音用拍号行 / 拍尺右键的"变成连音"生成派生尺子。</summary>
    private static readonly int[] Divisions = [1, 2, 4, 8, 16, 32];

    private TimelineViewModel? _vm;
    private bool _syncingScroll;
    private Action<string>? _commitEdit;

    /// <summary>正在编辑表达式的属性行 (null 表示没有在编辑)。</summary>
    private PropertyRow? _exprRow;

    /// <summary>正在编辑的关键帧表达式 (null 表示没有在编辑)。和 <see cref="_exprRow"/> 最多一个不为 null。</summary>
    private KeyframeExpressionEdit? _kfEdit;

    private bool IsEditingExpression => _exprRow is not null || _kfEdit is not null;

    public TimelineView()
    {
        InitializeComponent();

        GraphArea.SizeChanged += (_, e) => _vm?.SetViewport(e.NewSize.Width, e.NewSize.Height);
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

        ParentSearch.TextChanged += (_, _) => { if (ParentPicker.IsOpen) FilterParents(); };
        ParentSearch.AddHandler(KeyDownEvent, ParentKey, RoutingStrategies.Tunnel);
        ParentList.AddHandler(KeyDownEvent, ParentKey, RoutingStrategies.Tunnel);
        ParentList.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left || e.Source is not Control c) return;
            if ((c as ListBoxItem ?? c.FindAncestorOfType<ListBoxItem>())?.DataContext is ParentChoice item)
                ChooseParent(item, e.KeyModifiers);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        ParentPicker.Closed += (_, _) => { _parents = []; ParentList.ItemsSource = null; };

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

        SetUpExpressionEditor();
        SetUpBpmRampEditors();

        AddHandler(KeyDownEvent, OnKeyDownTunnel, RoutingStrategies.Tunnel);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null)
        {
            _vm.Invalidated -= OnInvalidated;
            if (ReferenceEquals(_vm.Host, this)) _vm.Host = null;
        }
        ParentPicker.IsOpen = false;
        CancelExpressionEdit();
        HideStepsBox();
        RampEditor.IsVisible = false;
        _vm = DataContext as TimelineViewModel;
        Ruler.ViewModel = Header.ViewModel = Graph.ViewModel = Curves.ViewModel = RampPopup.ViewModel = _vm;
        if (_vm is null) return;

        _vm.HeaderWidth = Root.ColumnDefinitions[0].Width.Value;
        _vm.Invalidated += OnInvalidated;
        _vm.Host = this;
        ExprHelp.Text = TimelineViewModel.ExpressionHelp;
        SnapToggle.IsChecked = _vm.Snapper.Enabled;
        DivisionCombo.SelectedIndex = Array.IndexOf(Divisions, _vm.Snapper.BeatDivision);
        if (GraphArea.Bounds.Width > 0) _vm.SetViewport(GraphArea.Bounds.Width, GraphArea.Bounds.Height);
        SyncScrollBars();
    }

    private void OnInvalidated(object? sender, EventArgs e)
    {
        SyncScrollBars();
        PlaceExpressionEditor();
        SyncBpmRampEditor();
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

    void ITimelineHost.EditName(TimelineRow row)
    {
        if (_vm is null) return;
        var l = _vm.Layout;
        double x = l.NameX(row.Depth) - 4;
        ShowEditBox(x, row, _vm.HeaderWidth - x - 6, row.Name, text => _vm.Rename(row, text));
    }

    void ITimelineHost.EditValue(PropertyRow row, int comp)
    {
        if (_vm is null) return;
        int comps = ValueFormat.ScrubComponents(row.Property.ValueType);
        var (x, w) = _vm.ValueBoxOf(row, inValue: false, comp);
        bool split = _vm.SplitKeyframeAtPlayhead(row) is not null;
        // 游标在带表达式的关键帧上: 输入的是存的常量 (表达式里的 value)
        string text = _vm.ComponentText(row, _vm.EditBaseValue(row), comps == 2 ? comp : -1);
        ShowEditBox(x - 4, row, split ? w + 4 : comps == 2 && comp >= 0 ? w : _vm.HeaderWidth - x, text,
            t => _vm.TrySetValueFromText(row, t, comps == 2 ? comp : -1), fitText: true);
    }

    /// <summary>输入双向关键帧的进入值: 输入框盖在数值区左半边 (Vec2 的一个分量) 上。</summary>
    void ITimelineHost.EditInValue(PropertyRow row, int comp)
    {
        if (_vm is null || _vm.SplitKeyframeAtPlayhead(row)?.BoxedInValue is not { } current) return;
        int comps = ValueFormat.ScrubComponents(row.Property.ValueType);
        var (x, w) = _vm.ValueBoxOf(row, inValue: true, comp);
        ShowEditBox(x - 4, row, w + 4, _vm.ComponentText(row, current, comps == 2 ? comp : -1),
            t => _vm.TrySetInValueFromText(row, t, comps == 2 ? comp : -1), fitText: true);
    }

    void ITimelineHost.EditAudioValue(HeaderZone zone)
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
    void ITimelineHost.ShowPrompt(TimelinePrompt prompt)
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
        // 未改动的显示值可能已经舍入，不能写回去。拍号等提示框仍允许直接确认默认值。
        _commitEdit = row is PropertyRow or AudioRow or AudioVolumeRow
            ? value => { if (value != text) commit(value); }
            : commit;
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

    /// <summary>编辑框底边与时间线可见区域底边之间至少留的空白。</summary>
    private const double ExprEditorMargin = 4;

    /// <summary>代码编辑器 (AvaloniaEdit) 的外观与按键: 暗色语法高亮, 两个空格缩进。</summary>
    private void SetUpExpressionEditor()
    {
        var area = ExprBox.TextArea;
        area.TextView.LineTransformers.Add(new ExpressionColorizer());
        area.TextView.CurrentLineBackground = ExpressionHighlighting.CurrentLine;
        area.TextView.CurrentLineBorder = null;
        area.SelectionBrush = ExpressionHighlighting.Selection;
        area.SelectionForeground = null; // 选中的文字保持语法颜色
        area.SelectionBorder = null;
        area.Caret.CaretBrush = ExpressionHighlighting.Caret;
        var o = ExprBox.Options;
        o.ConvertTabsToSpaces = true;
        o.IndentationSize = 2;
        o.HighlightCurrentLine = true;
        o.EnableHyperlinks = false;
        o.EnableEmailHyperlinks = false;

        ExprBox.AddHandler(KeyDownEvent, OnExprBoxKeyDown, RoutingStrategies.Tunnel);
        ExprBox.TextChanged += (_, _) => UpdateExpressionSyntax();
        // 焦点在编辑器内部的 TextArea 上; 等焦点真正落定再判断是否离开了编辑框
        area.LostFocus += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (IsEditingExpression && !ExprEditor.IsKeyboardFocusWithin) CommitExpressionEdit();
        });
        // 光标移到看不见的行 (例如在底部继续输入): 时间线跟着滚动
        area.Caret.PositionChanged += (_, _) => Dispatcher.UIThread.Post(RevealExpressionCaret, DispatcherPriority.Background);
        // 编辑框高度变化 (增删行、出现语法错误): 滚动范围跟着变
        ExprEditor.SizeChanged += (_, _) => PlaceExpressionEditor();
        // 编辑框盖住了时间线: 框里滚不动时滚轮滚动时间线
        ExprEditor.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            _vm?.ScrollBy(0, -e.Delta.Y * TimelineViewModel.RowHeight * 2);
            e.Handled = true;
        }, RoutingStrategies.Bubble);
    }

    void ITimelineHost.EditExpression(ExpressionRow row)
    {
        if (_vm is null) return;
        if (IsEditingExpression) CommitExpressionEdit();
        // 提交上一个可能重建了行: 按属性重新找
        if (_vm.ExpressionRowOf(row.Property) is not { } current) return;
        _exprRow = current.PropertyRow;
        ExprTitle.IsVisible = false;
        ExprHelp.Text = TimelineViewModel.ExpressionHelp;
        OpenExpressionEditor(current.Target.ExpressionText);
    }

    /// <summary>编辑关键帧表达式: 同一个编辑框, 盖在属性行下面, 顶上一行标题说明编辑的是哪个关键帧的哪个值。</summary>
    void ITimelineHost.EditKeyframeExpression(KeyframeExpressionEdit edit)
    {
        if (_vm is null) return;
        if (IsEditingExpression) CommitExpressionEdit();
        // 提交上一个可能改掉了这个关键帧 (同一个关键帧的另一个值槽): 关键帧不在了就不打开
        if (!TimelineViewModel.ContainsKeyframe(edit.Row.Property, edit.Keyframe) || _vm.PropertyRowOf(edit.Row.Property) is not { } row) return;
        _kfEdit = edit with { Row = row };
        ExprTitle.Text = _vm.KeyframeExpressionTitle(_kfEdit);
        ExprTitle.IsVisible = true;
        ExprHelp.Text = TimelineViewModel.KeyframeExpressionHelp;
        OpenExpressionEditor(TimelineViewModel.KeyframeExpressionInitialText(edit.Keyframe, edit.InSlot));
    }

    private void OpenExpressionEditor(string text)
    {
        if (_vm is null) return;
        ExprBox.Text = text;
        ExprBox.Document.UndoStack.ClearAll();
        UpdateExpressionSyntax();
        ExprEditor.IsVisible = true;
        // 先排一次版得到编辑框实际高度 (高度上限取决于帮助文字等占的高度, 所以排两次)
        for (int i = 0; i < 2; i++)
        {
            PlaceExpressionEditor();
            ExprEditor.UpdateLayout();
        }
        PlaceExpressionEditor();
        // 整个编辑框滚进可见区域 (它不会比可见区域高)
        if (IsEditingExpression && EditorAnchor() is { } anchor)
            _vm.ScrollIntoView(anchor.Top - 1, anchor.Top + ExprEditor.Bounds.Height + ExprEditorMargin);
        ExprBox.TextArea.Focus();
        ExprBox.SelectAll();
    }

    /// <summary>
    /// 编辑框的位置 (内容坐标的顶边、盖住的行高): 属性表达式盖在表达式行上; 关键帧表达式盖在属性行下面。
    /// 行或关键帧不在了 (例如被撤销) 时为 null。
    /// </summary>
    private (double Top, double RowHeight)? EditorAnchor()
    {
        if (_vm is null) return null;
        if (_exprRow is not null)
            return _vm.ExpressionRowOf(_exprRow.Property) is { } row ? (row.Top + 1, row.Height) : null;
        if (_kfEdit is { } edit)
        {
            if (!TimelineViewModel.ContainsKeyframe(edit.Row.Property, edit.Keyframe)) return null;
            return _vm.PropertyRowOf(edit.Row.Property) is { } pr ? (pr.Top + pr.Height + 1, TimelineViewModel.RowHeight) : null;
        }
        return null;
    }

    /// <summary>
    /// 编辑框盖在表达式行上 (随滚动移动); 行消失了 (例如被撤销) 就放弃编辑。
    /// 编辑框随行数长高, 但最高到整个框 (连同语法错误、帮助) 能放进时间线可见区域, 更多的行在框里滚动;
    /// 它伸出内容底部的部分计入时间线的滚动范围 (<see cref="TimelineViewModel.SetOverlayBottom"/>), 所以总能滚到看见整个框。
    /// </summary>
    private void PlaceExpressionEditor()
    {
        if (_vm is null || !IsEditingExpression) return;
        if (EditorAnchor() is not { } anchor)
        {
            CancelExpressionEdit();
            return;
        }
        var (top, rowHeight) = anchor;
        Canvas.SetLeft(ExprEditor, 3);
        Canvas.SetTop(ExprEditor, top - _vm.ScrollY);
        ExprEditor.Width = Math.Max(120, GraphArea.Bounds.Width - 6);
        ExprBox.MinHeight = Math.Max(20, rowHeight - 4);
        // 编辑器以外 (边框、语法错误、帮助) 的高度: 用上一次排版的结果, 还没排过版时估计一个
        double chrome = ExprEditor.Bounds.Height > 0 ? ExprEditor.Bounds.Height - ExprBox.Bounds.Height : 40;
        ExprBox.MaxHeight = Math.Max(ExprBox.MinHeight, _vm.ViewportHeight - chrome - 1 - ExprEditorMargin);
        if (ExprEditor.Bounds.Height > 0) _vm.SetOverlayBottom(top + ExprEditor.Bounds.Height + ExprEditorMargin);
    }

    /// <summary>
    /// 让编辑框里的光标所在行在时间线上可见 (需要时滚动时间线)。
    /// 光标行在框里滚出去了 (例如打开时全选, 光标在末尾) 时只露出框里最近的那一边, 不把时间线滚过头。
    /// </summary>
    private void RevealExpressionCaret()
    {
        if (_vm is null || !IsEditingExpression || !ExprEditor.IsVisible) return;
        var view = ExprBox.TextArea.TextView;
        var pos = ExprBox.TextArea.Caret.Position;
        double h = view.Bounds.Height;
        double top = Math.Clamp(view.GetVisualPosition(pos, VisualYPosition.LineTop).Y - view.ScrollOffset.Y, 0, h);
        double bottom = Math.Clamp(view.GetVisualPosition(pos, VisualYPosition.LineBottom).Y - view.ScrollOffset.Y, 0, h);
        if (view.TranslatePoint(new Point(0, top), GraphOverlay) is not { } a
            || view.TranslatePoint(new Point(0, bottom), GraphOverlay) is not { } b) return;
        _vm.ScrollIntoView(a.Y + _vm.ScrollY - 2, b.Y + _vm.ScrollY + 2);
    }

    private void UpdateExpressionSyntax()
    {
        if (_vm is null || !IsEditingExpression) return;
        var error = _vm.CheckExpressionSyntax(ExprBox.Text ?? string.Empty);
        ExprSyntaxError.Text = error;
        ExprSyntaxError.IsVisible = error is not null;
    }

    private void CommitExpressionEdit()
    {
        if (_vm is null || !IsEditingExpression) return;
        var (row, kf) = (_exprRow, _kfEdit);
        // 先清掉: 隐藏编辑框会再次触发失去焦点, 提交引起的重绘也不再摆放编辑框
        _exprRow = null;
        _kfEdit = null;
        HideExpressionEditor();
        string text = ExprBox.Text ?? string.Empty;
        if (row is not null) _vm.CommitExpression(row, text);
        else if (kf is not null) _vm.CommitKeyframeExpression(kf.Row.Property, kf.Keyframe, kf.InSlot, text);
        FocusGraph();
    }

    private void CancelExpressionEdit()
    {
        if (!IsEditingExpression) return;
        _exprRow = null;
        _kfEdit = null;
        HideExpressionEditor();
        FocusGraph();
    }

    private void FocusGraph()
    {
        if (Curves.IsVisible) Curves.Focus();
        else Graph.Focus();
    }

    private void HideExpressionEditor()
    {
        ExprEditor.IsVisible = false;
        _vm?.SetOverlayBottom(0);
    }

    /// <summary>Esc 取消; Ctrl+Enter 确定; Tab 也确定 (同原来的文本框: Tab 移走焦点即提交)。</summary>
    private void OnExprBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CancelExpressionEdit();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && Axphi.Input.PlatformInput.Normalize(e.KeyModifiers).HasFlag(KeyModifiers.Control))
        {
            CommitExpressionEdit();
            e.Handled = true;
        }
        else if (e.Key == Key.Tab && (e.KeyModifiers & ~KeyModifiers.Shift) == KeyModifiers.None)
        {
            CommitExpressionEdit();
            e.Handled = true;
        }
    }

    // ---------------- 菜单与按键 ----------------

    private IReadOnlyList<ParentChoice> _parents = [];

    void ITimelineHost.ShowParentMenu(LineRow row)
    {
        if (_vm is null) return;
        var l = _vm.Layout;
        ParentPicker.PlacementRect = new Rect(l.ValueX - 4, row.Top - _vm.ScrollY, l.ValueWidth + 4, row.Height);
        _parents = _vm.ParentChoices(row.Line).Where(c => c.IsEnabled).ToList();
        ParentSearch.Text = "";
        FilterParents();
        ParentPicker.IsOpen = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (!ParentPicker.IsOpen) return;
            ParentSearch.Focus();
            ParentList.ScrollIntoView(ParentList.SelectedIndex);
        });
    }

    private void FilterParents()
    {
        string query = ParentSearch.Text?.Trim() ?? "";
        var visible = _parents.Where(c => c.Matches(query)).ToList();
        ParentList.ItemsSource = visible;
        ParentList.SelectedItem = visible.FirstOrDefault(c => c.IsChecked) ?? visible.FirstOrDefault();
        ParentHint.Text = visible.Count == 0 ? "没有匹配的父级" : "↑ ↓ 选择  ·  Enter 确定  ·  Shift 反转保持方式";
    }

    private void ParentKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) ParentPicker.IsOpen = false;
        else if (e.Key == Key.Enter) ChooseParent(ParentList.SelectedItem as ParentChoice, e.KeyModifiers);
        else if (e.Key is Key.Up or Key.Down && ParentList.ItemCount > 0)
        {
            int next = ParentList.SelectedIndex + (e.Key == Key.Up ? -1 : 1);
            ParentList.SelectedIndex = Math.Clamp(next, 0, ParentList.ItemCount - 1);
            ParentList.ScrollIntoView(ParentList.SelectedIndex);
        }
        else return;
        e.Handled = true;
    }

    private void ChooseParent(ParentChoice? choice, KeyModifiers mods)
    {
        if (choice is null || _vm is null) return;
        ParentPicker.IsOpen = false;
        _vm.ParentMenuShift = mods.HasFlag(KeyModifiers.Shift);
        choice.Execute();
    }

    /// <summary>提示: 简短的在 "创建尺子" 按钮下面浮出一下, 等着确认的一直浮着 (直到 <see cref="ITimelineHost.HideNotice"/>), 警告弹出对话框。</summary>
    void ITimelineHost.ShowNotice(TimelineNotice notice)
    {
        if (notice.Level == NoticeLevel.Warning) ShowWarning(notice.Title ?? "提示", notice.Message);
        else ShowHint(notice.Message, sticky: notice.Level == NoticeLevel.Confirm);
    }

    void ITimelineHost.HideNotice()
    {
        _rulerNoticeTimer?.Stop();
        var flyout = _rulerNotice;
        _rulerNotice = null;
        flyout?.Hide();
    }

    private Flyout? _rulerNotice;
    private DispatcherTimer? _rulerNoticeTimer;

    /// <summary>
    /// 简短提示 (例如"此处不允许创建尺子"): 在 "创建尺子" 按钮下面浮出, 2 秒后消失。<paramref name="sticky"/> (等着确认): 一直浮着,
    /// 点到别处不会收起它 (点击照常传下去); 被别的原因关掉时取消等着确认的删除。
    /// </summary>
    private void ShowHint(string message, bool sticky = false)
    {
        var old = _rulerNotice;
        _rulerNotice = null;
        old?.Hide();
        _rulerNoticeTimer?.Stop();
        var text = new TextBlock { Text = message, FontSize = 12, Margin = new Thickness(2), TextWrapping = TextWrapping.Wrap, MaxWidth = 400 };
        // 宽度留在 FlyoutPresenter 的最大宽度以内 (否则右边被截掉); 前景色不设成 null: 本地值 null 会盖掉继承的前景色, 字就看不见了
        if (sticky) text.Foreground = new SolidColorBrush(Color.Parse("#FFB0A0"));
        var flyout = _rulerNotice = new Flyout
        {
            Content = text,
            Placement = PlacementMode.Bottom,
            ShowMode = FlyoutShowMode.Transient,
            OverlayDismissEventPassThrough = sticky,
        };
        if (sticky)
        {
            flyout.Closed += (_, _) =>
            {
                if (ReferenceEquals(_rulerNotice, flyout)) _vm?.RulerService.CancelDelete();
            };
        }
        flyout.ShowAt(CreateRulerButton);
        if (sticky) return;
        _rulerNoticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _rulerNoticeTimer.Tick += (_, _) =>
        {
            _rulerNoticeTimer?.Stop();
            _rulerNotice?.Hide();
        };
        _rulerNoticeTimer.Start();
    }

    /// <summary>警告 (例如设置父级时无法完全保持位置; 操作已经完成, 可以撤销): 对话框。</summary>
    private void ShowWarning(string title, string message)
    {
        if (TopLevel.GetTopLevel(this) is Window owner)
            _ = Dialogs.MessageDialog.ShowAsync(owner, title, message, ["确定"]);
    }

    private void ShowMenu(IReadOnlyList<TimelineAction> actions, bool radio, Control? target = null) =>
        new ContextMenu { ItemsSource = MenuItems(actions, radio) }.Open(target ?? Header);

    internal static List<Control> MenuItems(IReadOnlyList<TimelineAction> actions, bool radio)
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
        else if (e.Key == Key.Escape && RampEditor.IsVisible && !StepsBox.IsVisible)
        {
            // 拖动滑条时 Esc 回到拖动前; 否则关闭采样方式编辑框
            if (_vm?.IsDraggingBpmBlend == true) _vm.CancelBpmBlendDrag();
            else _vm?.CloseBpmRampEditor();
            e.Handled = true;
        }
    }

    // ---------------- BPM 曲线: 等分数输入框、采样方式编辑框 ----------------

    /// <summary>等分数输入框正在改的曲线段 (起点关键帧; 每次提交后换成新的关键帧)。</summary>
    private Core.Timing.TempoKeyframe? _stepsKey;

    /// <summary>正在由程序同步编辑框的状态 (不把控件的变化当成用户操作)。</summary>
    private bool _syncingRampEditor;

    /// <summary>正在拖动采样滑条 (按下到松开)。</summary>
    private bool _rampSliderPressed;

    private void SetUpBpmRampEditors()
    {
        // 等分数输入框: 隧道里先处理方向键 (优先于时间线、判定线编辑区的方向键)
        StepsBox.AddHandler(KeyDownEvent, OnStepsBoxKeyDown, RoutingStrategies.Tunnel);
        StepsBox.LostFocus += (_, _) => CommitStepsBox();

        RampEditorClose.Click += (_, _) => _vm?.CloseBpmRampEditor();
        RampEqual.IsCheckedChanged += (_, _) =>
        {
            if (_syncingRampEditor || RampEqual.IsChecked != true || _vm?.BpmRampEditorRamp is not { } ramp) return;
            _vm.SetBpmRampBlend(ramp.From, null);
        };
        RampBlendMode.IsCheckedChanged += (_, _) =>
        {
            if (_syncingRampEditor || RampBlendMode.IsChecked != true || _vm?.BpmRampEditorRamp is not { } ramp) return;
            _vm.SetBpmRampBlend(ramp.From, RampBlendSlider.Value / 100);
        };
        // 滑条: 按下到松开 (拖滑块或在轨道上按住拖) 是一步撤销; 键盘或单击轨道各是一步
        RampBlendSlider.AddHandler(PointerPressedEvent, (_, _) =>
        {
            if (_vm?.BpmRampEditorRamp is not { } ramp) return;
            _rampSliderPressed = true;
            _vm.BeginBpmBlendDrag(ramp.From);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        RampBlendSlider.AddHandler(PointerReleasedEvent, (_, _) => EndRampSliderDrag(), RoutingStrategies.Tunnel | RoutingStrategies.Bubble,
            handledEventsToo: true);
        RampBlendSlider.AddHandler(PointerCaptureLostEvent, (_, _) => EndRampSliderDrag(), RoutingStrategies.Bubble, handledEventsToo: true);
        RampBlendSlider.ValueChanged += (_, e) =>
        {
            RampBlendValue.Text = $"{Math.Round(e.NewValue)}%";
            if (_syncingRampEditor || _vm?.BpmRampEditorRamp is not { } ramp) return;
            if (_vm.IsDraggingBpmBlend) _vm.UpdateBpmBlendDrag(e.NewValue / 100);
            else _vm.SetBpmRampBlend(ramp.From, e.NewValue / 100);
        };

        // 点在编辑框以外的地方: 关闭它
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (RampEditor.IsVisible && e.Source is Visual v && !v.GetSelfAndVisualAncestors().Contains(RampEditor))
                _vm?.CloseBpmRampEditor();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        // 浮出小图可以伸到时间尺、尺子道上, 再往上伸出时间线面板 (盖在预览区上): 关键帧区域上方到窗口顶边有多高
        LayoutUpdated += (_, _) => SyncPopupHeadroom();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        // 小图层在窗口的浮层里, 时间线离开窗口时一起拿走 (再挂上时 SyncPopupHeadroom 会重新放进去)
        if (RampPopup.Parent is OverlayLayer overlay) overlay.Children.Remove(RampPopup);
    }

    private void SyncPopupHeadroom()
    {
        if (_vm is null) return;
        // 小图层挪到窗口的浮层里 (正方形的小图常常要伸出时间线面板, 面板会把它裁掉)
        if (RampPopup.Parent is not OverlayLayer && OverlayLayer.GetOverlayLayer(this) is { } overlay)
        {
            (RampPopup.Parent as Panel)?.Children.Remove(RampPopup);
            overlay.Children.Add(RampPopup);
        }
        if (RampPopup.Parent is not Visual host || GraphArea.TranslatePoint(default, host) is not { } p) return;
        if (RampPopup.Width != host.Bounds.Width || RampPopup.Height != host.Bounds.Height)
        {
            RampPopup.Width = host.Bounds.Width;
            RampPopup.Height = host.Bounds.Height;
        }
        double headroom = Math.Max(0, p.Y - 4);
        if (p.X == RampPopup.GraphOffsetX && p.Y == RampPopup.GraphOffsetY && headroom == _vm.PopupHeadroom) return;
        RampPopup.GraphOffsetX = p.X;
        RampPopup.GraphOffsetY = p.Y;
        _vm.PopupHeadroom = headroom;
        RampPopup.InvalidateVisual();
    }

    private void EndRampSliderDrag()
    {
        if (!_rampSliderPressed) return;
        _rampSliderPressed = false;
        _vm?.EndBpmBlendDrag();
    }

    void ITimelineHost.ShowBpmRampEditor(Core.Timing.TempoRamp? ramp)
    {
        if (ramp is null)
        {
            EndRampSliderDrag();
            RampEditor.IsVisible = false;
            return;
        }
        RampEditor.IsVisible = true;
        SyncBpmRampEditor();
    }

    /// <summary>编辑框跟着模型 (撤销、关键帧被删) 和位置 (滚动、缩放) 更新; 曲线段不在了就关掉。</summary>
    private void SyncBpmRampEditor()
    {
        if (_vm is null || !RampEditor.IsVisible) return;
        if (_vm.BpmRampEditorRamp is not { } ramp || _vm.BpmRampEditorAnchor() is not var (ax, ay))
        {
            _vm.CloseBpmRampEditor();
            RampEditor.IsVisible = false;
            return;
        }
        _syncingRampEditor = true;
        try
        {
            var k = ramp.From;
            RampEditorTitle.Text = $"采样方式 · {TimeFormat.Number(Math.Round(k.Bpm, 3))} → {TimeFormat.Number(Math.Round(ramp.To.Bpm, 3))} BPM · {ramp.Steps} 等分";
            RampEqual.IsChecked = k.Blend is null;
            RampBlendMode.IsChecked = k.Blend is not null;
            if (!_vm.IsDraggingBpmBlend && k.Blend is { } b) RampBlendSlider.Value = Math.Round(b * 100, 2);
            RampBlendValue.Text = $"{Math.Round(RampBlendSlider.Value)}%";
            RampBlendSlider.Opacity = k.Blend is null ? 0.6 : 1;
        }
        finally
        {
            _syncingRampEditor = false;
        }
        double w = RampEditor.Width;
        Canvas.SetLeft(RampEditor, Math.Clamp(ax - w / 2, 2, Math.Max(2, GraphArea.Bounds.Width - w - 2)));
        Canvas.SetTop(RampEditor, ay);
    }

    void ITimelineHost.EditBpmSteps(BpmStepsEdit edit)
    {
        if (_commitEdit is not null) CommitEdit();
        _stepsKey = edit.From;
        Canvas.SetLeft(StepsBox, edit.X);
        Canvas.SetTop(StepsBox, edit.Y - StepsBox.Height / 2);
        StepsBox.Width = edit.Width;
        StepsBox.Text = edit.Text;
        StepsBox.IsVisible = true;
        StepsBox.Focus();
        StepsBox.SelectAll();
    }

    private void OnStepsBoxKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                CommitStepsBox();
                FocusGraph();
                e.Handled = true;
                break;
            case Key.Escape:
                HideStepsBox();
                FocusGraph();
                e.Handled = true;
                break;
            case Key.Up or Key.Down:
            {
                // 方向键: 立刻 ±1 并生效 (每次一步撤销), 输入框留着可以继续按
                if (_vm is null || _stepsKey is not { } key) break;
                int current = int.TryParse(StepsBox.Text?.Trim(), out int n) ? n : key.Steps;
                int next = Math.Clamp(current + (e.Key == Key.Up ? 1 : -1), Core.Timing.TempoCurve.MinSteps, Core.Timing.TempoCurve.MaxSteps);
                if (_vm.SetBpmRampSteps(key, next) is { } nk) _stepsKey = nk;
                StepsBox.Text = next.ToString(System.Globalization.CultureInfo.InvariantCulture);
                StepsBox.SelectAll();
                e.Handled = true;
                break;
            }
        }
    }

    private void CommitStepsBox()
    {
        if (!StepsBox.IsVisible) return;
        var key = _stepsKey;
        string text = StepsBox.Text ?? string.Empty;
        HideStepsBox();
        if (_vm is not null && key is not null) _vm.TrySetBpmRampStepsFromText(key, text);
    }

    private void HideStepsBox()
    {
        _stepsKey = null;
        StepsBox.IsVisible = false;
    }
}
