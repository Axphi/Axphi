using Axphi.Core.Animation;

namespace Axphi.Core.Timing;

/// <summary>缓动的横轴，与两端关键帧钉在哪把尺上无关。</summary>
public enum TempoBasis { Beat, Seconds }

internal sealed record TempoBake(TempoBasis Basis, double[] Values, string? Warning)
{
    public double MsPerBeat => Basis == TempoBasis.Beat ? TempoCurve.MsPerBeat(Values) : 60000 / Values.Average();
}

/// <summary>按拍等分时保留每格耗时（调和平均），按秒等分时保留每格拍数（算术平均）。</summary>
public static class TempoCurve
{
    public const int MinSteps = 2, MaxSteps = 256, DefaultSteps = 16;
    public const double MinStepBpm = 0, MaxBpm = 100000;

    public static double CurveBpm(double from, double to, Easing easing, double u)
    {
        if (u <= 0) return from;
        if (u >= 1) return to;
        double v = easing is MathEasing { HasFlatEnds: true } m
            ? m.Mix(from, to, m.AmplitudeX, u) : from + (to - from) * easing.Evaluate(u);
        return Math.Clamp(double.IsNaN(v) ? from + (to - from) * u : v, MinStepBpm, MaxBpm);
    }

    internal static TempoBake Bake(TempoKeyframe from, TempoKeyframe to)
    {
        var values = StepValues(from.Bpm, to.Bpm, from.Easing, from.Steps, from.Blend, from.Basis);
        if (from.Basis == TempoBasis.Seconds || values.All(v => v > 0))
            return new(from.Basis, values, null);

        // 保留工程里的按拍选择。只有生效的阶梯改用等时长，改回可达曲线就会恢复。
        var seconds = StepValues(from.Bpm, to.Bpm, from.Easing, from.Steps, from.Blend, TempoBasis.Seconds);
        string reason = from.Easing is LinearEasing && (from.Bpm == 0 || to.Bpm == 0)
            ? "按拍线性变速无法在有限时间内到达终点"
            : "曲线或烘焙结果无法按拍算出有限时长";
        return new(TempoBasis.Seconds, seconds, reason + "，暂按秒缓动");
    }

    public static double[] StepValues(double from, double to, Easing easing, int steps, double? blend, TempoBasis basis = TempoBasis.Beat)
    {
        steps = Math.Clamp(steps, MinSteps, MaxSteps);
        int sub = Math.Max(16, (int)Math.Ceiling(1024.0 / steps));
        if (sub % 2 == 1) sub++;
        var result = new double[steps];
        bool beat = basis == TempoBasis.Beat;
        // 线性直接求每格的对数平均。接近 0 时，固定间隔采样会严重高估耗时。
        if (easing is LinearEasing)
        {
            if (beat && (from == 0 || to == 0)) return result;
            double min = Math.Min(from, to), step = Math.Abs(to - from) / steps;
            for (int i = 0; i < steps; i++)
            {
                double lo = min + step * (from <= to ? i : steps - i - 1);
                result[i] = blend is { } f && double.IsFinite(f) ? lo + Math.Clamp(f, 0, 1) * step
                    : !beat || step == 0 ? lo + step / 2
                    : step / double.LogP1(step / lo);
            }
            return result;
        }
        double Bpm(double u) => CurveBpm(from, to, easing, u);
        for (int i = 0; i < steps; i++)
        {
            double a = (double)i / steps, b = (double)(i + 1) / steps;
            double h = (b - a) / sub;
            double min = double.PositiveInfinity, max = 0, sum = 0;
            bool interiorZero = false;
            for (int k = 0; k <= sub; k++)
            {
                double v = Bpm(k == sub ? b : a + k * h);
                min = Math.Min(min, v);
                max = Math.Max(max, v);
                if (v == 0 && k > 0 && k < sub) interiorZero = true;
                double weight = k == 0 || k == sub ? 1 : k % 2 == 1 ? 4 : 2;
                sum += weight * (beat ? 1 / v : v);
            }
            double mean = sum / (3 * sub);
            if (beat && min == 0)
            {
                // 即使选了上和，也先确认原曲线能走完。零速平台不能跨过一段拍数。
                if (interiorZero || max == 0) continue;
                double mid = (a + b) / 2;
                mean = (InverseIntegral(a, mid, Bpm) + InverseIntegral(b, mid, Bpm)) / (b - a);
                if (!double.IsFinite(mean)) continue;
            }
            double value = blend is { } f && double.IsFinite(f) ? min + Math.Clamp(f, 0, 1) * (max - min)
                : beat ? 1 / mean : mean;
            result[i] = Math.Clamp(value, 0, MaxBpm);
        }
        return result;
    }

    // 单边积分。碰到零点时从外向内对半缩小区间，末端按实测幂次积分余量。
    // 若局部 B ~ r^p，最后 d 的贡献为 d / ((1-p) B(d))。p >= 1 时没有有限结果。
    private static double InverseIntegral(double edge, double mid, Func<double, double> bpm)
    {
        double span = mid - edge, width = Math.Abs(span);
        double V(double x) => bpm(edge + span * x);
        bool zero = V(0) == 0;
        double total = 0, right = 1;
        for (int part = 0; part < (zero ? 16 : 1); part++)
        {
            double left = zero ? right / 2 : 0;
            const int n = 64;
            double h = (right - left) / n, sum = 0;
            for (int k = 0; k <= n; k++)
                sum += (k == 0 || k == n ? 1 : k % 2 == 1 ? 4 : 2) / V(left + k * h);
            total += h * sum / 3;
            right = left;
        }
        if (zero)
        {
            double v = V(right);
            double p = Math.Log2(V(2 * right) / v);
            if (!(p < 1 - 1e-7)) return double.PositiveInfinity;
            total += right / ((1 - p) * v);
        }
        return width * total;
    }

    public static double MsPerBeat(IReadOnlyList<double> values)
    {
        double s = 0;
        foreach (double v in values) s += 60000.0 / v;
        return s / values.Count;
    }
}

/// <summary>一段已解析的 BPM 横幅。两套边界共同描述同一条阶梯。</summary>
public sealed record TempoRamp(TempoKeyframe From, TempoKeyframe To, double StartMs, double StartBeat, double EndMs, double EndBeat,
    IReadOnlyList<double> Values, IReadOnlyList<double> BoundaryMs, IReadOnlyList<double> BoundaryBeats,
    TempoBasis Basis, string? Warning)
{
    public int Steps => Values.Count;
    public double BoundaryBeat(int i) => BoundaryBeats[Math.Clamp(i, 0, Steps)];
    public double CurveBpm(double u) => TempoCurve.CurveBpm(From.Bpm, To.Bpm, From.Easing, u);
    public double StepBpm(double u) => Values[Math.Clamp((int)Math.Floor(u * Steps), 0, Steps - 1)];
}
