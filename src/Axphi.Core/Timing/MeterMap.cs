using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Axphi.Core.Timing;

/// <summary>
/// 拍号 p/q: 每小节 p 个 q 分音符。BPM 统一按四分音符算, 所以一小节 = p × 4/q 拍 (B0 的拍),
/// 一个"拍号拍" (分母音符, 拍线的间距) = 4/q 拍。
/// <para>q 只允许 1、2、4、8、16、32, 这样小节线和拍线永远落在最小单位 (1/32 拍) 的格点上。</para>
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

/// <summary>拍号点: 从 B0 的第 <see cref="Beat"/> 拍起使用 <see cref="Signature"/>, 直到下一个拍号点。</summary>
public sealed record MeterPoint(double Beat, TimeSignature Signature);

/// <summary>一个小节: 第 <see cref="Index"/> 小节 (0 起, 第 0 拍处为第 0 小节) 从 <see cref="Start"/> 拍开始。</summary>
public readonly record struct MeterBar(long Index, double Start, TimeSignature Signature)
{
    public double End => Start + Signature.BarBeats;
}

/// <summary>
/// 拍号表 (挂在母尺 B0 上)。只决定小节怎么分组 (小节线、拍线、小节编号), 不影响任何毫秒时间 —— 时间只由 BPM 决定。
/// <list type="bullet">
/// <item>第一个拍号点总在第 0 拍 (默认 4/4); 第 0 拍之前沿用第一个拍号。</item>
/// <item>每个拍号点都落在前一个拍号的小节线上, 所以小节线永远落在 1/32 拍的格点上。</item>
/// <item>设置时自动整理 (见 <see cref="Normalize"/>): 不在小节线上的点就近吸到前一个拍号的小节线。</item>
/// </list>
/// </summary>
public sealed class MeterMap
{
    /// <summary>时间的最小单位: 每拍 32 份 (128 分音符; 4/4 拍一小节 128 份)。</summary>
    public const int UnitsPerBeat = 32;

    private MeterPoint[] _points = [new(0, TimeSignature.Common)];

    /// <summary>拍号点开始的小节号 (与 <see cref="_points"/> 一一对应)。</summary>
    private long[] _startBars = [0];

    /// <summary>每次修改都会递增。</summary>
    public long Version { get; private set; }

    /// <summary>拍号点, 按拍排序; 第一个总在第 0 拍。</summary>
    public IReadOnlyList<MeterPoint> Points => _points;

    /// <summary>除了第 0 拍的拍号以外还有没有别的拍号点。</summary>
    public bool HasChanges => _points.Length > 1;

    /// <summary>整理后替换全部拍号点。</summary>
    public void SetPoints(IEnumerable<MeterPoint> points)
    {
        var normalized = Normalize(points);
        if (normalized.SequenceEqual(_points)) return;
        _points = normalized.ToArray();
        _startBars = new long[_points.Length];
        for (int i = 1; i < _points.Length; i++)
        {
            var prev = _points[i - 1];
            _startBars[i] = _startBars[i - 1] + (long)Math.Round((_points[i].Beat - prev.Beat) / prev.Signature.BarBeats);
        }
        Version++;
    }

    /// <summary>
    /// 整理拍号点: 位置取到最小单位; 按拍排序 (同一位置保留后给的); 负位置的丢掉; 第 0 拍没有拍号点时补一个 4/4;
    /// 不在前一个拍号小节线上的点就近吸到小节线 —— 吸到前一个点本身上时代替它。
    /// 与前一个拍号相同的点不去掉 (不影响分组, 同 BPM 关键帧可以重复; 改前面的拍号时它后面的小节从它重新数起)。
    /// </summary>
    public static IReadOnlyList<MeterPoint> Normalize(IEnumerable<MeterPoint> points)
    {
        var sorted = points
            .Select(p => p with { Beat = RoundToUnit(p.Beat) })
            .Where(p => p.Beat >= 0)
            .Select((p, i) => (Point: p, Order: i))
            .OrderBy(x => x.Point.Beat).ThenBy(x => x.Order)
            .Select(x => x.Point)
            .ToList();

        var result = new List<MeterPoint>();
        foreach (var p in sorted)
        {
            if (result.Count == 0)
            {
                result.Add(p.Beat == 0 ? p : new MeterPoint(0, TimeSignature.Common));
                if (p.Beat == 0) continue;
            }
            var prev = result[^1];
            double bars = Math.Round((p.Beat - prev.Beat) / prev.Signature.BarBeats);
            if (bars <= 0)
            {
                result[^1] = prev with { Signature = p.Signature };
                continue;
            }
            result.Add(new MeterPoint(prev.Beat + bars * prev.Signature.BarBeats, p.Signature));
        }
        if (result.Count == 0) result.Add(new MeterPoint(0, TimeSignature.Common));
        return result;
    }

    /// <summary>取到最近的最小单位 (1/32 拍)。</summary>
    public static double RoundToUnit(double beat) => Math.Round(beat * UnitsPerBeat) / UnitsPerBeat;

    /// <summary>第 <paramref name="beat"/> 拍处生效的拍号点下标。</summary>
    public int IndexAt(double beat)
    {
        int lo = 1, hi = _points.Length - 1, found = 0;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            if (_points[mid].Beat <= beat + 1e-9) { found = mid; lo = mid + 1; }
            else hi = mid - 1;
        }
        return found;
    }

    public TimeSignature SignatureAt(double beat) => _points[IndexAt(beat)].Signature;

    /// <summary>恰好在第 <paramref name="beat"/> 拍 (容差 1e-6 拍) 的拍号点下标, 没有返回 -1。</summary>
    public int IndexOfPointAt(double beat)
    {
        int i = IndexAt(beat);
        return Math.Abs(_points[i].Beat - beat) < 1e-6 ? i : -1;
    }

    /// <summary>第 <paramref name="beat"/> 拍所在的小节。</summary>
    public MeterBar BarAt(double beat)
    {
        int i = IndexAt(beat);
        var p = _points[i];
        double len = p.Signature.BarBeats;
        long k = (long)Math.Floor((beat - p.Beat) / len + 1e-9);
        if (i + 1 < _points.Length) k = Math.Min(k, _startBars[i + 1] - _startBars[i] - 1);
        return new MeterBar(_startBars[i] + k, p.Beat + k * len, p.Signature);
    }

    /// <summary>第 <paramref name="index"/> 小节。</summary>
    public MeterBar Bar(long index)
    {
        int lo = 1, hi = _points.Length - 1, i = 0;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            if (_startBars[mid] <= index) { i = mid; lo = mid + 1; }
            else hi = mid - 1;
        }
        var p = _points[i];
        return new MeterBar(index, p.Beat + (index - _startBars[i]) * p.Signature.BarBeats, p.Signature);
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

    /// <summary>在小节线上的第 <paramref name="beat"/> 拍设置拍号 (已有拍号点就改它) 后的拍号点 (尚未整理)。</summary>
    public IReadOnlyList<MeterPoint> With(double beat, TimeSignature signature)
    {
        beat = RoundToUnit(beat);
        var list = _points.Where(p => Math.Abs(p.Beat - beat) >= 1e-6).ToList();
        list.Add(new MeterPoint(beat, signature));
        return list;
    }

    /// <summary>删掉第 <paramref name="index"/> 个拍号点 (第 0 拍的那个恢复成 4/4) 后的拍号点。</summary>
    public IReadOnlyList<MeterPoint> Without(int index)
    {
        var list = _points.ToList();
        if (index == 0) list[0] = new MeterPoint(0, TimeSignature.Common);
        else list.RemoveAt(index);
        return list;
    }
}
