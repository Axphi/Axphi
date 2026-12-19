using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.Interactivity;
using Axphi.Presentation.ViewModels;

namespace Axphi.Views.Dialogs;

/// <summary>设置对话框。逻辑都在 <see cref="SettingsViewModel"/>; 修改即时生效, 只有"关闭"。</summary>
public partial class SettingsDialog : Window
{
    public SettingsDialog()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnTapKey, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) => { if (e.Key == Key.Space) _spaceDown = false; }, RoutingStrategies.Tunnel);
    }

    public SettingsDialog(SettingsViewModel viewModel) : this()
    {
        DataContext = viewModel;
        var calibration = viewModel.Calibration;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        timer.Tick += (_, _) => calibration.Tick();
        void SyncTimer(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(calibration.Running)) timer.Interval = TimeSpan.FromMilliseconds(calibration.Running ? 16 : 300);
        }
        timer.Start();
        calibration.PropertyChanged += SyncTimer;
        Closed += (_, _) =>
        {
            calibration.PropertyChanged -= SyncTimer;
            timer.Stop();
            calibration.Stop();
        };
    }

    private bool _spaceDown;

    private void OnTapKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || DataContext is not SettingsViewModel { Calibration.Running: true } vm) return;
        if (!_spaceDown) vm.Calibration.Tap();
        _spaceDown = true;
        e.Handled = true;
    }

    private void OnTap(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            vm.Calibration.Tap();
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
