using Axphi.Core.Animation;
using Axphi.Core.Timing;
using Axphi.Presentation.Services;

namespace Axphi.Presentation.Timeline.Gestures;

/// <summary>
/// 拖动关键帧: 拖的有 BPM 关键帧时 (见 <see cref="TempoDragMode"/>)。拖动 BPM 关键帧会改变它前后的速度,
/// 按拍放置的东西 (小节线、拍线、note、其他关键帧) 都会跟着移动; 三种方式都是一步撤销, Esc 全部恢复 (包括时间游标)。
/// </summary>
internal sealed partial class KeyframeDragGesture
{
    /// <summary>正在拖的关键帧里有 BPM 关键帧。</summary>
    private bool _tempoDrag;
    private TempoDragMode _tempoDragMode;
    /// <summary>拖动开始时的时间映射 (<see cref="RulerGraph.Snapshot"/>): 冻结网格时就是时间线的 Rulers; 实时 B 按它试放关键帧。</summary>
    private RulerGraph? _dragStartRulers;
    /// <summary>按下处离抓着的关键帧多远 (像素, 实时方式下关键帧和鼠标保持这个距离)。</summary>
    private double _grabPx;
    private double _playheadMs0;
    /// <summary>拖动开始时游标所在的拍 (NaN: 游标在 BPM 为 0 的冻结中间, 拍分不出时刻, 不跟着拍走)。</summary>
    private double _playheadBeat0 = double.NaN;
    private double _pointerCorrection;

    /// <summary>
    /// 实时 A: 上一次移动后要把鼠标横向移动多少像素 (移到被拖的关键帧上); 取出后清零 (见 <see cref="TimelineViewModel.TakePointerCorrection"/>)。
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
        if (!_items.Any(d => d.Original is TempoKeyframe)) return;
        var chart = T.Chart;
        _tempoDrag = true;
        _tempoDragMode = T.Preferences.TempoDragMode;
        _dragStartRulers = chart.Rulers.Snapshot();
        _grabPx = PressX - T.MsToX(_anchorMs);
        _playheadMs0 = T.Playhead.Ms;
        _playheadBeat0 = TimePlacement.BeatAt(T.Playhead.Ms, chart.Rulers);
        // 冻结网格: 时间线用的尺子和拍号表换成拖动开始时的副本 (见 TimeGrid.UseSnapshot)。拖动中谱面照常实时修改 (预览、播放听到的是新的 BPM),
        // 但时间线上的网格、刻度、尺子道、关键帧、note、连接条都按副本画, 不会跟着移动; 被拖的关键帧沿着这个网格移动、吸附
        if (_tempoDragMode == TempoDragMode.FrozenGrid) T.Grid.UseSnapshot(_dragStartRulers);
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
        if (_tempoDrag) T.Playhead.Ms = _playheadMs0;
    }

    /// <summary>手势结束: 还冻结着就解冻。</summary>
    private void ResetTempoDrag()
    {
        ThawTempo(keepAnchor: false);
        _pointerCorrection = 0;
    }

    /// <summary>实时方式: 游标保持在拖动开始时的拍上 (按新的 BPM 换算毫秒)。播放中不动它。</summary>
    private void FollowPlayheadBeat()
    {
        if (!double.IsFinite(_playheadBeat0) || T.Playback.IsPlaying) return;
        double ms = T.Chart.Rulers.ToMs(TimeRef.Beat(_playheadBeat0));
        if (double.IsFinite(ms)) T.Playhead.Ms = ms;
    }

    /// <summary>
    /// 拖动 BPM 关键帧中按设置移动之后: 实时方式下游标跟着拍走; 实时 A 算出要把鼠标移多少 (<see cref="TakePointerCorrection"/>)。
    /// </summary>
    private void AfterTempoDragMove(double x)
    {
        if (!_tempoDrag || _tempoDragMode == TempoDragMode.FrozenGrid) return;
        FollowPlayheadBeat();
        if (_tempoDragMode == TempoDragMode.PointerFollowsKeyframe)
        {
            double kx = T.MsToX(T.Rulers.ToMs(_anchor.Current.Time)) + _grabPx;
            _pointerCorrection = double.IsFinite(kx) && Math.Abs(kx - x) >= 0.5 ? kx - x : 0;
        }
    }

    /// <summary>
    /// 拖到的时刻放进属性允许的尺子。BPM 关键帧只能在 B0 / T0 上: 别的尺子 (例如连音尺) 上的目标按 <paramref name="rulers"/>
    /// (和算出目标用的是同一份) 换成 B0 的拍; 属性自己的换算按的是谱面现在的 BPM。
    /// </summary>
    private static TimeRef CoerceDragTime(IAnimatedProperty property, TimeRef t, RulerGraph rulers) =>
        property is TempoProperty && t.Ruler != RulerId.Beat && t.Ruler != RulerId.Time
            ? TimeRef.Beat(TimePlacement.Normalize(rulers.ToBeat(t)))
            : property.CoerceTime(t);

    /// <summary>
    /// 拖动的 BPM 关键帧不会拖丢: 要放在按新的 BPM 到不了的拍上的改放在 T0 上 (见 <see cref="TimePlacement.KeepTempoKeyframesReachable"/>;
    /// <paramref name="rulers"/> 是算出目标用的那一份)。
    /// </summary>
    private void KeepTempoKeyframesReachable(List<(DragItem Item, TimeRef Time)> targets, RulerGraph rulers)
    {
        var tempoIdx = Enumerable.Range(0, targets.Count).Where(i => targets[i].Item.Original is TempoKeyframe).ToList();
        if (tempoIdx.Count == 0) return;
        var times = tempoIdx.Select(i => targets[i].Time).ToArray();
        TimePlacement.KeepTempoKeyframesReachable(T.Chart.Tempo, tempoIdx.Select(i => (TempoKeyframe)targets[i].Item.Current).ToList(), times,
            tempoIdx.Select(i => rulers.ToMs(targets[i].Item.Original.Time)).ToList(), rulers);
        for (int j = 0; j < tempoIdx.Count; j++) targets[tempoIdx[j]] = (targets[tempoIdx[j]].Item, times[j]);
    }

    /// <summary>
    /// 结束冻结, 时间线按新的 BPM 重新排布。<paramref name="keepAnchor"/>: 横向滚动, 让抓着的关键帧留在原来的位置 (鼠标下),
    /// 视图不会在正看着的地方跳一下; 其他东西按各自位置的变化相对它移动 (滚动到头时做不到)。
    /// </summary>
    private void ThawTempo(bool keepAnchor)
    {
        var grid = T.Grid;
        if (!grid.HasSnapshot) return;
        double before = keepAnchor ? T.Rulers.ToMs(_anchor.Current.Time) : double.NaN;
        grid.ClearSnapshot();
        if (double.IsFinite(before))
        {
            double after = T.Rulers.ToMs(_anchor.Current.Time);
            if (double.IsFinite(after) && after != before) T.ScrollByMs(after - before);
        }
        T.OnTempoGridChanged();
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
        var anchor = _anchor;
        var scratch = start.Snapshot();
        var originals = start.Tempo.Keyframes.ToList();
        var anchorFrom = anchor.Original.Time;
        var tempoItems = _items.Where(d => d.Original is TempoKeyframe).ToList();

        // 关键帧放在 to 上 (其他一起拖的 BPM 关键帧等量平移) 时, 它画在哪里; 留下的 scratch 就是这样放的
        double XIf(TimeRef to)
        {
            var list = originals.ToList();
            foreach (var d in tempoItems)
            {
                int i = list.FindIndex(k => ReferenceEquals(k, d.Original));
                if (i < 0) continue;
                var t = ReferenceEquals(d, anchor) ? to : TimePlacement.Shift(d.Original.Time, anchorFrom, to, start);
                list[i] = (TempoKeyframe)d.Original with { Time = CoerceDragTime(d.Property, t, start) };
            }
            scratch.Tempo.SetKeyframes(list);
            double x = T.MsToX(scratch.ToMs(CoerceDragTime(anchor.Property, to, start)));
            return double.IsNaN(x) ? double.PositiveInfinity : x;
        }

        double guess = T.Rulers.ToLocal(RulerId.Beat, T.XToMs(targetX));
        if (!double.IsFinite(guess)) guess = start.ToBeat(anchorFrom);
        double beat = SolveIncreasing(b => XIf(TimeRef.Beat(b)), targetX, guess);
        int units = T.UnitsPerBeat;
        // 解出的拍画不到指针下 (相差超过 1 像素): 指针在冻结里, 拍到不了, 放在 T0 上
        bool frozen = !(Math.Abs(XIf(TimeRef.Beat(beat)) - targetX) <= 1);
        var free = frozen
            ? TimeRef.Ms(Math.Round(T.XToMs(targetX)))
            : TimeRef.Beat(TimePlacement.Normalize(Math.Round(beat * units) / units));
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
            int div = Math.Max(1, T.Snapper.BeatDivision);
            double k0 = Math.Round(beat * div);
            TimeRef Line(double k) => TimeRef.Beat(TimePlacement.Normalize(k / div));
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
                if (k >= 0 && k <= scratch.MaxLocal(r.Id)) candidates.Add(new TimeRef(r.Id, k));
        }
        int gridCount = candidates.Count;
        if (SnapTargets is { } targets)
            foreach (var t in targets)
                if (Math.Abs(T.MsToX(scratch.ToMs(t)) - targetX) <= 4 * threshold) candidates.Add(t);
        for (int i = 0; i < candidates.Count; i++) Consider(candidates[i], i < gridCount);

        // 冻结里: 游标停在毫秒上 (拖动中不动), 严格更近时才选
        if (frozen && !double.IsFinite(_playheadBeat0) && Math.Abs(T.MsToX(_playheadMs0) - targetX) < best)
            pick = TimeRef.Ms(_playheadMs0);
        // 游标 (保持在它的拍上): 严格更近时才选
        if (double.IsFinite(_playheadBeat0))
        {
            var p = TimeRef.Beat(TimePlacement.Normalize(Math.Round(_playheadBeat0 * units) / units));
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
