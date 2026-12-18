using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Axphi.Input;
using Axphi.Core.Model;
using Axphi.Presentation.LineEditor;
using Axphi.Presentation.ViewModels;

namespace Axphi.Views;

public partial class MainWindow : Window
{
    private ShortcutDispatcher? _shortcuts;
    private bool _closeConfirmed;

    public MainWindow()
    {
        InitializeComponent();
        // 冒泡阶段处理快捷键: 文本框等控件先处理自己的按键
        AddHandler(KeyDownEvent, OnKeyDownBubble, RoutingStrategies.Bubble);
        // 创建尺子状态里数字键、↑ ↓、退格、Enter、Esc 先给它 (优先于判定线编辑区的 ↑ ↓ 和 Esc);
        // Esc 在判定线编辑模式下随时随地退出编辑模式, 不论焦点在哪 (输入框里也是: 先提交再退出)
        AddHandler(KeyDownEvent, OnKeyDownTunnel, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerWheelChangedEvent, OnWheelTunnel, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerPressedEvent, OnPointerPressedTunnel, RoutingStrategies.Tunnel, handledEventsToo: true);
        // 难度 (可输入的下拉框) 平时失去焦点才提交, 回车也提交
        DifficultyCombo.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            // 回车提交并移开焦点 (同工程信息里的其他输入框, 见 TextBoxCommit)
            BindingOperations.GetBindingExpressionBase(DifficultyCombo, ComboBox.TextProperty)?.UpdateSource();
            e.Handled = true;
            FocusManager?.Focus(null);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    /// <summary>
    /// Alt+滚轮 (缩放时间轴) 之后松开 Alt 不应激活菜单栏。菜单的访问键处理只在 Alt 按下期间"按过别的键"时才忽略这次松开,
    /// 所以在这里补发一个无意义的按键告诉它 Alt 被组合使用了。
    /// </summary>
    private void OnWheelTunnel(object? sender, PointerWheelEventArgs e) => MarkAltCombined(e.KeyModifiers);

    /// <summary>Alt+点击 (例如添加表达式) 同理。</summary>
    private void OnPointerPressedTunnel(object? sender, PointerPressedEventArgs e) => MarkAltCombined(e.KeyModifiers);

    private void MarkAltCombined(KeyModifiers mods)
    {
        if (!mods.HasFlag(KeyModifiers.Alt)) return;
        RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.None, KeyModifiers = mods, Source = this });
    }

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (ViewModel is not { } vm) return;
        Preview.ViewModel = vm.Preview;
        LineEditorView.ViewModel = vm.LineEditor;
        vm.LineEditor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(LineEditorViewModel.Layout)) ApplyCenterLayout(vm.LineEditor);
            else if (e.PropertyName is nameof(LineEditorViewModel.PlacementKind)) ApplyPlacementKind(vm.LineEditor);
        };
        ApplyCenterLayout(vm.LineEditor);
        ApplyPlacementKind(vm.LineEditor);
        // 从时间线打开编辑区时把焦点交给它 (Esc 关闭、Delete 删除直接可用); 等布局把它显示出来再聚焦
        vm.LineEditor.OpenRequested += (_, _) =>
            Avalonia.Threading.Dispatcher.UIThread.Post(() => LineEditorView.Focus(), Avalonia.Threading.DispatcherPriority.Input);
        _shortcuts = new ShortcutDispatcher(vm.Registry);
        vm.Registry.Changed += (_, _) => ApplyMenuGestures();
        ApplyMenuGestures();
        vm.Playback.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.Playback.IsPlaying) && vm.Playback.IsPlaying) RequestAnimationFrame(OnPlaybackFrame);
        };
    }

    /// <summary>中间区域: 只有预览 / 编辑区叠在预览上 / 左右并排。</summary>
    private void ApplyCenterLayout(LineEditorViewModel editor)
    {
        var layout = editor.Layout;
        bool split = layout == CenterLayout.Split;
        CenterGrid.ColumnDefinitions = split ? new ColumnDefinitions("*,4,*") : new ColumnDefinitions("*,0,0");
        Grid.SetColumnSpan(Preview, split ? 1 : 3);
        Grid.SetColumn(LineEditorView, split ? 2 : 0);
        Grid.SetColumnSpan(LineEditorView, split ? 1 : 3);
        CenterSplitter.IsVisible = split;
        LineEditorView.IsVisible = layout != CenterLayout.Preview;
        LineEditorView.InvalidateVisual();
        OverlayToggle.IsChecked = layout == CenterLayout.Overlay;
        SplitToggle.IsChecked = split;
    }

    private void ApplyPlacementKind(LineEditorViewModel editor)
    {
        KindTap.IsChecked = editor.PlacementKind == NoteKind.Tap;
        KindHold.IsChecked = editor.PlacementKind == NoteKind.Hold;
        KindDrag.IsChecked = editor.PlacementKind == NoteKind.Drag;
        KindFlick.IsChecked = editor.PlacementKind == NoteKind.Flick;
    }

    /// <summary>播放期间每帧推进游标。</summary>
    private void OnPlaybackFrame(TimeSpan _)
    {
        if (ViewModel?.Playback is not { IsPlaying: true } playback) return;
        playback.Tick();
        if (playback.IsPlaying) RequestAnimationFrame(OnPlaybackFrame);
    }

    /// <summary>根据注册表给菜单项显示快捷键 (菜单项的 Tag 是命令 Id)。</summary>
    private void ApplyMenuGestures()
    {
        if (_shortcuts is null) return;
        foreach (var item in MainMenu.GetLogicalDescendants().OfType<MenuItem>())
            if (item.Tag is string id)
                item.InputGesture = PlatformInput.ForDisplay(_shortcuts.GestureOf(id));
    }

    private void OnKeyDownTunnel(object? sender, KeyEventArgs e)
    {
        if (!e.Handled && HandleRulerDeleteConfirmKey(e)) return;
        if (!e.Handled && HandleRulerDraftKey(e)) return;
        OnEscapeTunnel(e);
    }

    /// <summary>
    /// 删除尺子等着确认时的按键: X / Delete / Enter 确认, Esc 取消; 别的键 (单独的修饰键除外) 也取消, 并照常交给别人。返回是否处理了。
    /// </summary>
    private bool HandleRulerDeleteConfirmKey(KeyEventArgs e)
    {
        if (ViewModel?.Timeline.RulerService is not { PendingDelete: not null } rulers) return false;
        if (e.Key is Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin)
            return false;
        if (e.KeyModifiers == KeyModifiers.None)
        {
            switch (e.Key)
            {
                case Key.X or Key.Delete or Key.Enter:
                    rulers.ConfirmDelete();
                    e.Handled = true;
                    return true;
                case Key.Escape:
                    rulers.CancelDelete();
                    e.Handled = true;
                    return true;
            }
        }
        rulers.CancelDelete();
        return false;
    }

    /// <summary>创建尺子状态里的按键 (焦点在输入框里时不管)。返回是否处理了。</summary>
    private bool HandleRulerDraftKey(KeyEventArgs e)
    {
        if (ViewModel is not { Timeline.IsCreatingRuler: true } vm || e.KeyModifiers != KeyModifiers.None) return false;
        var focused = FocusManager?.GetFocusedElement() as Visual;
        if (focused?.GetSelfAndVisualAncestors().Any(v => v is TextBox or AvaloniaEdit.TextEditor) == true) return false;
        var t = vm.Timeline;
        bool handled = e.Key switch
        {
            >= Key.D0 and <= Key.D9 => t.RulerService.DraftKeyDown(Presentation.Timeline.RulerDraftKey.Digit, e.Key - Key.D0),
            >= Key.NumPad0 and <= Key.NumPad9 => t.RulerService.DraftKeyDown(Presentation.Timeline.RulerDraftKey.Digit, e.Key - Key.NumPad0),
            Key.Up => t.RulerService.DraftKeyDown(Presentation.Timeline.RulerDraftKey.Up),
            Key.Down => t.RulerService.DraftKeyDown(Presentation.Timeline.RulerDraftKey.Down),
            Key.Back => t.RulerService.DraftKeyDown(Presentation.Timeline.RulerDraftKey.Backspace),
            Key.Enter => t.RulerService.DraftKeyDown(Presentation.Timeline.RulerDraftKey.Enter),
            Key.Escape => t.RulerService.DraftKeyDown(Presentation.Timeline.RulerDraftKey.Escape),
            Key.F => t.RulerService.DraftKeyDown(Presentation.Timeline.RulerDraftKey.Free),
            _ => false,
        };
        if (handled) e.Handled = true;
        return handled;
    }

    private void OnEscapeTunnel(KeyEventArgs e)
    {
        if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None || ViewModel is not { } vm) return;
        if (!vm.LineEditor.IsVisible) return;
        var focused = FocusManager?.GetFocusedElement() as Visual;
        if (focused?.GetSelfAndVisualAncestors().Any(v => v is TextBox or AvaloniaEdit.TextEditor) == true)
            FocusManager?.Focus(null); // 输入框失去焦点 = 提交
        vm.LineEditor.ExitEditMode();
        e.Handled = true;
    }

    private void OnKeyDownBubble(object? sender, KeyEventArgs e) =>
        _shortcuts?.TryHandle(e, FocusManager?.GetFocusedElement());

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_closeConfirmed || ViewModel is not { } vm) return;
        e.Cancel = true;
        if (await vm.ConfirmDiscardChangesAsync())
        {
            _closeConfirmed = true;
            Close();
        }
    }

    private void OnExitClick(object? sender, RoutedEventArgs e) => Close();
}
