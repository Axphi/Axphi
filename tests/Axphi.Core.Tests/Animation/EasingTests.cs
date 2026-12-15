using Axphi.Core.Animation;
using Axphi.Core.Animation.Expressions;

namespace Axphi.Core.Tests.Animation;

[TestClass]
public sealed class EasingTests
{
    [TestMethod]
    public void Bezier_LinearControlPointsIsLinear()
    {
        var e = new BezierEasing(0.25, 0.25, 0.75, 0.75);
        for (double t = 0; t <= 1; t += 0.1) Assert.AreEqual(t, e.Evaluate(t), 1e-6);
    }

    [TestMethod]
    public void Bezier_MatchesCssEase()
    {
        // CSS "ease" = cubic-bezier(0.25, 0.1, 0.25, 1), 在 x=0.5 处约为 0.8024
        var e = new BezierEasing(0.25, 0.1, 0.25, 1);
        Assert.AreEqual(0.8024, e.Evaluate(0.5), 1e-3);
        Assert.AreEqual(0, e.Evaluate(0));
        Assert.AreEqual(1, e.Evaluate(1));
    }

    [TestMethod]
    public void Bezier_AllowsOvershoot()
    {
        var e = new BezierEasing(0.3, 1.6, 0.6, 1.4);
        Assert.IsGreaterThan(1, Enumerable.Range(1, 99).Select(i => e.Evaluate(i / 100.0)).Max());
    }

    [TestMethod]
    public void Bezier_RejectsXOutOfRange()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new BezierEasing(1.2, 0, 0.5, 1));
    }

    [TestMethod]
    public void AllPresets_HitEndpoints()
    {
        foreach (var p in Enum.GetValues<EasingPreset>())
        {
            var e = new PresetEasing(p);
            Assert.AreEqual(0, e.Evaluate(0), 1e-9, p.ToString());
            Assert.AreEqual(1, e.Evaluate(1), 1e-9, p.ToString());
        }
    }

    [TestMethod]
    public void Presets_KnownValues()
    {
        Assert.AreEqual(0.875, new PresetEasing(EasingPreset.CubicOut).Evaluate(0.5), 1e-12);
        Assert.AreEqual(0.25, new PresetEasing(EasingPreset.QuadIn).Evaluate(0.5), 1e-12);
    }

    [TestMethod]
    public void Hold_StaysAtZero()
    {
        Assert.AreEqual(0, Easing.Hold.Evaluate(0.99));
    }

    [TestMethod]
    public void Integral_AnalyticAndNumericAgree()
    {
        Assert.AreEqual(0.5, Easing.Linear.Integral(1), 1e-12);
        // ∫₀¹ t² dt = 1/3
        Assert.AreEqual(1.0 / 3, new PresetEasing(EasingPreset.QuadIn).Integral(1), 1e-9);
        Assert.AreEqual(1.0 / 3, new MathEasing("t^2").Integral(1), 1e-9);
        // ∫₀^0.5 (1-(1-t)³) dt = 0.5 - (1 - 0.5⁴)/4
        Assert.AreEqual(0.5 - (1 - Math.Pow(0.5, 4)) / 4, new PresetEasing(EasingPreset.CubicOut).Integral(0.5), 1e-9);
    }

    [TestMethod]
    public void Equality_IsByValue()
    {
        Assert.AreEqual(new BezierEasing(0.1, 0.2, 0.3, 0.4), new BezierEasing(0.1, 0.2, 0.3, 0.4));
        Assert.AreEqual(new PresetEasing(EasingPreset.SineIn), new PresetEasing(EasingPreset.SineIn));
        Assert.AreEqual(new MathEasing("t*t"), new MathEasing("t*t"));
        Assert.AreNotEqual<Easing>(new PresetEasing(EasingPreset.SineIn), new PresetEasing(EasingPreset.SineOut));
    }

    [TestMethod]
    public void MathEasing_InvalidFallsBackToLinear()
    {
        var e = new MathEasing("t +* 2");
        Assert.IsFalse(e.IsValid);
        Assert.IsNotNull(e.Error);
        Assert.AreEqual(0.3, e.Evaluate(0.3), 1e-12);
    }

    [TestMethod]
    [DataRow("1 - (1 - t)^3", 0.5, 0.875)]
    [DataRow("-t^2", 0.5, -0.25)]
    [DataRow("2^-1", 0, 0.5)]
    [DataRow("2^3^2", 0, 512)]
    [DataRow("sin(pi / 2 * x)", 1, 1)]
    [DataRow("t < 0.5 ? 0 : 1", 0.7, 1)]
    [DataRow("t < 0.5 ? 0 : 1", 0.2, 0)]
    [DataRow("clamp(t * 3, 0, 1)", 0.5, 1)]
    [DataRow("lerp(2, 4, t)", 0.25, 2.5)]
    [DataRow("max(1, 2, 3) + min(4, 5)", 0, 7)]
    [DataRow("1.5e2 + log(100)", 0, 152)]
    [DataRow("smoothstep(0, 1, t)", 0.5, 0.5)]
    [DataRow("step(0.5, t)", 0.5, 1)]
    [DataRow("sign(-t) + abs(-2) + frac(2.75)", 1, 1.75)]
    [DataRow("7 % 4", 0, 3)]
    [DataRow("round(2.5) + ceil(0.1) + floor(1.9)", 0, 5)]
    public void MathCompiler_Evaluates(string expr, double t, double expected)
    {
        var fn = MathExpressionCompiler.Compile(expr);
        Assert.AreEqual(expected, fn(t), 1e-9);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("t +")]
    [DataRow("(t")]
    [DataRow("foo(t)")]
    [DataRow("y")]
    [DataRow("pow(t)")]
    [DataRow("t t")]
    public void MathCompiler_RejectsInvalid(string expr)
    {
        Assert.IsFalse(MathExpressionCompiler.TryCompile(expr, out _, out var error));
        Assert.IsFalse(string.IsNullOrEmpty(error));
    }
}
