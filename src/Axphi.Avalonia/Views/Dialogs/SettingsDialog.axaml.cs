using Avalonia.Controls;
using Avalonia.Interactivity;
using Axphi.Presentation.ViewModels;

namespace Axphi.Views.Dialogs;

/// <summary>设置对话框。逻辑都在 <see cref="SettingsViewModel"/>; 修改即时生效, 只有"关闭"。</summary>
public partial class SettingsDialog : Window
{
    public SettingsDialog()
    {
        InitializeComponent();
    }

    public SettingsDialog(SettingsViewModel viewModel) : this()
    {
        DataContext = viewModel;
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
