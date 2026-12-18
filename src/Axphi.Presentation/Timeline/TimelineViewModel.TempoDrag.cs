using Axphi.Core.Animation;
using Axphi.Core.Timing;

namespace Axphi.Presentation.Timeline;

/// <summary>
/// 拖动 BPM 关键帧时时间线怎么动 (设置 → 编辑器 → 时间线, 本机)。拖动 BPM 关键帧会改变它前后的速度,
/// 按拍放置的东西 (小节线、拍线、note、其他关键帧) 都会跟着移动。三种方式都是一步撤销, Esc 全部恢复 (包括时间游标)。
/// </summary>
public enum TempoDragMode
{
    /// <summary>
    /// 实时 B (默认): 每次移动都改谱面, 时间线按新的速度画, 时间游标保持在原来的拍上 (跟着小节走);
    /// 关键帧放在"放上去以后它画在鼠标下"的位置。吸附: 每条候选线按"关键帧放在它上面以后它画在哪里"比较。
    /// </summary>
    KeyframeFollowsPointer,

    /// <summary>
    /// 实验功能, 暂不可选 (设置里灰掉, 存过的回到实时 B; 手感不好, 也还没适配尺子)。
    /// 实时 A: 同样实时改、实时画, 游标保持在原来的拍上; 关键帧放在鼠标下 (按当前画出来的网格, 吸附到它), 网格移动后程序把鼠标移到关键帧上。
    /// </summary>
    PointerFollowsKeyframe,

    /// <summary>
    /// 冻结网格: 拖动中时间线按拖动开始时的速度画, 网格不动, 关键帧沿着这个网格移动、吸附; 松开后按新的速度重新排布,
    /// 视图横向滚动让抓着的关键帧留在鼠标下, 时间游标保持在原来的拍上。
    /// </summary>
    FrozenGrid,
}

public sealed partial class TimelineViewModel
{
    /// <summary>正在拖的关键帧里有 BPM 关键帧。</summary>
    private bool _tempoDrag;
    private TempoDragMode _tempoDragMode;
    /// <summary>拖动开始时的时间映射 (<see cref="RulerGraph.Snapshot"/>): 冻结网格时就是 <see cref="Rulers"/>; 实时 B 按它试放关键帧。</summary>
    private RulerGraph? _dragStartRulers;
    private RulerGraph? _frozenRulers;
    private MeterMap? _frozenMeters;
    /// <summary>按下处离抓着的关键帧多远 (像素, 实时方式下关键帧和鼠标保持这个距离)。</summary>
    private double _grabPx;
    private double _playheadMs0;
    /// <summary>拖动开始时游标所在的拍 (NaN: 游标在 BPM 为 0 的冻结中间, 拍分不出时刻, 不跟着拍走)。</summary>
    private double _playheadBeat0 = double.NaN;
    private double _pointerCorrection;

    /// <summary>拖动 BPM 关键帧中, 而且是冻结网格的方式: 时间线按拖动开始时的 BPM 画和换算 (网格不动)。</summary>
    public bool IsTempoFrozen => _frozenRulers is not null;

    /// <summary>
    /// 实时 A: 上一次移动后要把鼠标横向移动多少像素 (移到被拖的关键帧上); 取出后清零。视图在每次 <see cref="GraphPointerMoved"/> 之后取,
    /// 不为 0 时移动系统光标 (不能移动光标的系统上忽略, 下一次移动照常按鼠标处计算)。
    /// </summary>
    public double TakePointerCorrection()
    {
        double c = _pointerCorrection;
        _pointerCorrection = 0;
        return c;
    }

    /// <summary>开始拖动 (已经超过拖动阈值, 还没有修改谱面): 拖的有 BPM 关键帧时按设置准备。</summary>
    private void BeginTempoDrag()
    {
        if (!_dragItems.Any(d => d.Original is TempoKeyframe)) return;
        _tempoDrag = true;
        _tempoDragMode = Preferences.TempoDragMode;
        _dragStartRulers = Chart.Rulers.Snapshot();
        _grabPx = _pressX - MsToX(_dragAnchorMs);
        _playheadMs0 = Playhead.Ms;
        double beat = Chart.Rulers.ToLocal(RulerId.Beat, Playhead.Ms);
        _playheadBeat0 = double.IsFinite(beat) && Math.Abs(Chart.Rulers.ToMs(TimeRef.Beat(beat)) - Playhead.Ms) < 0.01 ? beat : double.NaN;
        if (_tempoDragMode == TempoDragMode.FrozenGrid) FreezeTempo(_dragStartRulers);
    }

    /// <summary>松开 (提交之前): 冻结网格时按新的 BPM 重新排布, 抓着的关键帧留在鼠标下, 游标回到它原来的拍上。实时方式下什么都不用做。</summary>
    private void EndTempoDrag()
    {
        if (!_tempoDrag || _tempoDragMode != TempoDragMode.FrozenGrid) return;
        ThawTempo(keepAnchor: true);
        FollowPlayheadBeat();
    }

    /// <summary>Esc (谱面已经回滚): 游标回到拖动前的位置。</summary>
    private void CancelTempoDrag()
    {
        if (_tempoDrag) Playhead.Ms = _playheadMs0;
    }

    /// <summary>交互结束: 清掉拖动 BPM 关键帧的状态。</summary>
    private void ResetTempoDrag()
    {
        ThawTempo(keepAnchor: false);
        _tempoDrag = false;
        _dragStartRulers = null;
        _playheadBeat0 = double.NaN;
        _pointerCorrection = 0;
    }

    /// <summary>实时方式: 游标保持在拖动开始时的拍上 (按新的 BPM 换算毫秒)。播放中不动它。</summary>
    private void FollowPlayheadBeat()
    {
        if (!double.IsFinite(_playheadBeat0) || Playback.IsPlaying) return;
        double ms = Chart.Rulers.ToMs(TimeRef.Beat(_playheadBeat0));
        if (double.IsFinite(ms)) Playhead.Ms = ms;
    }

    /// <summary>
    /// 拖动 BPM 关键帧中按设置移动之后: 实时方式下游标跟着拍走; 实时 A 算出要把鼠标移多少 (<see cref="TakePointerCorrection"/>)。
    /// </summary>
    private void AfterTempoDragMove(double x)
    {
        if (!_tempoDrag || _tempoDragMode == TempoDragMode.FrozenGrid) return;
        FollowPlayheadBeat();
        if (_tempoDragMode == TempoDragMode.PointerFollowsKeyframe && _dragAnchor is { } a)
        {
            double kx = MsToX(Rulers.ToMs(a.Current.Time)) + _grabPx;
            _pointerCorrection = double.IsFinite(kx) && Math.Abs(kx - x) >= 0.5 ? kx - x : 0;
        }
    }

    /// <summary>
    /// 拖到的时刻放进属性允许的尺子。BPM 关键帧只能在 B0 / T0 上: 别的尺子 (例如连音尺) 上的目标按 <paramref name="rulers"/>
    /// (和算出目标用的是同一份) 换成 B0 的拍; 属性自己的换算按的是谱面现在的 BPM。
    /// </summary>
    private static TimeRef CoerceDragTime(IAnimatedProperty property, TimeRef t, RulerGraph rulers) =>
        property is TempoProperty && t.Ruler != RulerId.Beat && t.Ruler != RulerId.Time
            ? TimeRef.Beat(Snapper.Normalize(rulers.ToBeat(t)))
            : property.CoerceTime(t);

    /// <summary>
    /// 拖动的 BPM 关键帧要放在 B0 上一个按新的 BPM 到不了的拍 (在 BPM 为 0 的无限冻结之后: 冻结里拍子不走) 时, 改放在 T0 上
    /// 它在 <paramref name="rulers"/> (算出目标用的那一份) 上的毫秒 (取整), 不会拖丢 (毫秒尺上的关键帧总能到达, 而且会结束冻结)。
    /// 从最早的一个改起, 每改一个重新检查 (它结束了冻结, 后面的也许就到得了)。
    /// </summary>
    private void KeepTempoKeyframesReachable(List<(DragItem Item, TimeRef Time)> targets, RulerGraph rulers)
    {
        var tempoIdx = Enumerable.Range(0, targets.Count).Where(i => targets[i].Item.Original is TempoKeyframe).ToList();
        if (tempoIdx.Count == 0) return;
        var trial = Chart.Tempo.Snapshot();
        for (int round = 0; round < tempoIdx.Count; round++)
        {
            var list = Chart.Tempo.Keyframes.ToList();
            foreach (int i in tempoIdx)
            {
                int at = list.FindIndex(k => ReferenceEquals(k, targets[i].Item.Current));
                if (at >= 0) list[at] = (TempoKeyframe)targets[i].Item.Current with { Time = targets[i].Time };
            }
            trial.SetKeyframes(list);
            int lost = -1;
            double lostMs = double.PositiveInfinity;
            foreach (int i in tempoIdx)
            {
                var t = targets[i].Time;
                if (t.Ruler != RulerId.Beat || double.IsFinite(trial.BeatToMs(t.Local))) continue;
                double ms = rulers.ToMs(t);
                if (lost < 0 || ms < lostMs) { lost = i; lostMs = ms; }
            }
            if (lost < 0) return;
            if (!double.IsFinite(lostMs)) lostMs = rulers.ToMs(targets[lost].Item.Original.Time);
            if (!double.IsFinite(lostMs)) return;
            targets[lost] = (targets[lost].Item, TimeRef.Ms(Math.Round(lostMs)));
        }
    }

    // ================= 冻结网格 =================

    /// <summary>
    /// 把时间线用的尺子和拍号表换成拖动开始时的副本。拖动中谱面照常实时修改 (预览、播放听到的是新的 BPM),
    /// 但时间线上的网格、刻度、尺子道、关键帧、note、连接条都按副本画, 不会跟着移动; 被拖的关键帧沿着这个网格移动、吸附。
    /// </summary>
    private void FreezeTempo(RulerGraph rulers)
    {
        var meters = new MeterMap(rulers);
        meters.SetPoints(Chart.Meters.Points);
        _frozenRulers = rulers;
        _frozenMeters = meters;
    }

    /// <summary>
    /// 结束冻结, 时间线按新的 BPM 重新排布。<paramref name="keepAnchor"/>: 横向滚动, 让抓着的关键帧留在原来的位置 (鼠标下),
    /// 视图不会在正看着的地方跳一下; 其他东西按各自位置的变化相对它移动 (滚动到头时做不到)。
    /// </summary>
    private void ThawTempo(bool keepAnchor)
    {
        if (_frozenRulers is null) return;
        double before = keepAnchor && _dragAnchor is { } a ? Rulers.ToMs(a.Current.Time) : double.NaN;
        _frozenRulers = null;
        _frozenMeters = null;
        if (_dragAnchor is { } b && double.IsFinite(before))
        {
            double after = Rulers.ToMs(b.Current.Time);
            if (double.IsFinite(after) && after != before)
            {
                ScrollMs += after - before;
                ClampScroll();
            }
        }
        OnPropertyChanged(nameof(PlayheadBeat));
        Invalidate();
    }

    // ================= 实时 B: 关键帧贴着鼠标 =================

    /// <summary>
    /// 实时 B: 抓着的关键帧应该放在哪里, 才能 (连同一起拖的其他 BPM 关键帧, 按新的 BPM) 正好画在 <paramref name="targetX"/>。
    /// 在拍上二分查找 (一般是单调的; 找不到区间时用当前网格上指针处的拍)。不吸附时落到最小单位;
    /// 吸附时每条候选线 (B0 的吸附细分、派生尺子的刻度、其他关键帧 / note 等目标、游标) 都算出"关键帧放在它上面以后画在哪里", 取离指针最近且在吸附距离内的。
    /// <para>指针在 BPM 为 0 的冻结里 (或冻结结束的那一刻) 时, 拍上没有哪个位置能画在指针下 (冻结里拍子不走, B0 上更大的拍要等冻结结束,
    /// 而结束冻结的可能正是这个关键帧): 这时放在 T0 上指针处的整毫秒 (同冻结里的其他放置, 见 <see cref="Snapper.Place"/>)。</para>
    /// </summary>
    private TimeRef SolveAnchorUnderPointer(double targetX, bool snap)
    {
        var start = _dragStartRulers!;
        var anchor = _dragAnchor!;
        var scratch = start.Snapshot();
        var originals = start.Tempo.Keyframes.ToList();
        var anchorFrom = anchor.Original.Time;
        var tempoItems = _dragItems.Where(d => d.Original is TempoKeyframe).ToList();

        // 关键帧放在 to 上 (其他一起拖的 BPM 关键帧等量平移) 时, 它画在哪里; 留下的 scratch 就是这样放的
        double XIf(TimeRef to)
        {
            var list = originals.ToList();
            foreach (var d in tempoItems)
            {
                int i = list.FindIndex(k => ReferenceEquals(k, d.Original));
                if (i < 0) continue;
                var t = ReferenceEquals(d, anchor) ? to : Snapper.Shift(d.Original.Time, anchorFrom, to, start);
                list[i] = (TempoKeyframe)d.Original with { Time = CoerceDragTime(d.Property, t, start) };
            }
            scratch.Tempo.SetKeyframes(list);
            double x = MsToX(scratch.ToMs(CoerceDragTime(anchor.Property, to, start)));
            return double.IsNaN(x) ? double.PositiveInfinity : x;
        }

        double guess = Rulers.ToLocal(RulerId.Beat, XToMs(targetX));
        if (!double.IsFinite(guess)) guess = start.ToBeat(anchorFrom);
        double beat = SolveIncreasing(b => XIf(TimeRef.Beat(b)), targetX, guess);
        int units = UnitsPerBeat;
        // 解出的拍画不到指针下 (相差超过 1 像素): 指针在冻结里, 拍到不了, 放在 T0 上
        bool frozen = !(Math.Abs(XIf(TimeRef.Beat(beat)) - targetX) <= 1);
        var free = frozen
            ? TimeRef.Ms(Math.Round(XToMs(targetX)))
            : TimeRef.Beat(Snapper.Normalize(Math.Round(beat * units) / units));
        if (!snap) return free;

        double threshold = Snapper.DefaultThresholdPx, best = threshold;
        TimeRef? pick = null;
        double Consider(TimeRef c, bool tieWins)
        {
            double xc = XIf(c), d = Math.Abs(xc - targetX);
            if (d < best || (tieWins && d <= best)) { best = d; pick = c; }
            return xc;
        }

        // B0 的吸附细分: 从最近的一条向两边找, 超出吸附距离就停 (单调)
        if (start.Find(RulerId.Beat) is { SnapEnabled: true, Visible: true })
        {
            int div = Math.Max(1, Snapper.BeatDivision);
            double k0 = Math.Round(beat * div);
            TimeRef Line(double k) => TimeRef.Beat(Snapper.Normalize(k / div));
            Consider(Line(k0), true);
            for (int s = 1; s <= 64 && Consider(Line(k0 + s), true) - targetX <= threshold; s++) { }
            for (int s = 1; s <= 64 && targetX - Consider(Line(k0 - s), true) <= threshold; s++) { }
        }

        // 派生尺子的刻度、其他目标: 先按"关键帧放在指针处"粗筛, 再逐个试放
        XIf(TimeRef.Beat(beat));
        double anchorMs = scratch.ToMs(TimeRef.Beat(beat));
        var candidates = new List<TimeRef>();
        foreach (var r in start.Rulers)
        {
            if (r.IsRoot || !r.SnapEnabled || !r.Visible) continue;
            double local = Math.Round(scratch.ToLocal(r.Id, anchorMs));
            for (double k = local - 1; k <= local + 1; k++)
                if (k >= 0 && k <= r.Segments) candidates.Add(new TimeRef(r.Id, k));
        }
        int gridCount = candidates.Count;
        if (_snapTargets is { } targets)
            foreach (var t in targets)
                if (Math.Abs(MsToX(scratch.ToMs(t)) - targetX) <= 4 * threshold) candidates.Add(t);
        for (int i = 0; i < candidates.Count; i++) Consider(candidates[i], i < gridCount);

        // 冻结里: 游标停在毫秒上 (拖动中不动), 严格更近时才选
        if (frozen && !double.IsFinite(_playheadBeat0) && Math.Abs(MsToX(_playheadMs0) - targetX) < best)
            pick = TimeRef.Ms(_playheadMs0);
        // 游标 (保持在它的拍上): 严格更近时才选
        if (double.IsFinite(_playheadBeat0))
        {
            var p = TimeRef.Beat(Snapper.Normalize(Math.Round(_playheadBeat0 * units) / units));
            if (Math.Abs(XIf(p) - targetX) < best) pick = p;
        }
        return pick ?? free;
    }

    /// <summary>
    /// 解 f(b) = <paramref name="target"/> (f 一般单调递增; 非有限值当作 +∞): 从 <paramref name="guess"/> 起倍增步长找到区间再二分。
    /// 找不到区间 (不单调、或怎么放都到不了) 时返回 <paramref name="guess"/>。
    /// </summary>
    internal static double SolveIncreasing(Func<double, double> f, double target, double guess)
    {
        double F(double b) => f(b) is var v && double.IsNaN(v) ? double.PositiveInfinity : v;
        double fg = F(guess);
        if (Math.Abs(fg - target) < 1e-9) return guess;
        double lo, hi, step = 1;
        if (fg < target)
        {
            lo = guess;
            hi = guess + step;
            while (F(hi) < target)
            {
                lo = hi;
                step *= 2;
                hi = lo + step;
                if (step > 1e6) return guess;
            }
        }
        else
        {
            hi = guess;
            lo = guess - step;
            while (F(lo) >= target)
            {
                hi = lo;
                step *= 2;
                lo = hi - step;
                if (step > 1e6) return guess;
            }
        }
        for (int i = 0; i < 80 && hi - lo > 1e-9; i++)
        {
            double m = (lo + hi) / 2;
            if (F(m) < target) lo = m;
            else hi = m;
        }
        return (lo + hi) / 2;
    }
}
