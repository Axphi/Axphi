using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.Timing;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.Timeline;

/// <summary>时间尺工作区条上的位置。</summary>
public enum WorkAreaZone
{
    None,
    Start,
    End,
    Body,
}

/// <summary>时间线: 工作区 (循环播放区间)、合成结尾 (时长) 和拖动时的边缘自动滚动。</summary>
public sealed partial class TimelineViewModel
{
    /// <summary>工作区手柄可拖动的宽度 (像素, 单侧)。</summary>
    public const double WorkAreaHandleWidth = 6;

    /// <summary>关键帧区域里合成结尾那条竖线可拖动的宽度 (像素, 单侧)。</summary>
    public const double DurationHandleWidth = 4;

    /// <summary>拖动合成结尾时至少保留的长度 (毫秒)。</summary>
    public const double MinDurationMs = 100;

    private double _durationOrigMs;

    /// <summary>指针离关键帧区域左右边缘多近时开始自动滚动 (像素)。</summary>
    public const double AutoScrollMargin = 24;

    private double _lastX, _lastY;

    /// <summary>按下处的时刻。拖动按时间差计算, 这样自动滚动时被拖的东西会跟着指针。</summary>
    private double _pressTimeMs;
    private InputModifiers _lastMods;
    private bool _rulerDrag;
    private WorkAreaZone _workZone;
    private TimeRef? _workOrigStart, _workOrigEnd;

    /// <summary>工作区 (毫秒)。</summary>
    public (double Start, double End) WorkAreaMs => WorkArea.Resolve(Session.Project, Rulers);

    public WorkAreaZone HitTestWorkArea(double x)
    {
        var (s, e) = WorkAreaMs;
        double ds = Math.Abs(MsToX(s) - x), de = Math.Abs(MsToX(e) - x);
        bool nearStart = ds <= WorkAreaHandleWidth, nearEnd = de <= WorkAreaHandleWidth;
        if (nearStart && (!nearEnd || ds < de || (ds == de && x <= MsToX(s)))) return WorkAreaZone.Start;
        if (nearEnd) return WorkAreaZone.End;
        return x > MsToX(s) && x < MsToX(e) ? WorkAreaZone.Body : WorkAreaZone.None;
    }

    private void BeginWorkAreaDrag(WorkAreaZone zone)
    {
        _workZone = zone;
        _workOrigStart = WorkArea.Valid(Session.Metadata.WorkAreaStart, Rulers);
        _workOrigEnd = WorkArea.Valid(Session.Metadata.WorkAreaEnd, Rulers);
        // 吸附目标不含正在拖的端点自己 (整体移动时两端都不含); 合成结尾、另一端照样吸附
        _snapTargets = CollectSnapTargets(excludeEdges: zone switch
        {
            WorkAreaZone.Start => SnapEdges.WorkAreaStart,
            WorkAreaZone.End => SnapEdges.WorkAreaEnd,
            _ => SnapEdges.WorkAreaStart | SnapEdges.WorkAreaEnd,
        });
        _drag = DragKind.WorkArea;
    }

    /// <summary>拖动工作区手柄 (吸附同关键帧) 或整体移动工作区。</summary>
    private void DragWorkAreaTo(double x, bool snap)
    {
        var meta = Session.Metadata;
        var startRef = _workOrigStart ?? TimeRef.Ms(0);
        var endRef = _workOrigEnd ?? Chart.Duration;
        double startMs = Rulers.ToMs(startRef), endMs = Rulers.ToMs(endRef);
        double delta = XToMs(x) - _pressTimeMs;
        double minLen = 1 / PxPerMs;

        TimeRef SnapOrFree(double ms) =>
            snap ? Snapper.Snap(ms, Rulers, PxPerMs, Playhead.Ms, targets: _snapTargets) : Snapper.Place(ms, Rulers);

        switch (_workZone)
        {
            case WorkAreaZone.Start:
                var s = SnapOrFree(startMs + delta);
                if (Rulers.ToMs(s) > endMs - minLen) s = Snapper.Place(endMs - minLen, Rulers, -1);
                meta.WorkAreaStart = s;
                break;
            case WorkAreaZone.End:
                var e = SnapOrFree(endMs + delta);
                if (Rulers.ToMs(e) < startMs + minLen) e = Snapper.Place(startMs + minLen, Rulers, +1);
                meta.WorkAreaEnd = e;
                break;
            case WorkAreaZone.Body:
                // 整体移动: 两端中离吸附目标较近的一端吸附, 另一端等量平移
                TimeRef from = startRef, to = Snapper.Place(startMs + delta, Rulers);
                if (snap)
                {
                    double best = double.PositiveInfinity;
                    foreach (var edge in new[] { startRef, endRef })
                    {
                        if (Snapper.TrySnap(Rulers.ToMs(edge) + delta, Rulers, PxPerMs, out var t, out double dist, Playhead.Ms, targets: _snapTargets)
                            && dist < best)
                        {
                            best = dist;
                            from = edge;
                            to = t;
                        }
                    }
                }
                meta.WorkAreaStart = Snapper.Shift(startRef, from, to, Rulers);
                meta.WorkAreaEnd = Snapper.Shift(endRef, from, to, Rulers);
                break;
        }
        Invalidate();
    }

    private void RestoreWorkArea()
    {
        Session.Metadata.WorkAreaStart = _workOrigStart;
        Session.Metadata.WorkAreaEnd = _workOrigEnd;
        Invalidate();
    }

    /// <summary>拖动结束: 拖动中已经直接改了元数据, 这里补记一条撤销记录。</summary>
    private void CommitWorkAreaDrag()
    {
        var meta = Session.Metadata;
        if (meta.WorkAreaStart == _workOrigStart && meta.WorkAreaEnd == _workOrigEnd) return;
        Session.Execute(new SetWorkAreaCommand(meta, _workOrigStart, _workOrigEnd, meta.WorkAreaStart, meta.WorkAreaEnd));
    }

    /// <summary>把工作区设为给定的起止 (可撤销)。</summary>
    private void SetWorkArea(TimeRef? start, TimeRef? end, string description)
    {
        var meta = Session.Metadata;
        if (meta.WorkAreaStart == start && meta.WorkAreaEnd == end) return;
        Session.Execute(new SetWorkAreaCommand(meta, meta.WorkAreaStart, meta.WorkAreaEnd, start, end, description));
    }

    /// <summary>工作区恢复为整个合成。</summary>
    public void ResetWorkArea() => SetWorkArea(null, null, "重置工作区");

    /// <summary>把工作区起点设到游标处 (越过终点时终点恢复为合成结尾)。</summary>
    [RelayCommand]
    private void SetWorkAreaStart()
    {
        double ms = Playhead.Ms;
        if (ms >= DurationMs) return;
        var end = ms >= WorkAreaMs.End ? null : Session.Metadata.WorkAreaEnd;
        SetWorkArea(PlayheadTimeRef(), end, "设置工作区起点");
    }

    /// <summary>把工作区终点设到游标处 (在起点之前时起点恢复为开头)。</summary>
    [RelayCommand]
    private void SetWorkAreaEnd()
    {
        double ms = Playhead.Ms;
        if (ms <= 0) return;
        var start = ms <= WorkAreaMs.Start ? null : Session.Metadata.WorkAreaStart;
        SetWorkArea(start, PlayheadTimeRef(), "设置工作区终点");
    }

    // ================= 合成结尾 (时长) =================

    /// <summary>
    /// 关键帧区域 (<paramref name="x"/>, <paramref name="y"/>) 是否按在合成结尾的竖线上 (可拖动修改时长)。
    /// 表达式行不算; 拍号点、判定线行上图层条的两端 (无限的出点就画在合成结尾处) 优先。
    /// </summary>
    public bool HitTestDurationEnd(double x, double y)
    {
        if (Math.Abs(MsToX(DurationMs) - x) > DurationHandleWidth) return false;
        return RowAtY(y) switch
        {
            ExpressionRow => false,
            MeterRow => MeterMarkerAt(x) < 0,
            LineRow l => HitTestLayerBar(l, x) is not (LayerBarZone.StartEdge or LayerBarZone.EndEdge),
            _ => true,
        };
    }

    /// <summary>合成结尾竖线的提示。</summary>
    public string DurationTooltip =>
        $"合成结尾 (时长 {TimeFormat.Clock(DurationMs)}): 拖动修改时长 (吸附同关键帧, 也吸附音频结尾、工作区两端), 也可在工程信息里输入。\n" +
        "右边变暗的部分在工作区以外 (工作区没设置终点时就到合成结尾为止)。";

    private void BeginDurationPress()
    {
        _durationOrigMs = DurationMs;
        _scrollExtentHoldMs = DurationMs;
        _drag = DragKind.PendingDurationDrag;
    }

    private void BeginDurationDrag()
    {
        _drag = DragKind.DurationDrag;
        _tx = Session.BeginInteractiveEdit("修改时长");
        _snapTargets = CollectSnapTargets(excludeEdges: SnapEdges.CompositionEnd);
        if (AudioBarSpan() is var (_, audioEnd) && double.IsFinite(audioEnd)) _snapTargets.Add(TimeRef.Ms(Math.Round(audioEnd)));
    }

    /// <summary>拖动合成结尾: 吸附同关键帧 (网格、关键帧、note、音频结尾等), 时长按毫秒保存 (同工程信息)。</summary>
    private void DragDurationTo(double x, bool snap)
    {
        double ms = _durationOrigMs + XToMs(x) - _pressTimeMs;
        var to = snap ? Snapper.Snap(ms, Rulers, PxPerMs, Playhead.Ms, targets: _snapTargets) : Snapper.Place(ms, Rulers);
        double end = Math.Round(Math.Max(Rulers.ToMs(to), MinDurationMs), 3);
        if (!double.IsFinite(end) || Math.Abs(end - DurationMs) < 0.0005) return;
        _scrollExtentHoldMs = Math.Max(_scrollExtentHoldMs, end);
        var chart = Chart;
        Session.Execute(new SetValueCommand<TimeRef>("修改时长", chart, nameof(chart.Duration), v => chart.Duration = v,
            chart.Duration, TimeRef.Ms(end)));
    }

    // ================= 边缘自动滚动 =================

    /// <summary>指针不动、内容滚动时需要重新放置的拖动 (被拖的东西跟着指针下的时刻; 框选范围随内容伸缩)。</summary>
    private bool IsPointerFollowingDrag => _drag is DragKind.Playhead or DragKind.KeyframeDrag or DragKind.LayerMove or DragKind.Trim
        or DragKind.WorkArea or DragKind.NoteDrag or DragKind.HoldTail or DragKind.AudioDrag or DragKind.DurationDrag or DragKind.Marquee;

    /// <summary>
    /// 自动滚动每次 (16ms) 滚动的像素: 只在指针离边缘不到 <see cref="AutoScrollMargin"/> 或越过边缘时滚动,
    /// 速度与深入程度成正比 (每次 2 ~ 40 像素)。指针在区域内部时为 0。
    /// </summary>
    internal static double AutoScrollStep(double pos, double extent)
    {
        double over = 0;
        if (pos < AutoScrollMargin) over = pos - AutoScrollMargin;
        else if (pos > extent - AutoScrollMargin) over = pos - (extent - AutoScrollMargin);
        if (over == 0) return 0;
        double px = Math.Clamp(over * 0.5, -40, 40);
        return Math.Abs(px) < 2 ? Math.Sign(px) * 2 : px;
    }

    /// <summary>
    /// 拖动游标、关键帧、图层条、工作区手柄或框选时, 指针靠近 (或越过) 关键帧区域左右边缘就横向滚动,
    /// 并让被拖动的东西跟着指针; 框选时靠近上下边缘也纵向滚动 (同 AE)。视图在拖动期间用定时器反复调用。返回这次是否滚动了。
    /// </summary>
    public bool AutoScrollTick()
    {
        if (!IsPointerFollowingDrag) return false;
        double dx = AutoScrollStep(_lastX, ViewportWidth);
        double dy = _drag == DragKind.Marquee ? AutoScrollStep(_lastY, ViewportHeight) : 0;
        if (dx == 0 && dy == 0) return false;

        double beforeX = ScrollMs, beforeY = ScrollY;
        ScrollBy(dx, dy);
        if (ScrollMs == beforeX && ScrollY == beforeY) return false;

        // 指针在屏幕上没动, 但它下面的时间变了
        FollowPointerAfterScroll();
        return true;
    }

    /// <summary>滚动 (自动滚动、拖动中的滚轮) 之后, 按指针当前位置重新放置被拖动的东西。</summary>
    private void FollowPointerAfterScroll()
    {
        if (!IsPointerFollowingDrag) return;
        if (_rulerDrag) RulerPointerMoved(_lastX, _lastMods);
        else GraphPointerMoved(_lastX, _lastY, _lastMods);
    }

    /// <summary>修饰键单独按下/松开 (指针没动): 拖动中按新的吸附状态 (Shift) 重新放置被拖动的东西。</summary>
    public void ModifiersChanged(InputModifiers mods)
    {
        if (!IsPointerFollowingDrag || _drag == DragKind.Marquee) return;
        if (_rulerDrag) RulerPointerMoved(_lastX, mods);
        else GraphPointerMoved(_lastX, _lastY, mods);
    }
}
