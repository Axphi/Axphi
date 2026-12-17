using Avalonia.Controls;
using Avalonia.Interactivity;
using Axphi.Presentation.ViewModels;

namespace Axphi.Views.Dialogs;

/// <summary>BPM 分析的建议对话框。逻辑都在 <see cref="BpmAnalysisViewModel"/>; 返回 true 表示点了应用。</summary>
public partial class BpmAnalysisDialog : Window
{
    public BpmAnalysisDialog()
    {
        InitializeComponent();
    }

    public BpmAnalysisDialog(BpmAnalysisViewModel viewModel) : this()
    {
        DataContext = viewModel;
    }

    private void OnApplyClick(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
}
