using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Input;

/// <summary>
/// 一次指针手势 (按下 → 拖动 → 松开, 或中途取消): 拖关键帧、框选、拖游标……每种一个类, 自己持有这次手势的全部临时状态
/// (按下处、事务、被拖的东西、吸附目标……)。ViewModel 只保存"当前的那一个" (<see cref="GestureSlot{TGesture}"/>):
/// 按下时 new 一个, 结束后丢掉, 不用在 ViewModel 上逐个清空字段。
/// <para>
/// 开始时 (成为当前手势之后) 调用一次 <see cref="OnStarted"/>。结束只有两条路: <see cref="Release"/> (松开) 或
/// <see cref="Cancel"/> (Esc、失去指针捕获、换了工程、被新的手势顶掉……, 回滚这次手势的修改); 之后总会调用一次 <see cref="OnFinished"/> 清理。
/// </para>
/// 坐标是发起手势的那个控件自己的坐标; 与 UI 框架无关。
/// </summary>
public abstract class PointerGesture
{
    /// <summary>已经结束 (<see cref="OnFinished"/> 调用过)。</summary>
    public bool IsFinished { get; private set; }

    /// <summary>指针移动。</summary>
    public virtual void Move(double x, double y, InputModifiers mods)
    {
    }

    /// <summary>松开: 提交 (或按"单击"处理)。之后会调用 <see cref="OnFinished"/>。</summary>
    public virtual void Release(double x, double y, InputModifiers mods)
    {
    }

    /// <summary>取消: 回滚这次手势的修改。之后会调用 <see cref="OnFinished"/>。</summary>
    public virtual void Cancel()
    {
    }

    /// <summary>修饰键单独按下 / 松开 (指针没动), 例如拖动中按下 Shift 切换吸附。</summary>
    public virtual void ModifiersChanged(InputModifiers mods)
    {
    }

    /// <summary>成为当前手势之后 (之前的手势已经结束): 开始事务等要在这里做, 不要在构造函数里做。</summary>
    protected internal virtual void OnStarted()
    {
    }

    /// <summary>手势结束后的清理 (松开、取消都会调用, 只调用一次)。</summary>
    protected virtual void OnFinished()
    {
    }

    internal void Finish()
    {
        if (IsFinished) return;
        IsFinished = true;
        OnFinished();
    }
}

/// <summary>
/// "当前的手势"。开始新手势时先取消旧的; 松开、取消都在这里收尾 (<see cref="PointerGesture.Finish"/>), 结束后通知 <paramref name="onEnded"/>。
/// 手势里的代码可以重入: 松开 / 取消的过程中 (例如提交引起的通知) 再要求松开、取消时忽略, 同一个手势只收尾一次。
/// </summary>
public sealed class GestureSlot<TGesture>(Action? onEnded = null) where TGesture : PointerGesture
{
    /// <summary>正在松开或取消的手势。</summary>
    private TGesture? _ending;

    public TGesture? Current { get; private set; }

    /// <summary>开始 <paramref name="gesture"/> (还有没结束的手势时先取消它, 回滚它的修改)。</summary>
    public void Start(TGesture gesture)
    {
        Cancel();
        Current = gesture;
        gesture.OnStarted();
    }

    public void Move(double x, double y, InputModifiers mods) => Current?.Move(x, y, mods);

    /// <summary>松开当前手势并结束它。</summary>
    public void Release(double x, double y, InputModifiers mods)
    {
        if (Current is not { } g || ReferenceEquals(g, _ending)) return;
        Ending(g, () => g.Release(x, y, mods));
    }

    /// <summary>取消当前手势 (回滚) 并结束它。返回是否有手势被取消。</summary>
    public bool Cancel()
    {
        if (Current is not { } g || ReferenceEquals(g, _ending)) return false;
        Ending(g, g.Cancel);
        return true;
    }

    /// <summary>不提交也不回滚, 直接结束当前手势 (只做清理)。</summary>
    public void End()
    {
        if (Current is { } g && !ReferenceEquals(g, _ending)) End(g);
    }

    private void Ending(TGesture g, Action action)
    {
        var outer = _ending;
        _ending = g;
        try
        {
            action();
        }
        finally
        {
            _ending = outer;
            End(g);
        }
    }

    private void End(TGesture g)
    {
        if (ReferenceEquals(Current, g)) Current = null;
        if (g.IsFinished) return;
        g.Finish();
        onEnded?.Invoke();
    }
}
