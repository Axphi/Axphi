using Avalonia.Controls;
using Avalonia.Interactivity;
using Axphi.Presentation.ViewModels;

namespace Axphi.Views.Dialogs;

/// <summary>"分析父子关系"对话框。逻辑都在 <see cref="NullParentAnalysisViewModel"/>; 返回 true 表示点了应用。</summary>
public partial class NullParentDialog : Window
{
    public NullParentDialog()
    {
        InitializeComponent();
    }

    public NullParentDialog(NullParentAnalysisViewModel viewModel) : this()
    {
        DataContext = viewModel;
    }

    private void OnApplyClick(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
}
