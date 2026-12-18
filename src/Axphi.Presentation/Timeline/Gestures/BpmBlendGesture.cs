using Axphi.Core.History;
using Axphi.Core.Timing;
using Axphi.Presentation.Input;

namespace Axphi.Presentation.Timeline.Gestures;

/// <summary>
/// 拖动采样方式编辑框里的滑条 (下和 ↔ 上和的比例): 按下到松开合成一步撤销, 取消时回到拖动前。
/// 指针事件在视图的滑条上, 不经过时间线的控件 (<see cref="TimelineSurface.None"/>): 视图调用
/// <see cref="TimelineViewModel.BeginBpmBlendDrag"/> / <see cref="TimelineViewModel.UpdateBpmBlendDrag"/> / <see cref="TimelineViewModel.EndBpmBlendDrag"/>。
/// </summary>
internal sealed class BpmBlendGesture(TimelineViewModel timeline, TempoKeyframe key) : TimelineGesture(timeline, TimelineSurface.None)
{
    private Transaction? _tx;

    /// <summary>滑条不在时间线上: 播放时时间轴照常跟着游标滚动 (同以前; 开始修改时播放已经暂停)。</summary>
    public override bool PausesPlaybackFollow => false;

    /// <summary>正在改的曲线段的起点关键帧 (每一步换成新的关键帧, 见 <see cref="TimelineViewModel.ReplaceTempoKeyframe"/>)。</summary>
    public TempoKeyframe Key { get; set; } = key;

    protected internal override void OnStarted() => _tx = T.Session.BeginInteractiveEdit("修改 BPM 曲线采样方式");

    /// <summary>拖动中: 实时改成下和 → 上和的比例 <paramref name="blend"/> (在事务里链式合并成一条)。</summary>
    public void SetBlend(double blend) =>
        T.ReplaceTempoKeyframe(Key, Key with { Blend = Math.Clamp(blend, 0, 1) }, "修改 BPM 曲线采样方式", "bpm-blend");

    public override void Release(double x, double y, InputModifiers mods) => _tx?.Commit();

    public override void Cancel()
    {
        var key = Key;
        _tx?.Dispose();
        T.AfterBpmBlendCancelled(key);
    }
}
