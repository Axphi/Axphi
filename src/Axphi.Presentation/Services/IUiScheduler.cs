namespace Axphi.Presentation.Services;

/// <summary>
/// 在界面线程上稍后执行一件事 (节流用, 例如问题栏在谱面改动后过一会儿才重新检查)。由各 UI 框架实现;
/// 没有界面的场合 (测试) 用 <see cref="ImmediateScheduler"/>, 立即执行。
/// </summary>
public interface IUiScheduler
{
    /// <summary>过 <paramref name="delay"/> 之后在界面线程上执行 <paramref name="action"/> (只执行一次)。</summary>
    void Schedule(TimeSpan delay, Action action);
}

/// <summary>不等待, 立即在当前线程执行。</summary>
public sealed class ImmediateScheduler : IUiScheduler
{
    public static readonly ImmediateScheduler Instance = new();

    public void Schedule(TimeSpan delay, Action action) => action();
}
