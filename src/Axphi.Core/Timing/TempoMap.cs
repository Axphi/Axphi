using Axphi.Core.Animation;

namespace Axphi.Core.Timing;

/// <summary>
/// BPM 关键帧。插值固定为常值 (constant)。位置只能在 B0 或 T0 上, 否则会循环依赖。
/// 与其他关键帧一样按引用区分 (时间线的选择、拖动、撤销都靠引用)。
/// </summary>
public sealed record TempoKeyframe(TimeRef Time, double Bpm) : IKeyframe
{
    public Easing Easing => Easing.Hold;
    public object BoxedValue => Bpm;
    public IKeyframe WithTime(TimeRef time) => this with { Time = time };
    public IKeyframe WithEasing(Easing easing) => new TempoKeyframe(Time, Bpm);
    public IKeyframe WithValue(object value) => new TempoKeyframe(Time, (double)value);

    public bool Equals(TempoKeyframe? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
}

/// <summary>一段恒定 BPM 的区间, 从 (<see cref="Ms"/>, <see cref="Beat"/>) 开始, 到下一段开始为止。</summary>
public readonly record struct TempoSegment(double Ms, double Beat, double Bpm);

/// <summary>
/// 节拍 ↔ 毫秒映射。BPM 允许为 0 (时间冻结), 不允许为负。
/// <para>冻结期间拍子不前进, 因此"拍 → 毫秒"是一对多的: 约定取冻结的起点。</para>
/// <para>时间零点为拍 0 = 0 毫秒 (音频偏移在播放层处理, 不在这里)。</para>
/// </summary>
public sealed class TempoMap
{
    private readonly List<TempoKeyframe> _keyframes = [];
    private TempoSegment[] _segments = [];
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
    /// 暂时拿掉一些关键帧 (Dispose 时原样放回, 不记撤销)。拖动 BPM 关键帧时用:
    /// 目标位置要按"没有它们"的节拍换算, 否则被拖的关键帧会影响自己的落点。
    /// </summary>
    public IDisposable Suspend(IReadOnlyCollection<TempoKeyframe> keyframes)
    {
        var removed = new List<(int Index, TempoKeyframe Keyframe)>();
        for (int i = 0; i < _keyframes.Count; i++)
            if (keyframes.Any(k => ReferenceEquals(k, _keyframes[i]))) removed.Add((i, _keyframes[i]));
        if (removed.Count == 0) return new Restore(null);
        for (int i = removed.Count - 1; i >= 0; i--) _keyframes.RemoveAt(removed[i].Index);
        Invalidate();
        return new Restore(() =>
        {
            foreach (var (index, k) in removed) _keyframes.Insert(index, k);
            Invalidate();
        });
    }

    private sealed class Restore(Action? action) : IDisposable
    {
        private Action? _action = action;
        public void Dispose()
        {
            _action?.Invoke();
            _action = null;
        }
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
        _segments = Build();
        _dirty = false;
    }

    /// <summary>
    /// 把 B0 上的关键帧和 T0 上的关键帧各自排序后归并: 每次取"在当前速度下最早到达"的那个。
    /// 负位置视为 0。
    /// </summary>
    private TempoSegment[] Build()
    {
        var beatKfs = _keyframes.Where(k => k.Time.Ruler == RulerId.Beat)
            .OrderBy(k => k.Time.Local).ToArray();
        var timeKfs = _keyframes.Where(k => k.Time.Ruler == RulerId.Time)
            .OrderBy(k => k.Time.Local).ToArray();

        var segs = new List<TempoSegment> { new(0, 0, _initialBpm) };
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
            double bpm;
            if (beatCandidate <= timeCandidate) { ms = beatCandidate; bpm = beatKfs[i++].Bpm; }
            else { ms = timeCandidate; bpm = timeKfs[j++].Bpm; }

            double beat = cur.Beat + (ms - cur.Ms) * cur.Bpm / 60000.0;
            var seg = new TempoSegment(ms, beat, bpm);
            if (ms == cur.Ms) segs[^1] = seg with { Beat = cur.Beat };
            else segs.Add(seg);
        }
        return segs.ToArray();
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
