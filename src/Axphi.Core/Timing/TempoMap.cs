using Axphi.Core.Animation;

namespace Axphi.Core.Timing;

/// <summary>
/// BPM 关键帧。位置只能在 B0 或 T0 上, 否则会循环依赖。与其他关键帧一样按引用区分 (时间线的选择、拖动、撤销都靠引用)。
/// <para>缓动 (<see cref="Easing"/>) 作用于到下一个 BPM 关键帧的这一段, 默认定格 (常值, 到下一个关键帧时跳变)。
/// 不是定格时这一段是一条 BPM 曲线, 实际生效的是按选定的横轴等分成 <see cref="Steps"/> 份的阶梯, 每份的值按 <see cref="Blend"/> 采样
/// (null = 积分相等, 否则下和 → 上和之间的比例), 见 <see cref="TempoCurve"/>。</para>
/// </summary>
public sealed record TempoKeyframe(TimeRef Time, double Bpm) : IKeyframe
{
    public TempoBasis Basis { get; init; }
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
    public bool SameCurve(TempoKeyframe other) => Basis == other.Basis && Easing.Equals(other.Easing) && Steps == other.Steps && Blend == other.Blend;

    public bool Equals(TempoKeyframe? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
}

public sealed record TempoIssue(TempoKeyframe Key, double Ms, string Message, bool IsError);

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
    private readonly List<TempoIssue> _issues = [];
    public IReadOnlyList<TempoIssue> Issues { get { EnsureBuilt(); return _issues; } }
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

    /// <summary>新工程保存横幅的先后顺序。旧文件与外部输入按落点建立初始顺序。</summary>
    public void SetKeyframes(IEnumerable<TempoKeyframe> keyframes, bool preserveOrder = false)
    {
        var list = keyframes.ToList();
        foreach (var k in list) Validate(k);
        _keyframes.Clear();
        Invalidate();
        if (preserveOrder) _keyframes.AddRange(list);
        else
        {
            _keyframes.AddRange(list.Where(k => k.Time.Ruler == RulerId.Beat).OrderBy(k => k.Time.Local));
            var timed = list.Where(k => k.Time.Ruler == RulerId.Time).OrderBy(k => k.Time.Local);
            if (_keyframes.Count == 0) _keyframes.AddRange(timed);
            else foreach (var k in timed) AddKeyframe(k);
        }
    }

    public void AddKeyframe(TempoKeyframe keyframe)
    {
        Validate(keyframe);
        // 只有主动移动或插入点时才决定它属于哪一段，改值和缓动不能交换邻点。
        var at = keyframe.Time;
        double Ms(TimeRef t) => t.Ruler == RulerId.Beat ? BeatToMs(t.Local) : t.Local;
        int i = _keyframes.FindIndex(k => k.Time.Ruler == at.Ruler ? k.Time.Local > at.Local : Ms(k.Time) > Ms(at));
        _keyframes.Insert(i < 0 ? _keyframes.Count : i, keyframe);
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
        if (_keyframes[index].Time != keyframe.Time)
        {
            _keyframes.RemoveAt(index);
            Invalidate();
            AddKeyframe(keyframe);
            return;
        }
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
        return s.Bpm == 0 ? s.Beat : s.Beat + (ms - s.Ms) * s.Bpm / 60000.0;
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

        if (found + 1 < _segments.Length && _segments[found + 1].Beat == beat) return _segments[found + 1].Ms;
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

    /// <summary>作者编辑的数值。阶梯只负责换算时间和播放，不能写回关键帧。</summary>
    public double CurveAtMs(double ms)
    {
        EnsureBuilt();
        foreach (var r in _ramps)
        {
            if (ms < r.StartMs) break;
            if (ms > r.EndMs) continue;
            if (ms == r.StartMs) return r.From.Bpm;
            if (ms == r.EndMs) return r.To.Bpm;
            double u = r.Basis == TempoBasis.Seconds ? (ms - r.StartMs) / (r.EndMs - r.StartMs)
                : (MsToBeat(ms) - r.StartBeat) / (r.EndBeat - r.StartBeat);
            return r.CurveBpm(u);
        }
        return BpmAtMs(ms);
    }

    private (TempoSegment[], TempoRamp[]) Build()
    {
        _issues.Clear();
        var segs = new List<TempoSegment> { new(0, 0, _initialBpm) };
        var ramps = new List<TempoRamp>();
        TempoKeyframe? from = null;
        foreach (var to in _keyframes)
        {
            var cur = segs[^1];
            bool byBeat = to.Time.Ruler == RulerId.Beat;
            double target = Math.Max(0, to.Time.Local);
            double span = target - (byBeat ? cur.Beat : cur.Ms);
            if (span < 0 || (span == 0 && from != null && from.Time.Ruler != to.Time.Ruler))
            {
                _issues.Add(new(to, byBeat ? cur.Ms : target, "BPM 关键帧的拍与毫秒顺序冲突，请调整落点。该点暂不生效", true));
                continue;
            }

            TempoBake? bake = null;
            if (span > 0 && from != null && from.Easing is not HoldEasing)
            {
                bake = TempoCurve.Bake(from, to);
                if (bake.Values.All(v => v == 0) && from.Bpm == 0 && to.Bpm == 0) bake = null;
            }
            double msPerBeat = bake?.MsPerBeat ?? 60000 / cur.Bpm;
            double duration = byBeat ? (span == 0 ? 0 : span * msPerBeat) : span;
            double beats = byBeat ? span : span / msPerBeat;
            if (!double.IsFinite(duration) || !double.IsFinite(beats))
            {
                _issues.Add(new(to, cur.Ms, "BPM 为 0，无法到达后续拍。请在毫秒尺上设置恢复点", true));
                continue;
            }

            double endMs = byBeat ? cur.Ms + duration : target;
            double endBeat = byBeat ? target : cur.Beat + beats;
            if (bake != null)
            {
                var ramp = AddRamp(segs, from!, to, endMs, endBeat, bake);
                ramps.Add(ramp);
                if (ramp.Warning != null) _issues.Add(new(from!, cur.Ms, ramp.Warning, false));
            }
            Place(segs, endMs, endBeat, to.Bpm);
            from = to;
        }
        return (segs.ToArray(), ramps.ToArray());
    }

    private static TempoRamp AddRamp(List<TempoSegment> segs, TempoKeyframe from, TempoKeyframe to,
        double endMs, double endBeat, TempoBake bake)
    {
        int n = bake.Values.Length;
        var start = segs[^1];
        double dt = (endMs - start.Ms) / n, db = (endBeat - start.Beat) / n;
        var ms = new double[n + 1];
        var beat = new double[n + 1];
        ms[0] = start.Ms;
        beat[0] = start.Beat;
        for (int i = 0; i < n; i++)
        {
            double v = bake.Values[i];
            Place(segs, ms[i], beat[i], v);
            if (bake.Basis == TempoBasis.Beat)
            {
                ms[i + 1] = ms[i] + db * 60000 / v;
                beat[i + 1] = start.Beat + db * (i + 1);
            }
            else
            {
                ms[i + 1] = start.Ms + dt * (i + 1);
                beat[i + 1] = beat[i] + dt * v / 60000;
            }
        }
        ms[n] = endMs;
        beat[n] = endBeat;
        return new(from, to, start.Ms, start.Beat, endMs, endBeat, bake.Values, ms, beat, bake.Basis, bake.Warning);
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
