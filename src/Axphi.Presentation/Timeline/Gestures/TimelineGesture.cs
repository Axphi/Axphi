using Axphi.Core.Timing;
using Axphi.Presentation.Input;

namespace Axphi.Presentation.Timeline.Gestures;

/// <summary>时间线上发起手势的地方 (指针事件从哪个控件来)。</summary>
[Flags]
internal enum TimelineSurface
{
    None = 0,
    /// <summary>轨道头。</summary>
    Header = 1,
    /// <summary>关键帧区域。</summary>
    Graph = 2,
    /// <summary>时间尺 (只有 x)。</summary>
    Ruler = 4,
    /// <summary>尺子道 (x 是关键帧区域的 x, y 相对尺子道顶边)。</summary>
    RulerLane = 8,
}

/// <summary>
/// 时间线上的一种指针手势 (见 <see cref="PointerGesture"/>)。时间线只保存当前的那一个 (<see cref="TimelineViewModel"/> 的手势槽),
/// 把发起它的控件 (<see cref="Surface"/>) 来的移动、松开转给它; Esc、失去指针捕获、换了工程都走 <see cref="TimelineViewModel.CancelInteraction"/>。
/// 命中测试仍在时间线里 (按下时据此决定 new 哪一个)。
/// </summary>
internal abstract class TimelineGesture(TimelineViewModel timeline, TimelineSurface surface, double pressX = 0, double pressY = 0)
    : PointerGesture
{
    /// <summary>超过这么多像素 (横向) 才算开始拖动。</summary>
    protected const double DragThresholdX = 2;

    protected TimelineViewModel T { get; } = timeline;

    /// <summary>接收哪些控件来的移动和松开。</summary>
    public TimelineSurface Surface { get; } = surface;

    protected double PressX { get; } = pressX;
    protected double PressY { get; } = pressY;

    /// <summary>按下处的时刻。拖动按时间差计算, 这样自动滚动时被拖的东西会跟着指针。</summary>
    protected double PressTimeMs { get; } = timeline.XToMs(pressX);

    /// <summary>拖动开始时收集的额外吸附目标 (见 <see cref="TimelineViewModel.CollectSnapTargets"/>)。</summary>
    protected List<TimeRef>? SnapTargets { get; set; }

    /// <summary>算作"正在交互" (<see cref="TimelineViewModel.IsInteracting"/>: Esc 取消它、播放时不跟着滚动、不显示悬停提示)。</summary>
    public virtual bool IsInteraction => true;

    /// <summary>
    /// 被拖的东西跟着指针下的时刻: 指针不动、内容滚动 (自动滚动、拖动中的滚轮) 时重新放置, 单独按下 Shift 时按新的吸附状态重新放置。
    /// </summary>
    public virtual bool FollowsPointer => false;

    /// <summary>靠近上下边缘时也纵向自动滚动 (框选)。</summary>
    public virtual bool ScrollsVertically => false;

    /// <summary>修饰键单独变化时重新放置 (默认同 <see cref="FollowsPointer"/>)。</summary>
    public virtual bool RepositionsOnModifiers => FollowsPointer;

    /// <summary>播放时时间轴不跟着游标滚动 (免得画面跳走); 与时间无关的纵向拖动为 false。</summary>
    public virtual bool PausesPlaybackFollow => true;

    /// <summary>正在 (或准备) 拖动轨道头上的数值: 视图让光标在屏幕边缘回环。</summary>
    public virtual bool IsHeaderScrub => false;

    public override void ModifiersChanged(InputModifiers mods)
    {
        if (RepositionsOnModifiers) T.ReplayPointer(this, mods);
    }

    /// <summary>横向移动超过了拖动阈值。</summary>
    protected bool PastThresholdX(double x) => Math.Abs(x - PressX) > DragThresholdX;
}
