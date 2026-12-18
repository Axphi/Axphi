using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Axphi.Core.Timing;

/// <summary>
/// 拍号 p/q: 每小节 p 个 q 分音符。BPM 统一按四分音符算, 所以一小节 = p × 4/q 拍 (B0 的拍),
/// 一个"拍号拍" (分母音符, 拍线的间距) = 4/q 拍。
/// <para>q 只允许 1、2、4、8、16、32, 这样拍号点在最小单位 (1/32 拍) 的格点上时, 它后面的小节线和拍线也都在格点上。</para>
/// </summary>
public readonly record struct TimeSignature
{
    /// <summary>允许的分母。</summary>
    public static IReadOnlyList<int> Denominators { get; } = [1, 2, 4, 8, 16, 32];

    /// <summary>分子上限 (再大没有意义, 也防止误输入)。</summary>
    public const int MaxNumerator = 256;

    public static TimeSignature Common { get; } = new(4, 4);

    public TimeSignature(int numerator, int denominator)
    {
        if (!IsValid(numerator, denominator))
            throw new ArgumentException($"非法的拍号 {numerator}/{denominator}: 分子 1~{MaxNumerator}, 分母只能是 1、2、4、8、16、32。");
        Numerator = numerator;
        Denominator = denominator;
    }

    /// <summary>分子: 每小节几个分母音符。</summary>
    public int Numerator { get; }

    /// <summary>分母: 以几分音符为一拍。</summary>
    public int Denominator { get; }

    /// <summary>一个分母音符 (拍线间距) 有几拍 (四分音符)。</summary>
    public double PulseBeats => 4.0 / Denominator;

    /// <summary>一小节有几拍 (四分音符)。</summary>
    public double BarBeats => Numerator * 4.0 / Denominator;

    /// <summary>一小节有几个最小单位 (1/32 拍)。</summary>
    public int BarUnits => Numerator * MeterMap.UnitsPerBeat * 4 / Denominator;

    public static bool IsValid(int numerator, int denominator) =>
        numerator is >= 1 and <= MaxNumerator && Denominators.Contains(denominator);

    public override string ToString() => $"{Numerator}/{Denominator}";

    /// <summary>解析 "3/4"、"6／8"、"7 / 8" 这样的文本。</summary>
    public static bool TryParse([NotNullWhen(true)] string? text, out TimeSignature result)
    {
        result = default;
        if (text is null) return false;
        var parts = text.Replace('／', '/').Split('/', StringSplitOptions.TrimEntries);
        if (parts.Length != 2
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int p)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int q)
            || !IsValid(p, q))
            return false;
        result = new TimeSignature(p, q);
        return true;
    }
}

/// <summary>
/// 拍号点: 从时刻 <see cref="Time"/> 起使用 <see cref="Signature"/>, 直到下一个拍号点。
/// 同关键帧一样存成 <see cref="TimeRef"/>, 可以落在任何尺子的刻度上 (母尺的细分、连音尺) 或自由位置;
/// 不必在前一个拍号的小节线上 —— 落在小节中间时, 前一小节在这里被截短, 新的小节从这里开始。
/// </summary>
public sealed record MeterPoint(TimeRef Time, TimeSignature Signature)
{
    /// <summary>B0 第 <paramref name="beat"/> 拍处的拍号点。</summary>
    public MeterPoint(double beat, TimeSignature signature) : this(TimeRef.Beat(beat), signature) { }
}

/// <summary>
/// 一个小节: 第 <see cref="Index"/> 小节 (0 起, 第 0 拍处为第 0 小节) 从 <see cref="Start"/> 拍开始, 长 <see cref="Length"/> 拍。
/// 一般是一整小节 (<see cref="TimeSignature.BarBeats"/>); 下一个拍号点落在小节中间时, 这一小节到那里为止 (被截短, <see cref="IsTruncated"/>)。
/// </summary>
public readonly record struct MeterBar(long Index, double Start, TimeSignature Signature, double Length)
{
    /// <summary>完整的一小节。</summary>
    public MeterBar(long index, double start, TimeSignature signature) : this(index, start, signature, signature.BarBeats) { }

    public double End => Start + Length;

    /// <summary>被下一个拍号点截短了 (比一整小节短)。</summary>
    public bool IsTruncated => Length < Signature.BarBeats - MeterMap.Epsilon;

    /// <summary>这一小节有几个拍号拍 (分母音符), 被截短时可以是小数。</summary>
    public double Pulses => Length / Signature.PulseBeats;
}

/// <summary>
/// 拍号表 (挂在母尺 B0 上)。只决定小节怎么分组 (小节线、拍线、小节编号), 不影响任何毫秒时间 —— 时间只由 BPM 决定。
/// <list type="bullet">
/// <item>第一个拍号点总在第 0 拍 (B0:0, 默认 4/4); 第 0 拍之前沿用第一个拍号。</item>
/// <item>拍号点可以在任何时刻 (同关键帧): 从每个拍号点起是一个个完整的小节, 到下一个拍号点为止; 最后一小节不够长时被截短。</item>
/// <item>位置按 <see cref="ITimeResolver"/> 解析成 B0 的拍 (尺子、BPM 变了会重新解析); 解析到同一拍的拍号点只保留后面的。</item>
/// <item>拍号点的位置在音乐上是"第几小节开头往后几拍" (<see cref="PositionOf"/>): 改前面的拍号、添加 / 删除 / 移动前面的拍号点时,
/// 后面的拍号点保持小节号和小节内的位置, 跟着小节移动 (见 <see cref="Rearrange"/>)。</item>
/// </list>
/// </summary>
public sealed class MeterMap
{
    /// <summary>时间的最小单位: 每拍 32 份 (128 分音符; 4/4 拍一小节 128 份)。</summary>
    public const int UnitsPerBeat = 32;

    /// <summary>拍的比较容差: 相距不到它的拍号点算同一位置, 比一整小节短不到它的小节不算截短。</summary>
    public const double Epsilon = 1e-6;

    private static readonly MeterPoint Default = new(0, TimeSignature.Common);

    private readonly ITimeResolver? _resolver;

    /// <summary>设置的拍号点 (整理过)。</summary>
    private MeterPoint[] _stored = [Default];

    // 解析结果: 按拍排序的生效拍号点、它们所在的拍、开始的小节号
    private MeterPoint[] _points = [Default];
    private double[] _beats = [0];
    private long[] _startBars = [0];
    private long _resolvedVersion = long.MinValue;
    private bool _dirty;

    /// <param name="resolver">把拍号点的时刻解析成拍 (谱面的尺子图)。为 null 时拍号点只能放在 B0 上。</param>
    public MeterMap(ITimeResolver? resolver = null)
    {
        _resolver = resolver;
        _resolvedVersion = resolver?.Version ?? 0;
    }

    /// <summary>每次修改拍号点都会递增 (尺子、BPM 的变化不算, 虽然它们可能移动不在 B0 上的拍号点)。</summary>
    public long Version { get; private set; }

    /// <summary>生效的拍号点, 按拍排序; 第一个总在第 0 拍 (B0:0)。</summary>
    public IReadOnlyList<MeterPoint> Points
    {
        get { EnsureResolved(); return _points; }
    }

    /// <summary>生效的拍号点所在的拍 (与 <see cref="Points"/> 一一对应)。</summary>
    public IReadOnlyList<double> PointBeats
    {
        get { EnsureResolved(); return _beats; }
    }

    /// <summary>第 <paramref name="index"/> 个拍号点所在的拍。</summary>
    public double BeatOf(int index) => PointBeats[index];

    /// <summary>第 <paramref name="index"/> 个拍号点开始的小节号 (0 起)。</summary>
    public long StartBarOf(int index)
    {
        EnsureResolved();
        return _startBars[index];
    }

    /// <summary>除了第 0 拍的拍号以外还有没有别的拍号点。</summary>
    public bool HasChanges => Points.Count > 1;

    /// <summary>整理后替换全部拍号点。</summary>
    public void SetPoints(IEnumerable<MeterPoint> points)
    {
        var normalized = Normalize(points);
        if (normalized.SequenceEqual(_stored)) return;
        _stored = normalized.ToArray();
        _dirty = true;
        Version++;
    }

    /// <summary>
    /// 整理拍号点: 解析成拍; 解析不了 (尺子不存在、冻结在无限远处) 或在第 0 拍之前的丢掉; 解析到第 0 拍的改第 0 拍的拍号;
    /// 按拍排序, 同一拍 (相距不到 <see cref="Epsilon"/>) 保留后给的; 第 0 拍没有拍号点时补一个 4/4。
    /// 不吸到小节线 (落在小节中间时前一小节被截短)。与前一个拍号相同的点也保留 (它后面的小节从它重新数起)。
    /// </summary>
    public IReadOnlyList<MeterPoint> Normalize(IEnumerable<MeterPoint> points)
    {
        var resolved = new List<(MeterPoint Point, double Beat)>();
        foreach (var p in points)
        {
            double beat = TryResolve(p.Time);
            if (!double.IsFinite(beat) || beat < -Epsilon) continue;
            resolved.Add(beat <= Epsilon ? (p with { Time = TimeRef.Beat(0) }, 0) : (p, beat));
        }
        var sorted = Dedupe(resolved);
        if (sorted.Count == 0 || sorted[0].Beat > 0) sorted.Insert(0, (Default, 0));
        return sorted.Select(x => x.Point).ToList();
    }

    /// <summary>按拍稳定排序, 同一拍保留后面的。</summary>
    private static List<(MeterPoint Point, double Beat)> Dedupe(List<(MeterPoint Point, double Beat)> points)
    {
        var sorted = points.Select((x, i) => (x, i)).OrderBy(t => t.x.Beat).ThenBy(t => t.i).Select(t => t.x).ToList();
        var result = new List<(MeterPoint Point, double Beat)>(sorted.Count);
        foreach (var x in sorted)
        {
            if (result.Count > 0 && x.Beat - result[^1].Beat < Epsilon) result[^1] = x with { Beat = result[^1].Beat };
            else result.Add(x);
        }
        return result;
    }

    /// <summary>拍号点的时刻解析成拍; 解析不了返回 NaN。</summary>
    private double TryResolve(TimeRef time)
    {
        if (time.Ruler == RulerId.Beat) return time.Local;
        if (_resolver is null) throw new InvalidOperationException("这张拍号表没有挂在尺子上, 拍号点只能放在 B0 上。");
        try
        {
            return _resolver.ToBeat(time);
        }
        catch (KeyNotFoundException)
        {
            return double.NaN;
        }
    }

    /// <summary>设置的拍号点变了, 或尺子 / BPM 变了 (可能移动不在 B0 上的拍号点) 时重新解析。</summary>
    private void EnsureResolved()
    {
        long v = _resolver?.Version ?? 0;
        if (!_dirty && v == _resolvedVersion) return;
        _dirty = false;
        _resolvedVersion = v;

        var resolved = new List<(MeterPoint Point, double Beat)>(_stored.Length) { (_stored[0], 0) };
        for (int i = 1; i < _stored.Length; i++)
        {
            double beat = TryResolve(_stored[i].Time);
            if (double.IsFinite(beat) && beat > Epsilon) resolved.Add((_stored[i], beat));
        }
        var sorted = Dedupe(resolved);
        _points = sorted.Select(x => x.Point).ToArray();
        _beats = sorted.Select(x => x.Beat).ToArray();
        _startBars = new long[_points.Length];
        for (int i = 1; i < _points.Length; i++)
            _startBars[i] = _startBars[i - 1] + BarsBetween(i - 1);
    }

    /// <summary>第 <paramref name="i"/> 个拍号点到下一个之间有几个小节 (最后一个不够长时被截短, 也算一个)。</summary>
    private long BarsBetween(int i)
    {
        double gap = _beats[i + 1] - _beats[i];
        return Math.Max(1, (long)Math.Ceiling((gap - Epsilon) / _points[i].Signature.BarBeats));
    }

    /// <summary>取到最近的最小单位 (1/32 拍)。</summary>
    public static double RoundToUnit(double beat) => Math.Round(beat * UnitsPerBeat) / UnitsPerBeat;

    /// <summary>第 <paramref name="beat"/> 拍处生效的拍号点下标。</summary>
    public int IndexAt(double beat)
    {
        EnsureResolved();
        int lo = 1, hi = _beats.Length - 1, found = 0;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            if (_beats[mid] <= beat + 1e-9) { found = mid; lo = mid + 1; }
            else hi = mid - 1;
        }
        return found;
    }

    public TimeSignature SignatureAt(double beat) => Points[IndexAt(beat)].Signature;

    /// <summary>恰好在第 <paramref name="beat"/> 拍 (容差 <see cref="Epsilon"/>) 的拍号点下标, 没有返回 -1。</summary>
    public int IndexOfPointAt(double beat)
    {
        int i = IndexAt(beat + Epsilon / 2);
        return Math.Abs(_beats[i] - beat) < Epsilon ? i : -1;
    }

    /// <summary>时刻为 <paramref name="time"/> 的拍号点下标, 没有返回 -1。</summary>
    public int IndexOf(TimeRef time)
    {
        var points = Points;
        for (int i = 0; i < points.Count; i++)
            if (points[i].Time == time) return i;
        return -1;
    }

    /// <summary>第 <paramref name="beat"/> 拍所在的小节。</summary>
    public MeterBar BarAt(double beat)
    {
        int i = IndexAt(beat);
        double len = _points[i].Signature.BarBeats;
        long k = (long)Math.Floor((beat - _beats[i]) / len + 1e-9);
        if (i + 1 < _points.Length) k = Math.Min(k, _startBars[i + 1] - _startBars[i] - 1);
        return MakeBar(i, k);
    }

    /// <summary>第 <paramref name="index"/> 小节。</summary>
    public MeterBar Bar(long index)
    {
        EnsureResolved();
        int lo = 1, hi = _points.Length - 1, i = 0;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            if (_startBars[mid] <= index) { i = mid; lo = mid + 1; }
            else hi = mid - 1;
        }
        return MakeBar(i, index - _startBars[i]);
    }

    /// <summary>第 <paramref name="i"/> 个拍号点起的第 <paramref name="k"/> 小节; 下一个拍号点前的最后一小节到它为止。</summary>
    private MeterBar MakeBar(int i, long k)
    {
        var sig = _points[i].Signature;
        double start = _beats[i] + k * sig.BarBeats;
        double length = sig.BarBeats;
        if (i + 1 < _points.Length && k == _startBars[i + 1] - _startBars[i] - 1) length = _beats[i + 1] - start;
        return new MeterBar(_startBars[i] + k, start, sig, length);
    }

    /// <summary>与 [<paramref name="fromBeat"/>, <paramref name="toBeat"/>] 相交的小节, 按顺序。</summary>
    public IEnumerable<MeterBar> Bars(double fromBeat, double toBeat)
    {
        if (!(toBeat >= fromBeat) || !double.IsFinite(fromBeat) || !double.IsFinite(toBeat)) yield break;
        var bar = BarAt(fromBeat);
        while (bar.Start <= toBeat)
        {
            yield return bar;
            bar = Bar(bar.Index + 1);
        }
    }

    /// <summary>离 <paramref name="beat"/> 最近的小节线 (拍)。</summary>
    public double NearestBarLine(double beat)
    {
        var bar = BarAt(beat);
        return beat - bar.Start <= bar.End - beat ? bar.Start : bar.End;
    }

    /// <summary>在第 <paramref name="beat"/> 拍 (B0) 设置拍号, 见按时刻设置的重载。</summary>
    public IReadOnlyList<MeterPoint> With(double beat, TimeSignature signature, IDictionary<MeterPoint, MeterPoint>? moved = null) =>
        With(TimeRef.Beat(beat), signature, moved);

    /// <summary>
    /// 在时刻 <paramref name="time"/> 设置拍号 (那一拍已有拍号点就换掉它) 后的拍号点;
    /// 后面的拍号点保持小节号和小节内的位置 (见 <see cref="Rearrange"/>)。
    /// </summary>
    public IReadOnlyList<MeterPoint> With(TimeRef time, TimeSignature signature, IDictionary<MeterPoint, MeterPoint>? moved = null)
    {
        double beat = TryResolve(time);
        var points = Points;
        var replaced = points.Where((_, i) => Math.Abs(_beats[i] - beat) < Epsilon).ToList();
        return Rearrange(replaced, [new MeterPoint(time, signature)], moved: moved);
    }

    /// <summary>删掉第 <paramref name="index"/> 个拍号点 (第 0 拍的那个恢复成 4/4) 后的拍号点; 后面的拍号点保持小节号和小节内的位置。</summary>
    public IReadOnlyList<MeterPoint> Without(int index, IDictionary<MeterPoint, MeterPoint>? moved = null) => Without([index], moved);

    /// <summary>删掉这些下标的拍号点 (第 0 拍的那个恢复成 4/4) 后的拍号点; 后面的拍号点保持小节号和小节内的位置。</summary>
    public IReadOnlyList<MeterPoint> Without(IEnumerable<int> indices, IDictionary<MeterPoint, MeterPoint>? moved = null)
    {
        var points = Points;
        var removed = indices.Distinct().Where(i => i >= 0 && i < points.Count).Select(i => points[i]).ToList();
        return Rearrange(removed, removed.Contains(points[0]) ? [Default] : [], moved: moved);
    }

    /// <summary>
    /// 第 <paramref name="index"/> 个拍号点的音乐位置: 第几小节 (0 起) 开头往后几拍。
    /// 拍号点在小节线上时是它开始的那一小节、偏移 0; 在小节中间时是被它截短的那一小节和它在其中的位置。
    /// </summary>
    public (long Bar, double Offset) PositionOf(int index)
    {
        EnsureResolved();
        if (index <= 0) return (0, 0);
        var prev = MakeBar(index - 1, _startBars[index] - _startBars[index - 1] - 1);
        return prev.IsTruncated ? (prev.Index, _beats[index] - prev.Start) : (_startBars[index], 0);
    }

    /// <summary>
    /// 修改拍号表: 去掉 <paramref name="removed"/>, 把 <paramref name="placed"/> 放在它们自己的时刻 (改拍号、添加、拖动的拍号点);
    /// 其余拍号点保持修改前的音乐位置 (小节号 + 小节内的位置, 见 <see cref="PositionOf"/>), 所以改动处后面的拍号点跟着小节移动,
    /// 改动处前面的不动。只动拍号点, 别的东西 (note、关键帧、尺子) 的时刻不变。
    /// <para><paramref name="before"/>: 修改前的拍号点 (默认现在的; 拖动时是拖动开始时的)。
    /// <paramref name="moved"/>: 收集跟着移动了的拍号点 (旧 → 新)。返回的拍号点已排好序。</para>
    /// 按修改前的顺序逐个放:
    /// <list type="bullet">
    /// <item>原来在派生尺子 (连音尺) 的刻度上、新位置恰好也是这把尺子的刻度时仍放在刻度上, 否则存成 B0 上的拍; 位置没变的原样保留。</item>
    /// <item>它所在的小节变短了 (前面的拍号改短了), 小节内的位置放不下: 退到这一小节的末尾 (下一小节的开头)。</item>
    /// <item>它所在的小节被前面新放的拍号点截短了: 保持离小节开头的距离 (一般就是原地不动)。</item>
    /// <item>新位置落在前一个拍号点上或之前: 回到原来的拍; 还是不行时, 前一个也是跟着移动的点就保持和它原来的间距,
    /// 前一个是新放的点 (恰好放在它上面) 就被新放的点代替 (同拖到别的拍号点上)。</item>
    /// </list>
    /// </summary>
    public IReadOnlyList<MeterPoint> Rearrange(IEnumerable<MeterPoint> removed, IEnumerable<MeterPoint> placed,
        IReadOnlyList<MeterPoint>? before = null, IDictionary<MeterPoint, MeterPoint>? moved = null)
    {
        var old = this;
        if (before is not null)
        {
            old = new MeterMap(_resolver);
            old.SetPoints(before);
        }
        var oldPoints = old.Points;
        var removedSet = removed.ToHashSet();

        // 放在自己时刻的拍号点, 按拍排序 (同一拍保留后给的); 第 0 拍的改基础拍号, 之前的丢掉
        var fixedPoints = new List<(MeterPoint Point, double Beat)>();
        MeterPoint? first = null;
        foreach (var p in placed)
        {
            double beat = TryResolve(p.Time);
            if (!double.IsFinite(beat) || beat < -Epsilon) continue;
            if (beat <= Epsilon) first = p with { Time = TimeRef.Beat(0) };
            else fixedPoints.Add((p, beat));
        }
        fixedPoints = Dedupe(fixedPoints);
        first ??= removedSet.Contains(oldPoints[0]) ? Default : oldPoints[0];

        // 跟着移动的拍号点 (修改前的顺序)、原来的拍和音乐位置
        var followers = new List<(MeterPoint Point, double OldBeat, long Bar, double Offset)>();
        for (int i = 1; i < oldPoints.Count; i++)
        {
            if (removedSet.Contains(oldPoints[i])) continue;
            var (bar, offset) = old.PositionOf(i);
            followers.Add((oldPoints[i], old.BeatOf(i), bar, offset));
        }

        // 新的拍号表: 点、拍、开始的小节号、原来的拍 (新放的为 NaN)
        var points = new List<MeterPoint> { first };
        var beats = new List<double> { 0 };
        var startBars = new List<long> { 0 };
        var oldBeats = new List<double> { 0 };

        void Add(MeterPoint p, double beat, double oldBeat)
        {
            int last = points.Count - 1;
            long bars = Math.Max(1, (long)Math.Ceiling((beat - beats[last] - Epsilon) / points[last].Signature.BarBeats));
            points.Add(p);
            beats.Add(beat);
            startBars.Add(startBars[last] + bars);
            oldBeats.Add(oldBeat);
        }

        // 跟着移动的拍号点在已放好的拍号点之后的拍; 被新放的拍号点代替时为 NaN
        double Place((MeterPoint Point, double OldBeat, long Bar, double Offset) f)
        {
            int last = points.Count - 1, j = last;
            while (j > 0 && startBars[j] > f.Bar) j--;
            double len = points[j].Signature.BarBeats;
            double start = beats[j] + (f.Bar - startBars[j]) * len;
            // 最后一段 (后面还没有拍号点) 的小节变短了, 放不下: 退到小节末尾; 被后面的拍号点截短的小节: 保持离小节开头的距离
            double beat = j == last && f.Offset > len - Epsilon ? start + len : start + f.Offset;
            if (beat > beats[last] + Epsilon) return beat;
            if (f.OldBeat > beats[last] + Epsilon) return f.OldBeat;
            return double.IsNaN(oldBeats[last]) ? double.NaN : beats[last] + (f.OldBeat - oldBeats[last]);
        }

        int fi = 0, qi = 0;
        while (fi < fixedPoints.Count || qi < followers.Count)
        {
            double q = double.NaN;
            if (qi < followers.Count)
            {
                q = Place(followers[qi]);
                if (double.IsNaN(q))
                {
                    qi++;
                    continue;
                }
            }
            if (fi < fixedPoints.Count && (qi >= followers.Count || fixedPoints[fi].Beat <= q + Epsilon))
            {
                Add(fixedPoints[fi].Point, fixedPoints[fi].Beat, double.NaN);
                fi++;
                continue;
            }
            var f = followers[qi++];
            var to = Math.Abs(q - f.OldBeat) < 1e-9 ? f.Point : f.Point with { Time = Reanchor(f.Point.Time, q) };
            if (moved is not null && to != f.Point) moved[f.Point] = to;
            Add(to, q, f.OldBeat);
        }
        return points;
    }

    /// <summary>
    /// 跟着移动的拍号点的新时刻 (第 <paramref name="beat"/> 拍): 原来在派生尺子的刻度上、新位置恰好也是这把尺子的刻度时仍放在刻度上;
    /// 否则存成 B0 上的拍 (离最小单位不到 1e-9 拍时取到最小单位上, 免得误差累积)。
    /// </summary>
    private TimeRef Reanchor(TimeRef old, double beat)
    {
        if (!old.Ruler.IsRoot && _resolver is RulerGraph graph && graph.Find(old.Ruler) is { } ruler)
        {
            double local = graph.ToLocal(ruler.Id, graph.ToMs(TimeRef.Beat(beat)));
            double k = Math.Round(local);
            if (double.IsFinite(local) && k >= 0 && k <= graph.MaxLocal(ruler.Id) && Math.Abs(graph.ToBeat(new TimeRef(ruler.Id, k)) - beat) < 1e-9)
                return new TimeRef(ruler.Id, k);
        }
        double units = beat * UnitsPerBeat;
        return TimeRef.Beat(Math.Abs(units - Math.Round(units)) < 1e-9 * UnitsPerBeat ? Math.Round(units) / UnitsPerBeat : beat);
    }
}
