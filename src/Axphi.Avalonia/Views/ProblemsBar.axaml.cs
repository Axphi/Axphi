using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Axphi.Presentation.Problems;

namespace Axphi.Views;

/// <summary>主窗口右上角的问题栏。逻辑在 <see cref="ProblemsViewModel"/>; 这里只把弹出的列表和 <see cref="ProblemsViewModel.IsOpen"/> 对上。</summary>
public partial class ProblemsBar : UserControl
{
    private ProblemsViewModel? _vm;

    /// <summary>问题列表 (按钮的弹出框)。</summary>
    public Flyout ListFlyout => (Flyout)BarButton.Flyout!;

    public ProblemsBar()
    {
        InitializeComponent();
        ListFlyout.Opened += (_, _) => { if (_vm is not null) _vm.IsOpen = true; };
        ListFlyout.Closed += (_, _) => { if (_vm is not null) _vm.IsOpen = false; };
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null) _vm.PropertyChanged -= OnViewModelChanged;
        _vm = DataContext as ProblemsViewModel;
        if (_vm is not null) _vm.PropertyChanged += OnViewModelChanged;
    }

    private void OnViewModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ProblemsViewModel.IsOpen) || _vm is null) return;
        if (_vm.IsOpen && !ListFlyout.IsOpen) ListFlyout.ShowAt(BarButton);
        else if (!_vm.IsOpen && ListFlyout.IsOpen) ListFlyout.Hide();
    }

    /// <summary>点一条问题: 先收起列表, 等它关掉 (焦点回来) 之后再跳过去, 这样打开的表达式编辑框能拿到焦点。</summary>
    private void OnProblemClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is null || (sender as Control)?.DataContext is not Problem problem) return;
        ListFlyout.Hide();
        Dispatcher.UIThread.Post(() => _vm.NavigateTo(problem), DispatcherPriority.Input);
    }
}
