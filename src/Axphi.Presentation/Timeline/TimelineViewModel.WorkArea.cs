using Axphi.Core.Editing;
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

/// <summary>时间线: 工作区 (循环播放区间) 和拖动时的边缘自动滚动。</summary>
public sealed partial class TimelineViewModel
{
    /// <summary>工作区手柄可拖动的宽度 (像素, 单侧)。</summary>
    public const double WorkAreaHandleWidth = 6;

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
    public (double Start, double End) WorkAreaMs => WorkArea.Resolve(Session.Project);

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
        _workOrigStart = Session.Metadata.WorkAreaStart;
        _workOrigEnd = Session.Metadata.WorkAreaEnd;
        _snapTargets = CollectSnapTargets();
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

    // ================= 边缘自动滚动 =================

    /// <summary>
    /// 拖动游标、关键帧、图层条或工作区手柄时, 指针靠近 (或越过) 关键帧区域左右边缘就横向滚动,
    /// 并让被拖动的东西跟着指针。视图在拖动期间用定时器反复调用。返回这次是否滚动了。
    /// </summary>
    public bool AutoScrollTick()
    {
        if (_drag is not (DragKind.Playhead or DragKind.KeyframeDrag or DragKind.LayerMove or DragKind.Trim or DragKind.WorkArea
            or DragKind.NoteDrag or DragKind.HoldTail or DragKind.AudioDrag))
            return false;
        double x = _lastX, over = 0;
        if (x < AutoScrollMargin) over = x - AutoScrollMargin;
        else if (x > ViewportWidth - AutoScrollMargin) over = x - (ViewportWidth - AutoScrollMargin);
        if (over == 0) return false;

        double px = Math.Clamp(over * 0.5, -40, 40);
        if (Math.Abs(px) < 2) px = Math.Sign(px) * 2;
        double before = ScrollMs;
        ScrollBy(px, 0);
        if (ScrollMs == before) return false;

        // 指针在屏幕上没动, 但它下面的时间变了
        if (_rulerDrag) RulerPointerMoved(_lastX, _lastMods);
        else GraphPointerMoved(_lastX, _lastY, _lastMods);
        return true;
    }

    /// <summary>修饰键单独按下/松开 (指针没动): 拖动中按新的吸附状态 (Shift) 重新放置被拖动的东西。</summary>
    public void ModifiersChanged(InputModifiers mods)
    {
        if (_drag is not (DragKind.Playhead or DragKind.KeyframeDrag or DragKind.LayerMove or DragKind.Trim or DragKind.WorkArea
            or DragKind.NoteDrag or DragKind.HoldTail or DragKind.AudioDrag))
            return;
        if (_rulerDrag) RulerPointerMoved(_lastX, mods);
        else GraphPointerMoved(_lastX, _lastY, mods);
    }
}
