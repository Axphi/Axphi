using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Axphi.Core.Timing;

/// <summary>
/// 时间引用: "某把尺子的第几个刻度"。工程里所有时间都这样存, 毫秒只是解析结果。
/// <para><see cref="Local"/> 为整数时表示落在刻度上; 为小数时表示以该尺子为坐标的自由放置。</para>
/// 文本形式: <c>R3:5</c>, <c>B0:12.5</c>, <c>T0:1500</c>。
/// </summary>
public readonly record struct TimeRef(RulerId Ruler, double Local)
{
    public static TimeRef Ms(double ms) => new(RulerId.Time, ms);
    public static TimeRef Beat(double beat) => new(RulerId.Beat, beat);

    public bool IsOnTick => Local == Math.Floor(Local);

    public override string ToString() =>
        $"{Ruler.Value}:{Local.ToString("R", CultureInfo.InvariantCulture)}";

    public static TimeRef Parse(string text) =>
        TryParse(text, out var result) ? result : throw new FormatException($"无法解析时间引用 '{text}'。");

    public static bool TryParse([NotNullWhen(true)] string? text, out TimeRef result)
    {
        result = default;
        if (text is null) return false;
        int colon = text.IndexOf(':');
        if (colon <= 0) return false;
        string id = text[..colon];
        if (!RulerId.IsValid(id)) return false;
        if (!double.TryParse(text.AsSpan(colon + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out double local)
            || !double.IsFinite(local))
            return false;
        result = new TimeRef(new RulerId(id), local);
        return true;
    }
}
