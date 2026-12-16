using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Axphi.Input;
using Axphi.Presentation.Input;

namespace Axphi.Views.Dialogs;

/// <summary>
/// 快捷键设置对话框。逻辑都在 <see cref="KeybindingsViewModel"/>; 这里只负责录制按键:
/// 录制期间在隧道阶段拦截所有按键 (不会传给文本框、按钮, 模态对话框本身也挡住了主窗口的全局快捷键)。
/// 返回 true 表示点了确定。
/// </summary>
public partial class KeybindingsDialog : Window
{
    /// <summary>录到快捷键后吞掉对应的 KeyUp, 免得空格松开时点到获得焦点的按钮。</summary>
    private Key? _swallowKeyUp;

    public KeybindingsDialog()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnKeyDownTunnel, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnKeyUpTunnel, RoutingStrategies.Tunnel);
    }

    public KeybindingsDialog(KeybindingsViewModel viewModel) : this()
    {
        DataContext = viewModel;
        Opened += (_, _) => SearchBox.Focus();
    }

    private KeybindingsViewModel? ViewModel => DataContext as KeybindingsViewModel;

    private void OnKeyDownTunnel(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { IsRecording: true } vm) return;
        e.Handled = true;
        if (e.KeyModifiers == KeyModifiers.None && e.Key == Key.Escape)
            vm.CancelRecording();
        else if (e.KeyModifiers == KeyModifiers.None && e.Key == Key.Back)
            vm.ClearRecording();
        else if (GestureFormatter.Format(e.Key, Axphi.Input.PlatformInput.Normalize(e.KeyModifiers)) is { } text)
            vm.CommitRecording(text);
        else
            return; // 单独的修饰键: 继续等
        _swallowKeyUp = e.Key;
    }

    private void OnKeyUpTunnel(object? sender, KeyEventArgs e)
    {
        if (ViewModel is { IsRecording: true } || _swallowKeyUp == e.Key)
        {
            e.Handled = true;
            if (_swallowKeyUp == e.Key) _swallowKeyUp = null;
        }
    }

    private void OnOkClick(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
}
