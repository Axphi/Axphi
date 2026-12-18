using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Expressions.Tests;

/// <summary>缓动"转成表达式": 转换后 (表达式由真正的 JS 运行时求值) 与转换前的值相同。</summary>
[TestClass]
public sealed class EasingToExpressionTests
{
    private const double Tolerance = 1e-9;

    private static (Chart Chart, JudgeLine Line, ExpressionRuntime Rt) Create()
    {
        var chart = new Chart(120);
        var line = new JudgeLine { Name = "A" };
        chart.AddLine(line);
        return (chart, line, new ExpressionRuntime());
    }

    private static Keyframe<double> Kf(double ms, double value, Easing easing) => new(TimeRef.Ms(ms), value, easing);
    private static Keyframe<Vec2> Kf(double ms, Vec2 value, Easing easing) => new(TimeRef.Ms(ms), value, easing);

    /// <summary>这个属性所有相邻关键帧组成的段 (按时间先后)。</summary>
    private static List<(IAnimatedProperty, IKeyframe, IKeyframe)> AllSegments(IAnimatedProperty p, ITimeResolver time)
    {
        var (kfs, _) = p.ResolveSorted(time);
        return [.. Enumerable.Range(0, kfs.Count - 1).Select(i => (p, kfs[i], kfs[i + 1]))];
    }

    /// <summary>在关键帧附近和段内密集取样 (含关键帧时刻、段前、段后)。</summary>
    private static double[] SampleTimes(double from, double to, int n = 400) =>
        [.. Enumerable.Range(0, n + 1).Select(i => from + (to - from) * i / n), from - 1, to + 1, 0, 1000, 2000, 3000, 999.999, 1000.001, 1999.999];

    private static List<object> Values(IAnimatedProperty p, ITimeResolver time, double[] ts) =>
        [.. ts.Select(t => p.EvaluateBoxed(t, time))];

    private static void AssertSame(List<object> expected, List<object> actual, double[] ts, string what)
    {
        for (int i = 0; i < ts.Length; i++)
        {
            double[] e = Comps(expected[i]), a = Comps(actual[i]);
            for (int c = 0; c < e.Length; c++)
                Assert.AreEqual(e[c], a[c], Tolerance * Math.Max(1, Math.Abs(e[c])), $"{what}: t = {ts[i]}, 分量 {c}");
        }

        static double[] Comps(object v) => v switch { double d => [d], Vec2 p => [p.X, p.Y], _ => throw new InvalidOperationException() };
    }

    /// <summary>转换属性的所有段, 执行 (一条命令), 重新挂接表达式; 返回转换结果。</summary>
    private static EasingToExpression.Result ConvertAll(Chart chart, ExpressionRuntime rt, IAnimatedProperty p, out KeyframesCommand command)
    {
        var result = EasingToExpression.Convert(AllSegments(p, chart.Time), chart.Time, chart.EasingDirection);
        command = new KeyframesCommand("缓动转成表达式", result.Changes);
        command.Execute();
        rt.Bind(chart);
        return result;
    }

    /// <summary>一段 0 → 1000 ms (A → B) 转换前后的值相同, 段的缓动变成线性, 表达式没有错误。</summary>
    private static void CheckScalar(Easing easing, double a = -30, double b = 170)
    {
        var (chart, line, rt) = Create();
        var p = line.Properties.Rotation;
        p.Add(Kf(1000, a, easing));
        p.Add(Kf(2000, b, Easing.Linear));
        rt.Bind(chart);
        var ts = SampleTimes(900, 2100);
        var before = Values(p, chart.Time, ts);

        var result = ConvertAll(chart, rt, p, out var cmd);
        Assert.AreEqual(1, result.Converted, easing.ToString());
        Assert.AreEqual(0, result.Skipped);
        Assert.IsTrue(p.Keyframes.All(k => k.Easing is LinearEasing));
        Assert.IsNotNull(p.Keyframes[0].ValueExpression);
        Assert.AreEqual(p.Keyframes[0].ValueExpression, p.Keyframes[1].ValueExpression, "两端是同一个表达式");
        AssertSame(before, Values(p, chart.Time, ts), ts, easing.ToString());
        Assert.IsFalse(rt.Errors.Any(), string.Join("; ", rt.Errors.Select(e => e.Message)));

        // 一步撤销回到原样
        cmd.Undo();
        rt.Bind(chart);
        Assert.AreEqual(easing, p.Keyframes[0].Easing);
        Assert.IsNull(p.Keyframes[0].ValueExpression);
        AssertSame(before, Values(p, chart.Time, ts), ts, "撤销后");
    }

    [TestMethod]
    public void Bezier_SameValues()
    {
        CheckScalar(new BezierEasing(0.25, 0.1, 0.25, 1));
        CheckScalar(new BezierEasing(0.68, -0.6, 0.32, 1.6)); // 过冲
        CheckScalar(new BezierEasing(0, 1, 1, 0)); // 牛顿迭代在两端导数为 0, 走二分
        CheckScalar(new BezierEasing(0.3, 0.3, 0.7, 0.7)); // 退化为线性
    }

    [TestMethod]
    public void EveryPreset_SameValues()
    {
        foreach (var preset in Enum.GetValues<EasingPreset>()) CheckScalar(new PresetEasing(preset));
    }

    [TestMethod]
    public void Hold_SameValues() => CheckScalar(Easing.Hold);

    [TestMethod]
    public void MathFormula_SameValues()
    {
        CheckScalar(new MathEasing("sin(x)", 0, 2));
        CheckScalar(new MathEasing("x^3 - 2*x + round(x*3)/3 + frac(x) + smoothstep(0, 1, x)", -1.5, 2.5));
        CheckScalar(new MathEasing("Math.cos(x)", 0, Math.PI)); // 上下翻转
        CheckScalar(new MathEasing("1/x", -1, 1.5)); // 奇点附近截取
        CheckScalar(new MathEasing("exp(x) % 3 + hypot(x, 2) + clamp(x, 0, 1) + lerp(1, 2, x) + step(0.5, x) + log(x + 2, 3)", 0, 3));
        CheckScalar(new MathEasing("x > 0.5 ? x : -x", 0, 1));
        CheckScalar(new MathEasing("sin(x)", 0, 2 * Math.PI)); // 两端相同、A ≠ B: 退化为线性
    }

    [TestMethod]
    public void Amplitude_SameValues()
    {
        var wave = new MathEasing("sin(x)", 0, 2 * Math.PI).WithAmplitude(50, 7);
        Assert.IsTrue(wave.HasFlatEnds);
        CheckScalar(wave, 10, 10); // A = B: A + k·(f(x) − f(a))

        // Vec2: x 两端相同 (按 kx 动), y 两端不同 (走不到 B, 线性)
        var (chart, line, rt) = Create();
        var p = line.Properties.Position;
        p.Add(Kf(1000, new Vec2(3, -4), wave));
        p.Add(Kf(2000, new Vec2(3, 90), Easing.Linear));
        rt.Bind(chart);
        var ts = SampleTimes(900, 2100);
        var before = Values(p, chart.Time, ts);
        var result = ConvertAll(chart, rt, p, out _);
        Assert.AreEqual(1, result.Converted);
        AssertSame(before, Values(p, chart.Time, ts), ts, "Vec2 幅度");
        Assert.IsFalse(rt.Errors.Any(), string.Join("; ", rt.Errors.Select(e => e.Message)));
        Assert.AreNotEqual(3.0, ((Vec2)p.Evaluate(1250, chart.Time)).X, "x 按幅度动");
    }

    /// <summary>
    /// 几段相连 (共用的关键帧只改一次, 一个表达式里有几段的分支), 中间夹一段不转换的, 双向关键帧的进入值槽,
    /// 已有表达式的段跳过; 缓动方向为"从上一个"时同样相同。
    /// </summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SeveralSegments_SharedKeyframes_SplitAndSkipped(bool fromPrevious)
    {
        var (chart, line, rt) = Create();
        chart.EasingDirection = fromPrevious ? EasingDirection.FromPrevious : EasingDirection.ToNext;
        var p = line.Properties.Rotation;
        Easing e1 = new BezierEasing(0.2, 0.9, 0.3, 1.2), e2 = new PresetEasing(EasingPreset.ElasticOut),
            e3 = new MathEasing("sin(x)", 0, 2 * Math.PI).WithAmplitude(20, 1), e4 = new PresetEasing(EasingPreset.QuadIn);
        // 到下一个: 缓动存在起点; 从上一个: 存在终点
        Easing[] at = fromPrevious ? [Easing.Linear, e1, e2, e3, e4, Easing.Linear] : [e1, e2, e3, e4, Easing.Linear, Easing.Linear];
        p.Add(Kf(0, 5, at[0]));
        p.Add(Kf(500, 40, at[1]) with { InValue = -20 }); // 双向: 进入 -20, 离开 40
        p.Add(Kf(1000, 40, at[2]));
        p.Add(Kf(1700, 40, at[3]));
        p.Add(Kf(2500, 0, at[4]) with { ValueExpression = "value + time / 1000" }); // 已有表达式: 3 → 4 这一段跳过
        p.Add(Kf(3000, 9, at[5]));
        rt.Bind(chart);
        var ts = SampleTimes(-100, 3100, 800);
        var before = Values(p, chart.Time, ts);

        // 只转换前四段中的 0→1、1→2、3→4 (2→3 不转换, 3→4 有表达式)
        var all = AllSegments(p, chart.Time);
        var result = EasingToExpression.Convert([all[0], all[1], all[3]], chart.Time, chart.EasingDirection);
        Assert.AreEqual(2, result.Converted);
        Assert.AreEqual(1, result.Skipped);
        Assert.HasCount(3, result.Changes, "关键帧 0、1、2 各一处变化");
        var cmd = new KeyframesCommand("缓动转成表达式", result.Changes);
        cmd.Execute();
        rt.Bind(chart);

        AssertSame(before, Values(p, chart.Time, ts), ts, fromPrevious ? "从上一个" : "到下一个");
        Assert.IsFalse(rt.Errors.Any(), string.Join("; ", rt.Errors.Select(e => e.Message)));
        var k1 = p.Keyframes[1];
        Assert.IsNotNull(k1.InValueExpression, "双向关键帧: 进入值槽也写了");
        Assert.AreEqual(k1.ValueExpression, k1.InValueExpression);
        Assert.AreEqual(e3, fromPrevious ? p.Keyframes[3].Easing : p.Keyframes[2].Easing, "不转换的段缓动不变");
        Assert.IsNull(p.Keyframes[3].ValueExpression);

        cmd.Undo();
        rt.Bind(chart);
        AssertSame(before, Values(p, chart.Time, ts), ts, "撤销后");
    }

    /// <summary>表达式自成一体: 只用 JS 的 Math, 不引用预设名; 时刻和值写成精确的数。</summary>
    [TestMethod]
    public void Script_IsSelfContained()
    {
        string s = EasingScript.Segment(new PresetEasing(EasingPreset.BounceInOut), 0.1, 1e3 / 3, -0.3, 2.0 / 3);
        StringAssert.Contains(s, "0.1");
        StringAssert.Contains(s, (1e3 / 3).ToString("R", System.Globalization.CultureInfo.InvariantCulture));
        StringAssert.Contains(s, "(-0.3)");
        Assert.DoesNotContain("Bounce", s);
        Assert.DoesNotContain("ease", s, StringComparison.OrdinalIgnoreCase);
    }
}
