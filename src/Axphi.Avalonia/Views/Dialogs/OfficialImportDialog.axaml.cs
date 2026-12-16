using Avalonia.Controls;
using Avalonia.Interactivity;
using Axphi.Presentation.ViewModels;

namespace Axphi.Views.Dialogs;

/// <summary>导入官谱前的选项对话框。逻辑都在 <see cref="OfficialImportOptionsViewModel"/>; 返回 true 表示点了导入。</summary>
public partial class OfficialImportDialog : Window
{
    public OfficialImportDialog()
    {
        InitializeComponent();
    }

    public OfficialImportDialog(OfficialImportOptionsViewModel viewModel) : this()
    {
        DataContext = viewModel;
    }

    private void OnImportClick(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
}
