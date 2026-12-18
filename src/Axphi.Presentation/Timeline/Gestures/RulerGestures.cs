using Axphi.Core.Timing;
using Axphi.Presentation.Input;

namespace Axphi.Presentation.Timeline.Gestures;

/// <summary>
/// 在时间尺上拖动游标: 平时落到最小单位上 (自由游标时按毫秒, 见 <see cref="TimeGrid.QuantizeTime"/>);
/// 按住 Shift 时吸附 (见 <see cref="SnapPlayhead"/>)。播放中按下 (单击跳转或开始拖动) 先暂停 (同 AE)。
/// </summary>
internal sealed class PlayheadScrubGesture : TimelineGesture
{
    public PlayheadScrubGesture(TimelineViewModel timeline, double pressX)
        : base(timeline, TimelineSurface.Ruler, pressX)
    {
        SnapTargets = timeline.CollectSnapTargets();
    }

    protected internal override void OnStarted()
    {
        if (T.Playback.IsPlaying) T.Playback.Pause();
    }

    public override bool FollowsPointer => true;

    public override void Move(double x, double y, InputModifiers mods)
    {
        double ms = T.XToMs(x);
        T.Playhead.Ms = T.Grid.ClampTime(mods.HasFlag(InputModifiers.Shift) ? SnapPlayhead(ms) : T.Grid.QuantizeTime(ms));
    }

    /// <summary>
    /// 按住 Shift 拖动游标时的落点: 阈值 (<see cref="Snapper.DefaultThresholdPx"/>) 内有吸附目标 (所有关键帧 —— 包括折叠着看不见的、note、
    /// 图层入点/出点、拍号点、工作区两端、合成结尾, 见 <see cref="TimelineViewModel.CollectSnapTargets"/>) 时停在离指针最近的那个上
    /// (精确地停在它的时刻, 不再取到最小单位, 否则不在单位上的关键帧吸不上); 否则吸到最近的网格线 (不限距离)。
    /// </summary>
    private double SnapPlayhead(double ms)
    {
        var rulers = T.Rulers;
        double best = Snapper.DefaultThresholdPx / T.PxPerMs, target = double.NaN;
        foreach (var t in SnapTargets ??= T.CollectSnapTargets())
        {
            double tm = rulers.ToMs(t), d = Math.Abs(tm - ms);
            if (double.IsFinite(tm) && d <= best)
            {
                best = d;
                target = tm;
            }
        }
        if (double.IsFinite(target)) return target;
        return T.Grid.QuantizeTime(rulers.ToMs(T.Snapper.Snap(ms, rulers, T.PxPerMs, thresholdPx: 1e9)));
    }
}

/// <summary>
/// 创建尺子状态里在时间尺上拖动把手 (状态和规则在 <see cref="RulerService"/>): 落点同关键帧 (吸附看工具条的"吸附", Shift 反转;
/// 只落在显示尺的刻度上, 吸附目标只取落在刻度上的)。取消时把手回到拖动前的位置。
/// </summary>
internal sealed class RulerHandleGesture : TimelineGesture
{
    public RulerHandleGesture(TimelineViewModel timeline, int handle, double pressX)
        : base(timeline, TimelineSurface.Ruler, pressX)
    {
        // 吸附目标同关键帧, 只取落在刻度上的 (尺子的端点要在刻度上)
        SnapTargets = timeline.CollectSnapTargets().Where(IsOnRulerTick).ToList();
        _handle = handle;
    }

    private readonly int _handle;

    protected internal override void OnStarted() => T.RulerService.BeginHandleDrag(_handle);

    /// <summary>
    /// 把手拖到 <paramref name="x"/>: 落点同关键帧 (吸附时吸到显示尺的刻度、关键帧等, 否则落到显示尺最近的刻度上);
    /// 不能落的位置由 <see cref="RulerService.DragHandleTo"/> 处理。
    /// </summary>
    public override void Move(double x, double y, InputModifiers mods)
    {
        var service = T.RulerService;
        if (!service.IsCreating || service.DraggingHandle < 0) return;
        double ms = T.Rulers.ToMs(service.HandleFrom) + T.XToMs(x) - PressTimeMs;
        service.DragHandleTo(T.PlaceTime(ms, T.Snapper.ShouldSnap(mods), SnapTargets));
    }

    public override void Release(double x, double y, InputModifiers mods) => T.RulerService.EndHandleDrag();

    public override void Cancel() => T.RulerService.RestoreHandle();

    protected override void OnFinished() => T.RulerService.ClearHandle();

    /// <summary>时间引用落在某把尺子的刻度上 (母尺: 最小单位上; 毫秒尺不算)。</summary>
    private static bool IsOnRulerTick(TimeRef t) =>
        t.Ruler == RulerId.Beat ? Math.Abs(t.Local * MeterMap.UnitsPerBeat - Math.Round(t.Local * MeterMap.UnitsPerBeat)) < 1e-9
        : t.Ruler != RulerId.Time && t.IsOnTick;
}

/// <summary>
/// 尺子道上按下一把尺子 (已选中它) 之后拖动 (超过拖动阈值才算), 等分数都不变:
/// <list type="bullet">
/// <item>按在尺子本身 (<see cref="RulerBarZone.Body"/>): 整体移动它的落点 (见 <see cref="RulerEdits.Shifted"/>) —— 两端沿着它们挂的尺子一起移动,
/// 落在那里显示的刻度上; 挂在它刻度上的尺子、note、关键帧引用的是刻度, 跟着移动 (挂在它上面的尺子一直高亮)。</item>
/// <item>按在一端 (<see cref="RulerBarZone.StartEdge"/> / <see cref="RulerBarZone.EndEdge"/>): 只移动这一端的落点 (见 <see cref="RulerEdits.EndpointMoved"/>),
/// 刻度跟着拉伸。</item>
/// </list>
/// 能落的刻度见 <see cref="RulerEdits.LandingTargets"/> (不能落在它自己、挂在它上面的尺子、自由尺上, 不能进 BPM 为 0 的冻结);
/// 母尺上是吸附细分 (显示的网格), 按住 Shift 是最小单位。不合法的位置 (起点越过终点、长度为 0 等) 停在上一个合法的位置。
/// 拖动时直接改 (在事务里, 一步撤销), 时间线上跟着它的东西随之移动; Esc 回到原样。拖动期间尺子道按按下时的排法画, 不重排。
/// </summary>
internal sealed class RulerLaneDragGesture : TimelineGesture
{
    private readonly DisplayRulerMap _targets;
    private readonly double _startMs, _endMs;
    private Core.History.Transaction? _tx;

    public RulerLaneDragGesture(TimelineViewModel timeline, Ruler ruler, RulerBarZone zone, RulerLaneLayout layout, double pressX, double pressY)
        : base(timeline, TimelineSurface.RulerLane, pressX, pressY)
    {
        Original = ruler;
        Current = ruler;
        Zone = zone;
        Layout = layout;
        _targets = timeline.RulerService.LandingTargets(ruler);
        _startMs = timeline.Rulers.ToMs(ruler.Start);
        _endMs = timeline.Rulers.ToMs(ruler.End);
    }

    /// <summary>播放时时间轴照常跟着游标滚动 (同以前)。</summary>
    public override bool PausesPlaybackFollow => false;

    /// <summary>原来的尺子。</summary>
    public Ruler Original { get; }

    /// <summary>现在的样子 (已经改到谱面里)。</summary>
    public Ruler Current { get; private set; }

    /// <summary>拖的是哪里: 尺子本身 (整体移动) 或哪一端。</summary>
    public RulerBarZone Zone { get; }

    /// <summary>超过了拖动阈值, 开始拖动了。</summary>
    public bool Started => _tx is not null;

    /// <summary>按下时尺子道的排法 (拖动期间不重排)。</summary>
    public RulerLaneLayout Layout { get; }

    private string Description => Zone == RulerBarZone.Body ? "移动尺子" : "拖动尺子端点";

    public override void Move(double x, double y, InputModifiers mods)
    {
        if (_tx is null)
        {
            if (!PastThresholdX(x) || !T.Rulers.Contains(Original.Id)) return;
            _tx = T.Session.BeginInteractiveEdit(Description);
        }
        var rulers = T.Rulers;
        double delta = T.XToMs(x) - PressTimeMs;
        int division = T.RulerService.LandingDivision(fine: mods.HasFlag(InputModifiers.Shift));
        var changed = Zone switch
        {
            RulerBarZone.StartEdge => RulerEdits.EndpointMoved(rulers, _targets, Original, true, _startMs + delta, division),
            RulerBarZone.EndEdge => RulerEdits.EndpointMoved(rulers, _targets, Original, false, _endMs + delta, division),
            _ => RulerEdits.Shifted(rulers, _targets, Original, delta, division),
        };
        if (changed is null || changed == Current) return;
        T.RulerService.ApplyMove(Original, changed, Description);
        Current = changed;
        T.Invalidate();
    }

    /// <summary>松开: 拖动过就提交 (一步撤销); 没拖动只是选中。</summary>
    public override void Release(double x, double y, InputModifiers mods) => _tx?.Commit();

    /// <summary>Esc、失去指针捕获: 回到原样。</summary>
    public override void Cancel() => _tx?.Rollback();
}
