using Axphi.Core.Animation;

namespace Axphi.Core.Timing;

/// <summary>
/// BPM 关键帧。位置只能在 B0 或 T0 上, 否则会循环依赖。与其他关键帧一样按引用区分 (时间线的选择、拖动、撤销都靠引用)。
/// <para>缓动 (<see cref="Easing"/>) 作用于到下一个 BPM 关键帧的这一段, 默认定格 (常值, 到下一个关键帧时跳变)。
/// 不是定格时这一段是一条 BPM 曲线, 实际生效的是按拍等分成 <see cref="Steps"/> 份的阶梯, 每份的值按 <see cref="Blend"/> 采样
/// (null = 积分相等, 否则下和 → 上和之间的比例), 见 <see cref="TempoCurve"/>。</para>
/// </summary>
public sealed record TempoKeyframe(TimeRef Time, double Bpm) : IKeyframe
{
    private readonly Easing _easing = Easing.Hold;
    private readonly int _steps = TempoCurve.DefaultSteps;
    private readonly double? _blend;

    /// <summary>到下一个 BPM 关键帧的缓动; 默认定格。</summary>
    public Easing Easing
    {
        get => _easing;
        init => _easing = value ?? Easing.Hold;
    }

    /// <summary>BPM 曲线的等分数 (采样数) N, 限制在 <see cref="TempoCurve.MinSteps"/>~<see cref="TempoCurve.MaxSteps"/>。定格时不起作用。</summary>
    public int Steps
    {
        get => _steps;
        init => _steps = Math.Clamp(value, TempoCurve.MinSteps, TempoCurve.MaxSteps);
    }

    /// <summary>采样方式: null = 积分相等 (默认); 否则是下和 (0) → 上和 (1) 之间的比例。定格时不起作用。</summary>
    public double? Blend
    {
        get => _blend;
        init => _blend = value is { } v && double.IsFinite(v) ? Math.Clamp(v, 0, 1) : null;
    }

    public object BoxedValue => Bpm;
    public IKeyframe WithTime(TimeRef time) => this with { Time = time };
    public IKeyframe WithEasing(Easing easing) => this with { Easing = easing };
    public IKeyframe WithValue(object value) => this with { Bpm = Convert.ToDouble(value) };

    /// <summary>曲线设置 (缓动、等分数、采样方式) 和 <paramref name="other"/> 相同。</summary>
    public bool SameCurve(TempoKeyframe other) => Easing.Equals(other.Easing) && Steps == other.Steps && Blend == other.Blend;

    public bool Equals(TempoKeyframe? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
}

/// <summary>一段恒定 BPM 的区间, 从 (<see cref="Ms"/>, <see cref="Beat"/>) 开始, 到下一段开始为止。</summary>
public readonly record struct TempoSegment(double Ms, double Beat, double Bpm);

/// <summary>
/// 一段 BPM 为 0 的冻结: [<see cref="StartMs"/>, <see cref="EndMs"/>) 里拍子停在 <see cref="Beat"/> 上。
/// <see cref="EndMs"/> 为 +∞ 时是无限冻结 (后面没有能结束它的关键帧)。
/// </summary>
public readonly record struct TempoFreeze(double StartMs, double EndMs, double Beat)
{
    public bool IsEndless => double.IsPositiveInfinity(EndMs);
}

/// <summary>
/// 节拍 ↔ 毫秒映射。BPM 允许为 0 (时间冻结), 不允许为负。
/// <para>缓动不是定格的 BPM 关键帧到下一个关键帧之间是一条 BPM 曲线, 按阶梯生效 (见 <see cref="TempoCurve"/>、<see cref="Ramps"/>):
/// <see cref="Segments"/> 里就是一份份的常值, 所有换算 (以及在它上面的尺子、note、关键帧、音频、导出) 都按阶梯。</para>
/// <para>冻结期间拍子不前进, 因此"拍 → 毫秒"是一对多的: 约定取冻结的起点。冻结里 (包括结束冻结的那一刻) 的时刻只能用毫秒 (T0) 表示,
/// 所以 B0 上的关键帧结束不了冻结: 冻结只能由 T0 上的关键帧结束, 在它之前 B0 上拍数更大的位置都到不了 (见 <see cref="BeatToMs"/>)。
/// 冻结结束时拍子从冻结的那一拍接着走 (见 <see cref="Freezes"/>)。</para>
/// <para>时间零点为拍 0 = 0 毫秒 (音频偏移在播放层处理, 不在这里)。</para>
/// </summary>
public sealed class TempoMap
{
    private readonly List<TempoKeyframe> _keyframes = [];
    private TempoSegment[] _segments = [];
    private TempoRamp[] _ramps = [];
    private TempoFreeze[] _freezes = [];
    private double _initialBpm;
    private bool _dirty = true;

    public TempoMap(double initialBpm = 120)
    {
        _initialBpm = ValidateBpm(initialBpm);
    }

    /// <summary>每次影响时间映射的修改都会递增。</summary>
    public long Version { get; private set; }

    /// <summary>没有关键帧覆盖 0 时刻时使用的 BPM。</summary>
    public double InitialBpm
    {
        get => _initialBpm;
        set
        {
            value = ValidateBpm(value);
            if (value == _initialBpm) return;
            _initialBpm = value;
            Invalidate();
        }
    }

    public IReadOnlyList<TempoKeyframe> Keyframes => _keyframes;

    public IReadOnlyList<TempoSegment> Segments
    {
        get { EnsureBuilt(); return _segments; }
    }

    /// <summary>所有 BPM 为 0 的冻结 (相邻的合并), 按时间排序。最后一个可能是无限冻结。</summary>
    public IReadOnlyList<TempoFreeze> Freezes
    {
        get { EnsureBuilt(); return _freezes; }
    }

    /// <summary>
    /// 能到达的最大拍: 最后是无限冻结时是冻结的那一拍 (更大的拍 <see cref="BeatToMs"/> 为 +∞), 否则 +∞。
    /// 画网格等按拍取范围时用它截断, 免得一端是无穷远。
    /// </summary>
    public double MaxReachableBeat
    {
        get
        {
            EnsureBuilt();
            var last = _segments[^1];
            return last.Bpm > 0 ? double.PositiveInfinity : last.Beat;
        }
    }

    /// <summary>
    /// <paramref name="ms"/> 所在的冻结 (StartMs &lt; ms &lt; EndMs, 两端不算); 不在冻结里时为 null。
    /// 冻结的起点就是那一拍 (B0 能表示), 终点是拍子重新开始走的地方 (毫秒尺上的关键帧)。
    /// </summary>
    public TempoFreeze? FreezeAt(double ms)
    {
        foreach (var f in Freezes)
        {
            if (f.StartMs >= ms) break;
            if (ms < f.EndMs) return f;
        }
        return null;
    }

    /// <summary>所有 BPM 曲线段 (缓动不是定格、后面有关键帧的), 按时间排序。</summary>
    public IReadOnlyList<TempoRamp> Ramps
    {
        get { EnsureBuilt(); return _ramps; }
    }

    /// <summary>从 <paramref name="from"/> 开始的 BPM 曲线段 (按引用); 它是定格或后面没有关键帧时为 null。</summary>
    public TempoRamp? RampFrom(TempoKeyframe from)
    {
        foreach (var r in Ramps)
            if (ReferenceEquals(r.From, from)) return r;
        return null;
    }

    public void SetKeyframes(IEnumerable<TempoKeyframe> keyframes)
    {
        var list = keyframes.ToList();
        foreach (var k in list) Validate(k);
        _keyframes.Clear();
        _keyframes.AddRange(list);
        Invalidate();
    }

    public void AddKeyframe(TempoKeyframe keyframe)
    {
        Validate(keyframe);
        _keyframes.Add(keyframe);
        Invalidate();
    }

    public bool RemoveKeyframe(TempoKeyframe keyframe)
    {
        int i = IndexOf(keyframe);
        if (i < 0) return false;
        _keyframes.RemoveAt(i);
        Invalidate();
        return true;
    }

    public void ReplaceKeyframe(int index, TempoKeyframe keyframe)
    {
        Validate(keyframe);
        _keyframes[index] = keyframe;
        Invalidate();
    }

    public void InsertKeyframe(int index, TempoKeyframe keyframe)
    {
        Validate(keyframe);
        _keyframes.Insert(index, keyframe);
        Invalidate();
    }

    /// <summary>按引用查找, 找不到返回 -1。</summary>
    public int IndexOf(TempoKeyframe keyframe) => _keyframes.FindIndex(k => ReferenceEquals(k, keyframe));

    /// <summary>
    /// 现在的样子的副本 (同样的初始 BPM 和关键帧), 之后对这一份的修改不影响它。<see cref="Version"/> 与现在相同 (映射相同)。
    /// 见 <see cref="RulerGraph.Snapshot"/>。
    /// </summary>
    public TempoMap Snapshot()
    {
        var copy = new TempoMap(_initialBpm) { Version = Version };
        copy._keyframes.AddRange(_keyframes);
        return copy;
    }

    public double BpmAtMs(double ms)
    {
        EnsureBuilt();
        return _segments[FindByMs(ms)].Bpm;
    }

    public double MsToBeat(double ms)
    {
        EnsureBuilt();
        var s = _segments[FindByMs(ms)];
        return s.Beat + (ms - s.Ms) * s.Bpm / 60000.0;
    }

    /// <summary>
    /// 拍 → 毫秒。落在冻结点上的拍取冻结起点;
    /// 若最后一段是无限冻结而目标拍在其后, 返回 +∞ (永远到不了)。
    /// </summary>
    public double BeatToMs(double beat)
    {
        EnsureBuilt();
        // 最后一个 Beat < beat 的段 (严格小于, 保证冻结点取起点)
        int lo = 0, hi = _segments.Length - 1, found = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            if (_segments[mid].Beat < beat) { found = mid; lo = mid + 1; }
            else hi = mid - 1;
        }

        var s = _segments[found < 0 ? 0 : found];
        if (s.Bpm > 0) return s.Ms + (beat - s.Beat) * 60000.0 / s.Bpm;
        // 冻结段: 第一段在 0 处冻结时, 负拍无法到达, 归到 0
        return found < 0 ? s.Ms : double.PositiveInfinity;
    }

    private int FindByMs(double ms)
    {
        // 最后一个 Ms <= ms 的段
        int lo = 0, hi = _segments.Length - 1, found = 0;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            if (_segments[mid].Ms <= ms) { found = mid; lo = mid + 1; }
            else hi = mid - 1;
        }
        return found;
    }

    private void Invalidate()
    {
        _dirty = true;
        Version++;
    }

    private void EnsureBuilt()
    {
        if (!_dirty) return;
        (_segments, _ramps) = Build();
        _freezes = BuildFreezes(_segments);
        _dirty = false;
    }

    /// <summary>
    /// 把 B0 上的关键帧和 T0 上的关键帧各自排序后归并: 每次取"在当前速度下最早到达"的那个。负位置视为 0。
    /// <para>放下一个缓动不是定格的关键帧后, 它到下一个关键帧之间是 BPM 曲线 (见 <see cref="TryRamp"/>): 一次放下 N 份阶梯,
    /// 再把终点关键帧放在阶梯的终点上 (它也可能带曲线, 依次接下去)。</para>
    /// </summary>
    private (TempoSegment[], TempoRamp[]) Build()
    {
        var beatKfs = _keyframes.Where(k => k.Time.Ruler == RulerId.Beat)
            .OrderBy(k => k.Time.Local).ToArray();
        var timeKfs = _keyframes.Where(k => k.Time.Ruler == RulerId.Time)
            .OrderBy(k => k.Time.Local).ToArray();

        var segs = new List<TempoSegment> { new(0, 0, _initialBpm) };
        var ramps = new List<TempoRamp>();
        int i = 0, j = 0;
        while (i < beatKfs.Length || j < timeKfs.Length)
        {
            var cur = segs[^1];

            double beatCandidate = double.PositiveInfinity;
            if (i < beatKfs.Length)
            {
                double b = beatKfs[i].Time.Local;
                if (b <= cur.Beat) beatCandidate = cur.Ms;
                else if (cur.Bpm > 0) beatCandidate = cur.Ms + (b - cur.Beat) * 60000.0 / cur.Bpm;
            }

            double timeCandidate = j < timeKfs.Length ? Math.Max(timeKfs[j].Time.Local, cur.Ms) : double.PositiveInfinity;

            if (double.IsPositiveInfinity(beatCandidate) && double.IsPositiveInfinity(timeCandidate))
                break; // 剩下的节拍关键帧落在无限冻结之后, 永远到不了

            double ms;
            TempoKeyframe k;
            if (beatCandidate <= timeCandidate) { ms = beatCandidate; k = beatKfs[i++]; }
            else { ms = timeCandidate; k = timeKfs[j++]; }

            double beat = cur.Beat + (ms - cur.Ms) * cur.Bpm / 60000.0;
            Place(segs, ms, beat, k.Bpm);

            // 曲线段: 一段接一段 (终点关键帧也带曲线时继续)
            while (TryRamp(segs, k, ms, beat, beatKfs, ref i, timeKfs, ref j) is { } ramp)
            {
                ramps.Add(ramp);
                k = ramp.To;
                ms = ramp.EndMs;
                beat = ramp.EndBeat;
            }
        }
        return (segs.ToArray(), ramps.ToArray());
    }

    private static TempoFreeze[] BuildFreezes(TempoSegment[] segs)
    {
        var result = new List<TempoFreeze>();
        for (int i = 0; i < segs.Length; i++)
        {
            if (segs[i].Bpm > 0) continue;
            int j = i;
            while (j + 1 < segs.Length && segs[j + 1].Bpm <= 0) j++;
            double end = j + 1 < segs.Length ? segs[j + 1].Ms : double.PositiveInfinity;
            if (end > segs[i].Ms) result.Add(new TempoFreeze(segs[i].Ms, end, segs[i].Beat));
            i = j;
        }
        return result.ToArray();
    }

    /// <summary>在 (<paramref name="ms"/>, <paramref name="beat"/>) 处开始新的一段常值; 与上一段同一时刻时替换它 (拍不变)。</summary>
    private static void Place(List<TempoSegment> segs, double ms, double beat, double bpm)
    {
        var cur = segs[^1];
        var seg = new TempoSegment(ms, beat, bpm);
        if (ms == cur.Ms) segs[^1] = seg with { Beat = cur.Beat };
        else segs.Add(seg);
    }

    /// <summary>
    /// 刚放在 (<paramref name="msA"/>, <paramref name="beatA"/>) 的关键帧 <paramref name="k"/> 缓动不是定格时, 生成它到下一个关键帧的曲线段:
    /// 把第一份的常值写进它刚放下的那一段, 加上其余 N − 1 份, 再把终点关键帧放在阶梯的终点上 (并从待处理的列表里取走)。
    /// <para>下一个关键帧在 B0 或 T0 的两个候选中选: 各自按"终点是它"的曲线算出到达的毫秒, 取先到的 (相同时取 B0 的)。
    /// 每份的值和段长无关 (见 <see cref="TempoCurve"/>), 所以终点在 T0 上时段长 = 用时 / 每拍毫秒数。</para>
    /// 定格、后面没有关键帧、终点和起点在同一时刻、起止 BPM 都是 0 (冻结) 时没有曲线段, 返回 null (照常处理)。
    /// 选中的终点之前若还有另一个候选 (两个候选各按自己的曲线换算时才会出现), 它会在这一段的终点上被处理 (挤到终点)。
    /// </summary>
    private static TempoRamp? TryRamp(List<TempoSegment> segs, TempoKeyframe k, double msA, double beatA,
        TempoKeyframe[] beatKfs, ref int i, TempoKeyframe[] timeKfs, ref int j)
    {
        if (k.Easing is HoldEasing || !double.IsFinite(msA) || !double.IsFinite(beatA)) return null;
        var nb = i < beatKfs.Length ? beatKfs[i] : null;
        var nt = j < timeKfs.Length ? timeKfs[j] : null;
        if (nb is null && nt is null) return null;

        double[]? vb = null, vt = null;
        double lb = 0, msB = double.PositiveInfinity;
        if (nb is not null)
        {
            lb = nb.Time.Local - beatA;
            if (lb <= 0) return null; // 终点就在这里: 没有曲线
            vb = TempoCurve.StepValues(k.Bpm, nb.Bpm, k.Easing, k.Steps, k.Blend);
            msB = msA + lb * TempoCurve.MsPerBeat(vb);
        }
        double t = nt?.Time.Local ?? double.PositiveInfinity;
        bool useBeat = nb is not null && msB <= t;
        if (!useBeat && t <= msA) return null; // 终点就在这里: 没有曲线

        var to = useBeat ? nb! : nt!;
        if (k.Bpm == 0 && to.Bpm == 0) return null; // 冻结到冻结: 同定格
        double[] values;
        double length;
        if (useBeat)
        {
            values = vb!;
            length = lb;
        }
        else
        {
            values = vt = TempoCurve.StepValues(k.Bpm, nt!.Bpm, k.Easing, k.Steps, k.Blend);
            length = (t - msA) / TempoCurve.MsPerBeat(vt);
        }

        int n = values.Length;
        var bounds = new double[n + 1];
        bounds[0] = msA;
        double part = length / n;
        for (int p = 0; p < n; p++) bounds[p + 1] = bounds[p] + part * 60000.0 / values[p];
        double endBeat = useBeat ? nb!.Time.Local : beatA + length;
        if (useBeat) i++;
        else
        {
            bounds[n] = t;
            j++;
        }

        // 第一份写进起点关键帧刚放下的那一段, 其余各份接在后面
        segs[^1] = segs[^1] with { Bpm = values[0] };
        for (int p = 1; p < n; p++) segs.Add(new TempoSegment(bounds[p], beatA + length * p / n, values[p]));
        Place(segs, bounds[n], endBeat, to.Bpm);
        return new TempoRamp(k, to, msA, beatA, bounds[n], endBeat, values, bounds);
    }

    private static void Validate(TempoKeyframe k)
    {
        if (k.Time.Ruler != RulerId.Beat && k.Time.Ruler != RulerId.Time)
            throw new ArgumentException("BPM 关键帧只能放在 B0 或 T0 上。", nameof(k));
        ValidateBpm(k.Bpm);
    }

    private static double ValidateBpm(double bpm)
    {
        if (!double.IsFinite(bpm) || bpm < 0)
            throw new ArgumentOutOfRangeException(nameof(bpm), bpm, "BPM 必须是非负有限数。");
        return bpm;
    }
}
