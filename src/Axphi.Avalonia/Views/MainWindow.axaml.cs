using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Axphi.Input;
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
    }

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (ViewModel is not { } vm) return;
        Preview.ViewModel = vm.Preview;
        _shortcuts = new ShortcutDispatcher(vm.Registry);
        vm.Registry.Changed += (_, _) => ApplyMenuGestures();
        ApplyMenuGestures();
        vm.Playback.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.Playback.IsPlaying) && vm.Playback.IsPlaying) RequestAnimationFrame(OnPlaybackFrame);
        };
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
                item.InputGesture = _shortcuts.GestureOf(id);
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
