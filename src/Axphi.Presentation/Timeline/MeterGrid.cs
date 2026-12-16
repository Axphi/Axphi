using System.Globalization;
using Axphi.Core.Timing;

namespace Axphi.Presentation.Timeline;

/// <summary>
/// 按拍号生成的一条网格线 (位置以 B0 的拍计)。
/// <see cref="Level"/>: 3 小节线, 2 拍线 (以拍号的分母音符为一拍), 1 吸附细分, 0 更细。
/// 标签: 小节线是小节号 (1 起), 拍线是 "小节.拍" (例如 3.2)。
/// </summary>
public readonly record struct MeterGridLine(double Beat, int Level, string? Label);

/// <summary>时间线拍尺、网格和判定线编辑区共用的"按拍号分组"的网格。</summary>
public static class MeterGrid
{
    /// <summary>
    /// [<paramref name="fromBeat"/>, <paramref name="toBeat"/>] 内的网格线, 按拍排序。
    /// </summary>
    /// <param name="beatPx">每拍 (四分音符) 多少像素 (可见范围内的平均值)。</param>
    /// <param name="snapDivision">吸附细分 (每拍几份, 2 的幂): 落在它上面的细分线为 1 级。</param>
    /// <param name="finestPerBeat">最细画到每拍几份 (2 的幂)。</param>
    /// <param name="minPx">线的最小间距: 再密的层级不画 (小节线太密时隔 2^k 个小节画一条)。</param>
    /// <param name="labelPx">标签的最小间距。</param>
    public static List<MeterGridLine> Build(MeterMap meters, double fromBeat, double toBeat, double beatPx,
        int snapDivision, int finestPerBeat, double minPx, double labelPx, int maxLines = 5000)
    {
        var result = new List<MeterGridLine>();
        if (!(beatPx > 0) || !double.IsFinite(beatPx) || !(toBeat > fromBeat)) return result;

        // 拍线以下的细分步长 (拍): 2 的幂, 最细 1/finestPerBeat, 间距不小于 minPx
        double step = 1.0 / Math.Max(1, finestPerBeat);
        while (step * beatPx < minPx) step *= 2;
        int div = Math.Max(1, snapDivision);

        foreach (var bar in meters.Bars(fromBeat, toBeat))
        {
            if (result.Count >= maxLines) break;
            var sig = bar.Signature;
            double barPx = sig.BarBeats * beatPx;
            long number = bar.Index + 1;
            if (barPx < minPx)
            {
                // 小节太密: 只画每 2^k 个小节
                long every = 2;
                while (every * barPx < minPx) every *= 2;
                if (Mod(bar.Index, every) == 0)
                    result.Add(new(bar.Start, 3, Mod(bar.Index, LabelEvery(barPx, labelPx)) == 0 ? Text(number) : null));
                continue;
            }
            result.Add(new(bar.Start, 3, Mod(bar.Index, LabelEvery(barPx, labelPx)) == 0 ? Text(number) : null));

            double pulse = sig.PulseBeats, pulsePx = pulse * beatPx;
            if (pulsePx < minPx) continue;
            bool labelPulse = pulsePx >= labelPx;
            int subdivisions = step < pulse ? (int)Math.Round(pulse / step) : 1;
            for (int j = 0; j < sig.Numerator; j++)
            {
                double ps = bar.Start + j * pulse;
                if (ps > toBeat) break;
                if (ps + pulse < fromBeat) continue;
                if (j > 0) result.Add(new(ps, 2, labelPulse ? Text(number) + "." + Text(j + 1) : null));
                for (int m = 1; m < subdivisions; m++)
                {
                    double b = ps + m * step;
                    bool onDivision = Math.Abs(b * div - Math.Round(b * div)) < 1e-6;
                    result.Add(new(b, onDivision ? 1 : 0, null));
                }
            }
        }
        return result;
    }

    /// <summary>每几个小节标一个小节号 (2 的幂)。</summary>
    private static long LabelEvery(double barPx, double labelPx)
    {
        long every = 1;
        while (every * barPx < labelPx) every *= 2;
        return every;
    }

    private static long Mod(long a, long m) => ((a % m) + m) % m;

    private static string Text(long v) => v.ToString(CultureInfo.InvariantCulture);
}
