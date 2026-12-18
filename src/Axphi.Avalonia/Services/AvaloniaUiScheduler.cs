using Avalonia.Threading;
using Axphi.Presentation.Services;

namespace Axphi.Services;

/// <summary>用 Avalonia 的界面线程计时器推迟执行 (见 <see cref="IUiScheduler"/>)。</summary>
public sealed class AvaloniaUiScheduler : IUiScheduler
{
    public void Schedule(TimeSpan delay, Action action) =>
        DispatcherTimer.RunOnce(action, delay <= TimeSpan.Zero ? TimeSpan.FromMilliseconds(1) : delay, DispatcherPriority.Background);
}
