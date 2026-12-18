using System.Globalization;

namespace Axphi.Core.Timing;

/// <summary>
/// 尺子的各种说法 (界面上的名字、悬停提示、新尺子的名称): 范围 ("第 41–44 小节")、等分方式 ("三连音 (每拍 3 等分)")、
/// 小节范围、连音名。范围和等分方式按拍号算 (<see cref="MeterMap"/>), 尺子端点按 <see cref="RulerGraph"/> 换算。
/// </summary>
public static class RulerNames
{
    /// <summary>尺子的名字; 没有名字时是它的标识。</summary>
    public static string Display(Ruler r) => string.IsNullOrEmpty(r.Name) ? r.Id.Value : r.Name;

    /// <summary>自由尺在尺子道里、创建时把手上写的字。</summary>
    public const string FreeLabel = "自由";

    /// <summary>尺子道里尺子左边写的字: 等分数 (一共几格); 自由尺是 "自由"。</summary>
    public static string Label(Ruler r) => r.IsFree ? FreeLabel : r.Segments.ToString(CultureInfo.InvariantCulture);

    /// <summary>第 [<paramref name="first"/>, <paramref name="end"/>) 小节 (0 起): "第 5 小节"、"第 5–8 小节"。</summary>
    public static string BarRange(long first, long end) =>
        end - first <= 1 ? $"第 {first + 1} 小节" : $"第 {first + 1}–{end} 小节";

    /// <summary>"变成 N 连音" 的名字: "三连音 (每拍 3 等分)"、"每小节 4 等分"。</summary>
    public static string Tuplet(TupletMode mode, int n) => mode == TupletMode.PerBar
        ? $"每小节 {n} 等分"
        : n switch { 3 => "三连音", 5 => "五连音", 6 => "六连音", 7 => "七连音", _ => $"{n} 连音" } + $" (每拍 {n} 等分)";

    /// <summary>尺子的描述, 例如 "第 41–44 小节, 三连音 (每拍 3 等分), 共 48 格"。</summary>
    public static string Describe(RulerGraph rulers, MeterMap meters, Ruler r) => r.IsFree
        ? $"{Range(rulers, meters, r)}, {Division(rulers, meters, r)}"
        : $"{Range(rulers, meters, r)}, {Division(rulers, meters, r)}, 共 {r.Segments} 格";

    /// <summary>新定义的尺子名称: 等分方式 + 范围。</summary>
    public static string NameFor(RulerGraph rulers, MeterMap meters, Ruler r) =>
        r.IsFree ? $"自由尺 {Range(rulers, meters, r)}" : $"{Division(rulers, meters, r)} {Range(rulers, meters, r)}";

    /// <summary>尺子的范围: 起止都在小节线上时是 "第 41–44 小节", 否则 "第 3 小节第 2 拍 – 第 5 小节第 1.5 拍"。</summary>
    public static string Range(RulerGraph rulers, MeterMap meters, Ruler r) => BeatRange(meters, rulers.ToBeat(r.Start), rulers.ToBeat(r.End));

    /// <summary>第 <paramref name="sb"/> 拍到第 <paramref name="eb"/> 拍: 都在小节线上时是 "第 41–44 小节", 否则 "第 3 小节第 2 拍 – 第 5 小节第 1.5 拍"。</summary>
    public static string BeatRange(MeterMap meters, double sb, double eb)
    {
        if (eb < sb) (sb, eb) = (eb, sb);
        if (!double.IsFinite(sb) || !double.IsFinite(eb)) return "?";
        if (IsBarLine(meters, sb) && IsBarLine(meters, eb) && eb > sb)
            return BarRange(meters.BarAt(sb + 1e-9).Index, meters.BarAt(eb + 1e-9).Index);
        return $"{BarPosition(meters, sb)} – {BarPosition(meters, eb)}";
    }

    /// <summary>
    /// 等分方式: 按拍号能对上 "每拍 N 等分" (格数 = 拍数 × N) 或 "每小节 N 等分" 时用连音的说法 (同"变成连音"菜单),
    /// 否则是 "整段 N 等分" 或 "N × M 等分"。自由尺是 "自由尺 (按整毫秒放置)"。
    /// </summary>
    public static string Division(RulerGraph rulers, MeterMap meters, Ruler r)
    {
        if (r.IsFree) return "自由尺 (按整毫秒放置)";
        int n = r.DivisionsPerBeat;
        if (r.Domain == RulerDomain.Beat)
        {
            double sb = rulers.ToBeat(r.Start), eb = rulers.ToBeat(r.End);
            if (eb < sb) (sb, eb) = (eb, sb);
            if (double.IsFinite(sb) && double.IsFinite(eb) && IsBarLine(meters, sb) && eb - sb < 1e6)
            {
                // 拍数按拍号拍 (分母音符) 数: 被截短的小节只算到它的结尾; 终点在拍线上 (不一定在小节线上) 也算每拍 N 等分
                long bars = 0;
                double pulses = 0;
                foreach (var bar in meters.Bars(sb + 1e-9, eb - 1e-9))
                {
                    if (bar.Start >= eb - 1e-9) break;
                    bars++;
                    pulses += (Math.Min(bar.End, eb) - bar.Start) / bar.Signature.PulseBeats;
                }
                if (Math.Abs(r.Beats - pulses) < 1e-6) return Tuplet(TupletMode.PerPulse, n);
                if (IsBarLine(meters, eb) && r.Beats == bars) return Tuplet(TupletMode.PerBar, n);
            }
        }
        return r.Beats == 1 ? $"整段 {n} 等分" : $"{n} × {r.Beats} 等分";
    }

    private static bool IsBarLine(MeterMap meters, double beat) => Math.Abs(meters.NearestBarLine(beat) - beat) < 1e-6;

    /// <summary>"第 3 小节第 2 拍" (拍按拍号的分母音符数, 可以是小数)。</summary>
    private static string BarPosition(MeterMap meters, double beat)
    {
        var bar = meters.BarAt(beat);
        double pulse = (beat - bar.Start) / bar.Signature.PulseBeats + 1;
        return $"第 {bar.Index + 1} 小节第 {Math.Round(pulse, 3).ToString("0.###", CultureInfo.InvariantCulture)} 拍";
    }
}
