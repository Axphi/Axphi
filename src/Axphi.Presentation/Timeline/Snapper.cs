using Axphi.Core.Timing;

namespace Axphi.Presentation.Timeline;

/// <summary>
/// 把一个毫秒时刻吸附成 <see cref="TimeRef"/>。候选: B0 的细分网格、启用吸附的派生尺子刻度、T0 整毫秒 (若启用)、游标。
/// 取像素距离最近且在阈值内的; 都不在阈值内则自由放置。
/// <para>自由放置优先用 B0 小数 (改 BPM 时跟着拍子走); 但在 BPM=0 冻结期间拍子无法区分时刻, 改用 T0。</para>
/// </summary>
public sealed class Snapper
{
    public const double DefaultThresholdPx = 8;

    /// <summary>B0 每拍细分数 (1, 2, 3, 4, 6, 8, 12, 16 ...)。</summary>
    public int BeatDivision { get; set; } = 4;

    public bool Enabled { get; set; } = true;

    public TimeRef Snap(double ms, RulerGraph rulers, double pxPerMs, double? playheadMs = null, double thresholdPx = DefaultThresholdPx)
    {
        if (!Enabled) return Free(ms, rulers);

        double bestDist = thresholdPx / pxPerMs;
        TimeRef? best = null;

        void Consider(TimeRef candidate)
        {
            double cms = rulers.ToMs(candidate);
            double d = Math.Abs(cms - ms);
            if (d <= bestDist) { bestDist = d; best = candidate; }
        }

        foreach (var r in rulers.Rulers)
        {
            if (!r.SnapEnabled) continue;
            if (r.Id == RulerId.Beat)
            {
                if (!r.Visible) continue;
                int div = Math.Max(1, BeatDivision);
                double beat = rulers.ToLocal(RulerId.Beat, ms);
                double k = Math.Round(beat * div);
                Consider(TimeRef.Beat(Normalize(k / div)));
            }
            else if (r.Id == RulerId.Time)
            {
                Consider(TimeRef.Ms(Math.Round(ms)));
            }
            else if (r.Visible)
            {
                double local = Math.Round(rulers.ToLocal(r.Id, ms));
                if (local >= 0 && local <= r.Segments) Consider(new TimeRef(r.Id, local));
            }
        }

        if (playheadMs is { } p && Math.Abs(p - ms) < bestDist) return Free(p, rulers);
        return best ?? Free(ms, rulers);
    }

    /// <summary>不吸附: B0 小数, 冻结期间用 T0。</summary>
    public static TimeRef Free(double ms, RulerGraph rulers)
    {
        double beat = rulers.ToLocal(RulerId.Beat, ms);
        return Math.Abs(rulers.ToMs(TimeRef.Beat(beat)) - ms) < 0.01 ? TimeRef.Beat(beat) : TimeRef.Ms(ms);
    }

    /// <summary>
    /// 把一组关键帧整体平移: 拖动的那个 (anchor) 从 <paramref name="anchorFrom"/> 移到 <paramref name="anchorTo"/>,
    /// 其余的按各自的尺子做等量平移, 尽量保持"在刻度上"的语义 (避免 4.2500000001 这种浮点尾巴)。
    /// </summary>
    public static TimeRef Shift(TimeRef original, TimeRef anchorFrom, TimeRef anchorTo, RulerGraph rulers)
    {
        if (original.Ruler == anchorFrom.Ruler && anchorFrom.Ruler == anchorTo.Ruler)
            return original with { Local = Normalize(original.Local + (anchorTo.Local - anchorFrom.Local)) };

        if (original.Ruler == RulerId.Beat)
            return original with { Local = Normalize(original.Local + rulers.ToBeat(anchorTo) - rulers.ToBeat(anchorFrom)) };

        double msDelta = rulers.ToMs(anchorTo) - rulers.ToMs(anchorFrom);
        if (original.Ruler == RulerId.Time)
            return original with { Local = Normalize(original.Local + msDelta) };

        return original with { Local = Normalize(rulers.ToLocal(original.Ruler, rulers.ToMs(original) + msDelta)) };
    }

    /// <summary>去掉浮点尾巴: 离某个小分母分数极近时取那个分数。</summary>
    public static double Normalize(double v)
    {
        double whole = Math.Floor(v);
        return TimeFormat.TryRational(v - whole, 128, out int n, out int d) ? whole + (double)n / d : v;
    }
}
