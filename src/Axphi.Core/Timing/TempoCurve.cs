using Axphi.Core.Animation;

namespace Axphi.Core.Timing;

/// <summary>
/// BPM 曲线 → 阶梯: 两个 BPM 关键帧之间按缓动走一条曲线 (横轴是拍, 不是毫秒), 实际生效的是把这一段在拍上等分成 N 份、
/// 每份一个常值 BPM 的阶梯函数。每份取什么值由采样方式决定:
/// <list type="bullet">
/// <item><b>积分相等</b> (<c>blend</c> 为 null, 默认): 这一份的常值让它走完的时间正好等于曲线走完的时间。
/// 时间 = ∫ 60000 / bpm(b) db, 所以常值是曲线在这一份上的<b>调和平均</b> (不是算术平均)。
/// 于是每个等分点 (以及之后的一切) 的毫秒和平滑曲线完全一样。</item>
/// <item><b>下和 ↔ 上和</b> (<c>blend</c> = λ ∈ [0, 1]): 取这一份上曲线的最小值 m 和最大值 M, 常值 = m + λ (M − m)。
/// 0 是下和 (Darboux 下和: 每份取最小值), 1 是上和 (每份取最大值)。</item>
/// </list>
/// 曲线值限制在 [<see cref="MinStepBpm"/>, <see cref="MaxBpm"/>] 内 (公式可能过冲成负数或 0; BPM 为 0 会让这一份永远走不完)。
/// 每份的值只取决于曲线的形状 (起止 BPM、缓动、N、采样方式), 和这一段有多长无关: 所以终点在毫秒尺上时也能直接求出它在第几拍。
/// </summary>
public static class TempoCurve
{
    /// <summary>等分数 (采样数) 的范围与默认值。</summary>
    public const int MinSteps = 2, MaxSteps = 256, DefaultSteps = 16;

    /// <summary>曲线上 BPM 的下限: 曲线过冲到 0 或负数时按它算 (每一份都要能走完)。</summary>
    public const double MinStepBpm = 1;

    /// <summary>BPM 的上限 (同 BPM 关键帧数值的上限)。</summary>
    public const double MaxBpm = 100000;

    /// <summary>
    /// 曲线在 u (这一段里的进度, 按拍, 0~1) 处的 BPM: <paramref name="from"/> + (<paramref name="to"/> − <paramref name="from"/>) × 缓动(u),
    /// 限制在 [<see cref="MinStepBpm"/>, <see cref="MaxBpm"/>]。缓动求值失败 (NaN) 时按线性。
    /// </summary>
    public static double CurveBpm(double from, double to, Easing easing, double u)
    {
        double p = easing.Evaluate(u);
        if (double.IsNaN(p)) p = u;
        double v = from + (to - from) * p;
        if (double.IsNaN(v)) v = from + (to - from) * u;
        return Math.Clamp(v, MinStepBpm, MaxBpm);
    }

    /// <summary>
    /// 每一份的常值 BPM (共 <paramref name="steps"/> 份, 限制在 <see cref="MinSteps"/>~<see cref="MaxSteps"/>)。
    /// <paramref name="blend"/> 为 null 是积分相等 (调和平均), 否则是下和 → 上和之间的比例 (0~1)。
    /// 每份内用 Simpson 公式积分 1 / bpm, 最小值、最大值取自同样的采样点。
    /// </summary>
    public static double[] StepValues(double from, double to, Easing easing, int steps, double? blend)
    {
        steps = Math.Clamp(steps, MinSteps, MaxSteps);
        // 每份的子区间数 (偶数): 份少时细分多些, 总采样数约 1024~4096
        int sub = Math.Max(16, (int)Math.Ceiling(1024.0 / steps));
        if (sub % 2 == 1) sub++;
        double lambda = blend is { } b && double.IsFinite(b) ? Math.Clamp(b, 0, 1) : double.NaN;
        var result = new double[steps];
        for (int i = 0; i < steps; i++)
        {
            double u0 = (double)i / steps, u1 = (double)(i + 1) / steps;
            double h = (u1 - u0) / sub;
            double min = double.PositiveInfinity, max = double.NegativeInfinity, sum = 0;
            for (int k = 0; k <= sub; k++)
            {
                double v = CurveBpm(from, to, easing, k == sub ? u1 : u0 + k * h);
                min = Math.Min(min, v);
                max = Math.Max(max, v);
                double w = k == 0 || k == sub ? 1 : k % 2 == 1 ? 4 : 2;
                sum += w / v;
            }
            double value;
            if (double.IsNaN(lambda))
            {
                double meanInverse = sum / (3.0 * sub); // (h/3)·Σ / (u1 − u0)
                value = 1 / meanInverse;
            }
            else value = min + lambda * (max - min);
            result[i] = Math.Clamp(double.IsFinite(value) ? value : from, MinStepBpm, MaxBpm);
        }
        return result;
    }

    /// <summary>
    /// 阶梯走完整段所需的毫秒数与拍数之比 (毫秒 / 拍): Σ (1/N) · 60000 / v。
    /// 段长 L 拍时用时 L × 它; 终点在毫秒尺上时, 段长 = 用时 / 它。
    /// </summary>
    public static double MsPerBeat(IReadOnlyList<double> values)
    {
        double s = 0;
        foreach (double v in values) s += 60000.0 / v;
        return s / values.Count;
    }
}

/// <summary>
/// 一段 BPM 曲线 (两个 BPM 关键帧之间缓动不是定格时) 解析后的样子: 从 <see cref="From"/> 到 <see cref="To"/>,
/// 起止的 (毫秒, 拍), 每一份的常值 BPM (<see cref="Values"/>), 以及每个等分点的毫秒 (<see cref="BoundaryMs"/>, N + 1 个, 含两端)。
/// 这就是这一段生成的等分尺: 刻度在等分点上 (见 <see cref="BoundaryBeat"/>)。
/// </summary>
public sealed record TempoRamp(TempoKeyframe From, TempoKeyframe To, double StartMs, double StartBeat, double EndMs, double EndBeat,
    IReadOnlyList<double> Values, IReadOnlyList<double> BoundaryMs)
{
    /// <summary>等分数 N。</summary>
    public int Steps => Values.Count;

    /// <summary>第 <paramref name="i"/> 个等分点 (0..N) 的拍。</summary>
    public double BoundaryBeat(int i) => i <= 0 ? StartBeat : i >= Steps ? EndBeat : StartBeat + (EndBeat - StartBeat) * i / Steps;

    /// <summary>平滑曲线在进度 u (按拍, 0~1) 处的 BPM (限制同阶梯)。</summary>
    public double CurveBpm(double u) => TempoCurve.CurveBpm(From.Bpm, To.Bpm, From.Easing, u);

    /// <summary>阶梯在进度 u 处的 BPM (第几份的常值)。</summary>
    public double StepBpm(double u) => Values[Math.Clamp((int)Math.Floor(u * Steps), 0, Steps - 1)];
}
