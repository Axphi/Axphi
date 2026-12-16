using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Axphi.Core.IO;
using Axphi.Presentation.Services;

namespace Axphi.Views.Dialogs;

/// <summary>
/// 进度弹窗: 阶段说明 + 进度条 + 取消。延迟一小会儿才弹出 (很快完成的操作不闪窗);
/// 弹出后模态挡住所有者窗口, Dispose 时关闭。
/// </summary>
public sealed class ProgressDialog : Window, IProgressDialog
{
    /// <summary>操作超过这么久才弹窗。</summary>
    private static readonly TimeSpan ShowDelay = TimeSpan.FromMilliseconds(250);

    private readonly CancellationTokenSource _cts = new();
    private readonly TextBlock _stage = new() { Text = "准备中…" };
    private readonly ProgressBar _bar = new() { IsIndeterminate = true, Minimum = 0, Maximum = 1, Height = 6 };
    private bool _disposed;
    private bool _closingByCode;

    private ProgressDialog(string title)
    {
        Title = title;
        Width = 380;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var cancel = new Button { Content = "取消", MinWidth = 80, HorizontalAlignment = HorizontalAlignment.Right, HorizontalContentAlignment = HorizontalAlignment.Center };
        cancel.Click += (_, _) => Cancel();
        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 12,
            Children = { _stage, _bar, cancel },
        };
    }

    public CancellationToken CancellationToken => _cts.Token;

    public static ProgressDialog Show(Window owner, string title)
    {
        var dialog = new ProgressDialog(title);
        DispatcherTimer.RunOnce(() =>
        {
            if (!dialog._disposed) _ = dialog.ShowDialog(owner);
        }, ShowDelay);
        return dialog;
    }

    public void Report(ImportProgress value) => Dispatcher.UIThread.Post(() =>
    {
        if (_disposed) return;
        _stage.Text = value.Stage;
        _bar.IsIndeterminate = value.Fraction < 0;
        if (value.Fraction >= 0) _bar.Value = Math.Clamp(value.Fraction, 0, 1);
    });

    private void Cancel()
    {
        _stage.Text = "正在取消…";
        _cts.Cancel();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // 用户关窗 = 取消; 操作收尾 (Dispose) 时才真正关
        if (!_closingByCode)
        {
            e.Cancel = true;
            if (!_cts.IsCancellationRequested) Cancel();
        }
        base.OnClosing(e);
    }

    /// <summary>关闭弹窗。在界面线程上同步关闭 (随后弹出的消息框不会以它为所有者)。</summary>
    public void Dispose()
    {
        if (Dispatcher.UIThread.CheckAccess()) CloseNow();
        else Dispatcher.UIThread.Post(CloseNow);
    }

    private void CloseNow()
    {
        if (_disposed) return;
        _disposed = true;
        _closingByCode = true;
        if (IsVisible) Close();
    }
}
