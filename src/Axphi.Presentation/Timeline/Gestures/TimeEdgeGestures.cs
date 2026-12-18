using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.Timing;
using Axphi.Presentation.Input;

namespace Axphi.Presentation.Timeline.Gestures;

/// <summary>
/// 时间尺底部工作区条上拖动: 手柄拖动起止 (吸附同关键帧, 吸附目标不含正在拖的端点自己), 中间整体移动 (两端中离吸附目标较近的一端吸附, 另一端等量平移)。
/// 拖动中直接改元数据, 松开时补记一条撤销记录; 取消时恢复。
/// </summary>
internal sealed class WorkAreaDragGesture : TimelineGesture
{
    private readonly WorkAreaZone _zone;
    private readonly TimeRef? _origStart, _origEnd;

    public WorkAreaDragGesture(TimelineViewModel timeline, WorkAreaZone zone, double pressX)
        : base(timeline, TimelineSurface.Ruler, pressX)
    {
        _zone = zone;
        var meta = timeline.Session.Metadata;
        _origStart = WorkArea.Valid(meta.WorkAreaStart, timeline.Rulers);
        _origEnd = WorkArea.Valid(meta.WorkAreaEnd, timeline.Rulers);
        // 吸附目标不含正在拖的端点自己 (整体移动时两端都不含); 合成结尾、另一端照样吸附
        SnapTargets = timeline.CollectSnapTargets(excludeEdges: zone switch
        {
            WorkAreaZone.Start => TimelineViewModel.SnapEdges.WorkAreaStart,
            WorkAreaZone.End => TimelineViewModel.SnapEdges.WorkAreaEnd,
            _ => TimelineViewModel.SnapEdges.WorkAreaStart | TimelineViewModel.SnapEdges.WorkAreaEnd,
        });
    }

    public override bool FollowsPointer => true;

    public override void Move(double x, double y, InputModifiers mods)
    {
        bool snap = T.Snapper.ShouldSnap(mods);
        var meta = T.Session.Metadata;
        var rulers = T.Rulers;
        var startRef = _origStart ?? TimeRef.Ms(0);
        var endRef = _origEnd ?? T.Chart.Duration;
        double startMs = rulers.ToMs(startRef), endMs = rulers.ToMs(endRef);
        double delta = T.XToMs(x) - PressTimeMs;
        double minLen = 1 / T.PxPerMs;

        // 两端都夹在 [0, 合成结尾] 里
        var duration = T.Chart.Duration;
        switch (_zone)
        {
            case WorkAreaZone.Start:
                var s = T.PlaceTime(startMs + delta, snap, SnapTargets);
                if (rulers.ToMs(s) > endMs - minLen) s = T.Snapper.Place(endMs - minLen, rulers, -1);
                if (rulers.ToMs(s) < 0) s = TimeRef.Ms(0);
                meta.WorkAreaStart = s;
                break;
            case WorkAreaZone.End:
                var e = T.PlaceTime(endMs + delta, snap, SnapTargets);
                if (rulers.ToMs(e) < startMs + minLen) e = T.Snapper.Place(startMs + minLen, rulers, +1);
                if (rulers.ToMs(e) > rulers.ToMs(duration)) e = duration;
                meta.WorkAreaEnd = e;
                break;
            case WorkAreaZone.Body:
                var (from, to) = GroupTimeDrag.PlaceEdges(T.Snapper, rulers, [startRef, endRef], delta, snap, T.DragSnapOptions(SnapTargets));
                (meta.WorkAreaStart, meta.WorkAreaEnd) = WorkArea.ShiftWithin(startRef, endRef, from, to, duration, rulers);
                break;
        }
        T.Invalidate();
    }

    /// <summary>拖动中已经直接改了元数据, 这里补记一条撤销记录。</summary>
    public override void Release(double x, double y, InputModifiers mods)
    {
        var meta = T.Session.Metadata;
        if (meta.WorkAreaStart == _origStart && meta.WorkAreaEnd == _origEnd) return;
        T.Session.Execute(new SetWorkAreaCommand(meta, _origStart, _origEnd, meta.WorkAreaStart, meta.WorkAreaEnd));
    }

    public override void Cancel()
    {
        T.Session.Metadata.WorkAreaStart = _origStart;
        T.Session.Metadata.WorkAreaEnd = _origEnd;
        T.Invalidate();
    }
}

/// <summary>
/// 拖动关键帧区域里合成结尾那条竖线: 改时长 (吸附同关键帧, 也吸附音频结尾、工作区两端), 时长按毫秒保存 (同工程信息), 一步撤销。
/// 按下起到结束, 横向滚动范围保持拖动前 (及拖动中到过) 的最大值 (见 <see cref="TimelineViewModel.ScrollExtentHoldMs"/>)。
/// </summary>
internal sealed class DurationDragGesture : TimelineGesture
{
    private readonly double _origMs;
    private bool _started;
    private Transaction? _tx;

    public DurationDragGesture(TimelineViewModel timeline, double pressX, double pressY)
        : base(timeline, TimelineSurface.Graph, pressX, pressY)
    {
        _origMs = timeline.DurationMs;
        timeline.ScrollExtentHoldMs = timeline.DurationMs;
    }

    public override bool FollowsPointer => _started;

    public override void Move(double x, double y, InputModifiers mods)
    {
        if (!_started)
        {
            if (!PastThresholdX(x)) return;
            _started = true;
            _tx = T.Session.BeginInteractiveEdit("修改时长");
            SnapTargets = T.CollectSnapTargets(excludeEdges: TimelineViewModel.SnapEdges.CompositionEnd);
            if (T.AudioBarSpan() is var (_, audioEnd) && double.IsFinite(audioEnd)) SnapTargets.Add(TimeRef.Ms(Math.Round(audioEnd)));
        }
        DragTo(x, T.Snapper.ShouldSnap(mods));
    }

    public override void Release(double x, double y, InputModifiers mods)
    {
        if (_started) _tx?.Commit();
    }

    public override void Cancel() => _tx?.Rollback();

    /// <summary>拖动结束: 滚动范围恢复为新的时长。</summary>
    protected override void OnFinished() => T.ScrollExtentHoldMs = double.NaN;

    private void DragTo(double x, bool snap)
    {
        double ms = _origMs + T.XToMs(x) - PressTimeMs;
        var to = T.PlaceTime(ms, snap, SnapTargets);
        double end = Math.Round(Math.Max(T.Rulers.ToMs(to), TimelineViewModel.MinDurationMs), 3);
        if (!double.IsFinite(end) || Math.Abs(end - T.DurationMs) < 0.0005) return;
        T.ScrollExtentHoldMs = Math.Max(T.ScrollExtentHoldMs, end);
        var chart = T.Chart;
        T.Session.Execute(new SetValueCommand<TimeRef>("修改时长", chart, nameof(chart.Duration), v => chart.Duration = v,
            chart.Duration, TimeRef.Ms(end)));
    }
}
