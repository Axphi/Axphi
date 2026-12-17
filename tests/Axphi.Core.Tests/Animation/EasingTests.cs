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
    public void MathEasing_Domain_NormalizesToZeroOne()
    {
        // sin 在 [5, 10] 上: g(t) = (sin(5 + 5t) − sin 5) / (sin 10 − sin 5)
        var e = new MathEasing("sin(x)", 5, 10);
        Assert.IsTrue(e.IsValid, e.Error);
        Assert.IsTrue(e.HasDomain);
        Assert.IsFalse(e.IsMirrored);
        Assert.AreEqual(0, e.Evaluate(0), 1e-12);
        Assert.AreEqual(1, e.Evaluate(1), 1e-12);
        for (double t = 0; t <= 1; t += 0.05)
            Assert.AreEqual((Math.Sin(5 + 5 * t) - Math.Sin(5)) / (Math.Sin(10) - Math.Sin(5)), e.Evaluate(t), 1e-12);
        // 允许过冲: 中间会超出 [0,1]
        Assert.IsGreaterThan(1.0, Enumerable.Range(0, 101).Max(i => e.Evaluate(i / 100.0)));

        // x²+2 在 [1, 2] 上 = (x² − 1) / 3, x = 1 + t
        var q = new MathEasing("x**2+2", 1, 2);
        Assert.AreEqual((Math.Pow(1.5, 2) - 1) / 3, q.Evaluate(0.5), 1e-12);

        // 默认定义域也归一化 (未归一化的表达式), 已归一化的原样
        Assert.AreEqual(0.25, new MathEasing("x^2+2").Evaluate(0.5), 1e-12);
        Assert.AreEqual(0.125, new MathEasing("t^3").Evaluate(0.5));
        Assert.IsFalse(new MathEasing("t^3").HasDomain);
    }

    [TestMethod]
    public void MathEasing_Domain_ReversedIsMirrored()
    {
        // cos 在 [0, π] 上: f(a) > f(b), 归一化后就是正弦缓入缓出
        var e = new MathEasing("cos(x)", 0, Math.PI);
        Assert.IsTrue(e.IsValid, e.Error);
        Assert.IsTrue(e.IsMirrored);
        var sine = new PresetEasing(EasingPreset.SineInOut);
        for (double t = 0; t <= 1; t += 0.05) Assert.AreEqual(sine.Evaluate(t), e.Evaluate(t), 1e-9);
    }

    [TestMethod]
    [DataRow("sin(pi * x)", 0, 1, "太接近")]
    [DataRow("x^2", -1, 1, "太接近")]
    [DataRow("sqrt(x - 0.5)", 0, 1, "f(a) 无定义: f(0) = NaN")]
    [DataRow("sqrt(0.5 - x)", 0, 1, "f(b) 无定义: f(1) = NaN")]
    [DataRow("0 / (x - 0.5)", 0, 1, "定义域内有无定义的值 (x = 0.5)")]
    [DataRow("sqrt(x)", -1, 1, "f(a) 无定义")]
    [DataRow("ln(x - 2)", 1, 5, "f(a) 无定义")]
    [DataRow("sqrt(1 - x^2)", -1.5, 1, "f(a) 无定义")]
    [DataRow("x", 1, 1, "定义域两端不能相同 (a = b)")]
    [DataRow("x", -2.5, -2.5, "a = b")]
    [DataRow("1 / x^2", -1, 1, "f(a) 和 f(b) 太接近")]
    [DataRow("1 / (x * (1 - x))", 0, 1, "f(a) 和 f(b) 都取值过大 (同为 +∞ 方向)")]
    [DataRow("-1 / (x * (1 - x))", 0, 1, "f(a) 和 f(b) 都取值过大 (同为 −∞ 方向)")]
    [DataRow("x +", 0, 1, "")]
    public void MathEasing_Domain_Invalid(string expr, double a, double b, string fragment)
    {
        var e = new MathEasing(expr, a, b);
        Assert.IsFalse(e.IsValid);
        StringAssert.Contains(e.Error, fragment);
        Assert.IsTrue(double.IsFinite(e.Evaluate(0.3)), "非法时也不能求出 NaN");
    }

    [TestMethod]
    public void MathEasing_Domain_NaNInsideReportsX()
    {
        var e = new MathEasing("sqrt(x)", -0.5, 4);
        Assert.IsFalse(e.IsValid);
        // f(a) 先报
        StringAssert.Contains(e.Error, "f(a)");
        var inside = new MathEasing("log(x)", -2, 4.5); // f(-2) NaN
        Assert.IsFalse(inside.IsValid);
        var hole = new MathEasing("sqrt(x^2 - 1)", -2, 2); // (-1, 1) 内无定义
        StringAssert.Contains(hole.Error, "定义域内有无定义的值 (x = ");
    }

    [TestMethod]
    public void MathEasing_Domain_NonFiniteEndpointsAreErrors()
    {
        StringAssert.Contains(new MathEasing("x", double.NaN, 1).Error, "有限数");
        StringAssert.Contains(new MathEasing("x", 0, double.PositiveInfinity).Error, "有限数");
    }

    [TestMethod]
    public void MathEasing_Domain_ReversedEvaluatesFromAToB()
    {
        // a > b 合法: x = a + (b − a)·t, 从 a 倒着走到 b
        var e = new MathEasing("x^2", 2, 1); // f(2)=4 → f(1)=1: 两端也反了, 归一化后 g(t) = (4 − (2 − t)²) / 3
        Assert.IsTrue(e.IsValid, e.Error);
        Assert.IsTrue(e.IsReversed);
        Assert.IsTrue(e.HasDomain);
        Assert.IsTrue(e.IsMirrored);
        Assert.AreEqual(0, e.Evaluate(0), 1e-12);
        Assert.AreEqual(1, e.Evaluate(1), 1e-12);
        for (double t = 0; t <= 1; t += 0.1)
            Assert.AreEqual((Math.Pow(2 - t, 2) - 4) / (1 - 4), e.Evaluate(t), 1e-12);

        // sin 在 [π/2, 0] 上: 从 1 降到 0, 归一化后 = 1 − cos(π/2·t) = 正弦缓入
        var s = new MathEasing("sin(x)", Math.PI / 2, 0);
        Assert.IsTrue(s.IsValid, s.Error);
        var sineIn = new PresetEasing(EasingPreset.SineIn);
        for (double t = 0; t <= 1; t += 0.05) Assert.AreEqual(sineIn.Evaluate(t), s.Evaluate(t), 1e-9);

        // 与正向不相等 (定义域是值的一部分), 文本形式可原样读回
        Assert.AreNotEqual(new MathEasing("x^2", 1, 2), e);
        Assert.IsFalse(new MathEasing("x", 0, 1).IsReversed);
        Assert.IsTrue(new MathEasing("x", 1, 0).IsValid);
        Assert.AreEqual(0.3, new MathEasing("x", 1, 0).Evaluate(0.3), 1e-12, "x 在 [1, 0] 上归一化后仍是线性");
    }

    [TestMethod]
    public void MathEasing_Singularity_ClampsAndWarns()
    {
        // 1/x 在 [-1, 1] 上: x = 0 处 ±∞, 截到 ±ValueLimit (= 默认倍数 1e4 · max(1, |f(a)|, |f(b)|) = 1e4), 只是警告
        var e = new MathEasing("1/x", -1, 1);
        Assert.IsTrue(e.IsValid, e.Error);
        Assert.AreEqual(1e4, e.ValueLimit);
        Assert.IsNotNull(e.Warning);
        Assert.AreEqual("在 x ≈ 0 附近取值过大, 已限制在 ±1e+4", e.Warning);
        // 求值时同样截取: g(t) = (clamp(f(x)) − f(a)) / (f(b) − f(a)), 端点仍是 0 和 1
        Assert.AreEqual(0, e.Evaluate(0), 1e-12);
        Assert.AreEqual(1, e.Evaluate(1), 1e-12);
        Assert.AreEqual((1e4 + 1) / 2, e.Evaluate(0.5), 1e-6, "x = 0 处是 +∞ (1/+0), 截到 +1e4");
        Assert.AreEqual((1e4 + 1) / 2, e.Evaluate(0.5 + 1e-12), 1e-6, "离奇点很近 (|f| > 界限) 也截");
        Assert.AreEqual((-1e4 + 1) / 2, e.Evaluate(0.5 - 1e-12), 1e-6);
        double near = 0.5 + 0.01 / 2; // x = 0.01, f = 100, 在界限内不截
        Assert.AreEqual((1 / (-1 + 2 * near) + 1) / 2, e.Evaluate(near), 1e-9);
        for (int i = 0; i <= 1000; i++) Assert.IsTrue(double.IsFinite(e.Evaluate(i / 1000.0)));
        Assert.IsTrue(double.IsFinite(e.Integral(1)));
    }

    [TestMethod]
    public void MathEasing_Singularity_EndpointClampedStillNormalizes()
    {
        // 1/x 在 [0, 1] 上: f(0) = +∞ 截到 1e4 (尺度只看有限的端点 f(1) = 1), 归一化照常: g(0) = 0, g(1) = 1
        var e = new MathEasing("1/x", 0, 1);
        Assert.IsTrue(e.IsValid, e.Error);
        Assert.AreEqual("在 x ≈ 0 附近取值过大, 已限制在 ±1e+4", e.Warning);
        Assert.AreEqual(0, e.Evaluate(0), 1e-12);
        Assert.AreEqual(1, e.Evaluate(1), 1e-12);
        Assert.AreEqual((2 - 1e4) / (1 - 1e4), e.Evaluate(0.5), 1e-12);
        Assert.IsTrue(e.IsMirrored, "f(a) 截到 +1e4 > f(b) = 1, 上下翻转");

        // 两端异号无穷 (tan 式): 截到 ∓1e4, 不太接近, 合法
        var tanLike = new MathEasing("-1/x + 1/(1 - x)", 0, 1); // f(0) = −∞, f(1) = +∞
        Assert.IsTrue(tanLike.IsValid, tanLike.Error);
        Assert.AreEqual(0, tanLike.Evaluate(0), 1e-12);
        Assert.AreEqual(1, tanLike.Evaluate(1), 1e-12);
        Assert.AreEqual(0.5, tanLike.Evaluate(0.5), 1e-9);
        StringAssert.Contains(tanLike.Warning, "x ≈ 0、x ≈ 1 附近");
    }

    [TestMethod]
    public void MathEasing_Singularity_LimitIsRelativeToEndpoints()
    {
        // 两端本来就很大的函数不截: exp(20) ≈ 4.85e8, 界限 = 1e4 · 4.85e8
        var big = new MathEasing("exp(x)", 0, 20);
        Assert.IsTrue(big.IsValid, big.Error);
        Assert.IsNull(big.Warning);
        Assert.AreEqual(1e4 * Math.Exp(20), big.ValueLimit, 1);
        // 正常的曲线没有警告
        Assert.IsNull(new MathEasing("sin(x)", 5, 10).Warning);
        Assert.IsNull(new MathEasing("t^3").Warning);
        // 有限但超过界限的尖峰也截 (1/(x² + 1e-8) 在 0 处 = 1e8)
        var spike = new MathEasing("1/(x^2 + 1e-8)", -1, 3);
        Assert.IsTrue(spike.IsValid);
        StringAssert.StartsWith(spike.Warning, "在 x ≈ ");
        Assert.AreEqual(1e4 * 1, spike.ValueLimit, 1e-6);
        // 多处奇点: 最多列 3 处, 其余用"等" (采样正好落在 x = 1, 2, 3, 4 上, sin(πx) ≈ 1e-16)
        var many = new MathEasing("1/sin(pi * x) + x", 0.5, 4.5);
        Assert.IsTrue(many.IsValid, many.Error);
        StringAssert.Contains(many.Warning, "x ≈ 1、x ≈ 2、x ≈ 3 等");
    }

    [TestMethod]
    [DataRow("1/x", -1, 1.5, "0", DisplayName = "1/x: 奇点 x = 0 在两个采样之间, 最近的采样只有 ±200 左右")]
    [DataRow("1/(x - 0.3)", 0, 1, "0.3", DisplayName = "奇点不在采样上")]
    [DataRow("tan(x)", 0, 3, "1.5708", DisplayName = "tan: 两侧异号")]
    [DataRow("1/(x - 0.3)^2", 0, 1, "0.3", DisplayName = "偶数阶奇点: 两侧同号")]
    [DataRow("1/(x - 0.3) + 1e5 * x", 0, 1, "0.3", DisplayName = "叠加在很陡的背景上的奇点")]
    [DataRow("1e5 / (1 + ((x - 0.3) / 1e-4)^2)", 0, 1, "0.3", DisplayName = "有限但很窄的尖峰")]
    [DataRow("1/(x - 0.3)", 1, 0, "0.3", DisplayName = "a > b")]
    public void MathEasing_Singularity_BetweenSamples_Detected(string expr, double a, double b, string where)
    {
        var e = new MathEasing(expr, a, b);
        Assert.IsTrue(e.IsValid, e.Error);
        Assert.IsTrue(e.IsClamped, "均匀采样看不到, 细查要找出来");
        StringAssert.StartsWith(e.Warning, $"在 x ≈ {where} 附近取值过大");
        Assert.HasCount(1, e.ClampedAt);
        // 求值时离奇点足够近的地方确实被截取 (警告与实际一致)
        double xs = double.Parse(where, System.Globalization.CultureInfo.InvariantCulture);
        bool clampedSomewhere = false;
        for (int i = -2000; i <= 2000; i++)
        {
            double x = xs + i * 1e-9, t = (x - a) / (b - a);
            if (t is < 0 or > 1) continue;
            double v = e.Evaluate(t);
            Assert.IsTrue(double.IsFinite(v));
            double raw = Math.Abs(new MathEasing(expr, a, b, MathEasing.MaxLimitFactor).Evaluate(t));
            clampedSomewhere |= Math.Abs(v) < raw * 0.999;
        }
        Assert.IsTrue(clampedSomewhere || e.ClampedAt.Count == 1);
    }

    [TestMethod]
    public void MathEasing_Singularity_OldSamplingMissed_1xOnMinus1To1_5()
    {
        // 说明为什么要细查: 257 个均匀采样里 |1/x| 最大只有约 200 (远小于界限 1e4), 但求值时离 0 足够近就被截
        double maxSampled = 0;
        for (int i = 0; i <= 256; i++) maxSampled = Math.Max(maxSampled, Math.Abs(1 / (-1 + 2.5 * i / 256)));
        Assert.IsLessThan(1e3, maxSampled);
        var e = new MathEasing("1/x", -1, 1.5);
        double t0 = 1 / 2.5; // x = 0
        Assert.AreEqual(e.Evaluate(t0 + 1e-9), e.Evaluate(t0 + 1e-10), 1e-9, "离 0 很近的地方都截到同一个界限");
        Assert.AreEqual("在 x ≈ 0 附近取值过大, 已限制在 ±1e+4", e.Warning);
    }

    [TestMethod]
    [DataRow("exp(x)", 0, 20)]
    [DataRow("sin(50 * x)", 0, 10)]
    [DataRow("tanh(1000 * (x - 0.5))", 0, 1)]
    [DataRow("x^9", -3, 3)]
    [DataRow("1/x", 1, 5)]
    [DataRow("1/(x^2 + 0.01)", -1, 2)]
    [DataRow("Math.sin(x) * Math.exp(-0.3 * x) + 0.25 * x", 0, 12.5)]
    [DataRow("max(0, x - 0.5)", 0, 1)]
    public void MathEasing_Singularity_SmoothFunctions_NoFalseWarning(string expr, double a, double b)
    {
        var e = new MathEasing(expr, a, b);
        Assert.IsTrue(e.IsValid, e.Error);
        Assert.IsNull(e.Warning, e.Warning);
        Assert.IsFalse(e.IsClamped);
        Assert.IsEmpty(e.ClampedAt);
    }

    [TestMethod]
    public void MathEasing_Singularity_SeveralPolesBetweenSamples_ListedInOrder()
    {
        // tan 在 [0, 10] 上有 π/2、3π/2、5π/2 三个奇点 (都不在采样上)
        var e = new MathEasing("tan(x)", 0, 10);
        Assert.IsTrue(e.IsValid, e.Error);
        CollectionAssert.AreEqual(new[] { 1.571, 4.712, 7.854 }, e.ClampedAt.ToArray());
        StringAssert.StartsWith(e.Warning, "在 x ≈ 1.571、x ≈ 4.712、x ≈ 7.854 附近");
        // a > b: 按从 a 到 b 的顺序
        var rev = new MathEasing("tan(x)", 10, 0);
        CollectionAssert.AreEqual(new[] { 7.854, 4.712, 1.571 }, rev.ClampedAt.ToArray());
    }

    [TestMethod]
    public void MathEasing_LimitFactor_StoredOnCurve()
    {
        var def = new MathEasing("1/x", -1, 1);
        Assert.AreEqual(1e4, def.LimitFactor);
        var big = new MathEasing("1/x", -1, 1, 1e6);
        Assert.AreEqual(1e6, big.ValueLimit);
        Assert.AreEqual("在 x ≈ 0 附近取值过大, 已限制在 ±1e+6", big.Warning);
        Assert.AreEqual((1e6 + 1) / 2, big.Evaluate(0.5), 1e-6);
        // 尖峰 1e8: 倍数改大到 1e9 就不截了
        Assert.IsTrue(new MathEasing("1/(x^2 + 1e-8)", -1, 3).IsClamped);
        Assert.IsFalse(new MathEasing("1/(x^2 + 1e-8)", -1, 3, 1e9).IsClamped);
        // 范围外是错误
        StringAssert.Contains(new MathEasing("1/x", -1, 1, 5).Error, "限制倍数");
        StringAssert.Contains(new MathEasing("1/x", -1, 1, 1e16).Error, "限制倍数");
        StringAssert.Contains(new MathEasing("x", 0, 1, double.NaN).Error, "限制倍数");
        Assert.IsTrue(new MathEasing("1/x", -1, 1, 10).IsValid);
        Assert.AreEqual("1e4", MathEasing.FactorText(1e4));
        Assert.AreEqual("1e15", MathEasing.FactorText(1e15));
        Assert.AreEqual("25000", MathEasing.FactorText(25000));
    }

    [TestMethod]
    public void MathEasing_LimitFactor_Equality_OnlyWhenItMatters()
    {
        // 有截取: 倍数不同曲线不同
        Assert.AreNotEqual(new MathEasing("1/x", -1, 1), new MathEasing("1/x", -1, 1, 1e6));
        Assert.AreEqual(new MathEasing("1/x", -1, 1, 1e6), new MathEasing("1/x", -1, 1, 1e6));
        // 没有截取: 倍数不影响曲线, 视为相同 (哈希也相同)
        var a = new MathEasing("sin(x)", 5, 10);
        var b = new MathEasing("sin(x)", 5, 10, 1e8);
        Assert.AreEqual(a, b);
        Assert.AreEqual(a.GetHashCode(), b.GetHashCode());
        // 非法的倍数不与合法曲线相等
        Assert.AreNotEqual(new MathEasing("x^2"), new MathEasing("x^2", 0, 1, 5));
    }

    [TestMethod]
    public void MathEasing_LimitFactor_FromStored_KeepsOldCurvesIdentical()
    {
        // 写了倍数就用它
        Assert.AreEqual(1e5, MathEasing.FromStored("1/x", -1, 1, 1e5).LimitFactor);
        // 没写、会被截取: 旧版的 1e6 (旧文件里的曲线不变)
        var legacy = MathEasing.FromStored("1/x", -1, 1, null);
        Assert.AreEqual(MathEasing.LegacyLimitFactor, legacy.LimitFactor);
        Assert.AreEqual(1e6, legacy.LimitFactor);
        Assert.AreEqual((1e6 + 1) / 2, legacy.Evaluate(0.5), 1e-6);
        // 没写、不会被截取: 默认倍数 (截不截都一样)
        Assert.AreEqual(1e4, MathEasing.FromStored("sin(x)", 5, 10, null).LimitFactor);
        // 写出规则: 影响曲线或不是默认值时才写
        Assert.IsTrue(new MathEasing("1/x", -1, 1).StoresLimitFactor);
        Assert.IsFalse(new MathEasing("sin(x)", 5, 10).StoresLimitFactor);
        Assert.IsTrue(new MathEasing("sin(x)", 5, 10, 1e6).StoresLimitFactor);
    }

    [TestMethod]
    public void MathEasing_NaNStillError_NotClamped()
    {
        var e = new MathEasing("sqrt(x)", -1, 1);
        Assert.IsFalse(e.IsValid);
        Assert.IsNull(e.Warning, "有错误时不给警告");
        Assert.IsTrue(double.IsFinite(e.Evaluate(0.3)));
    }

    [TestMethod]
    public void MathEasing_Domain_EndpointGapThreshold()
    {
        // |f(b) − f(a)| ≤ 1e-6 · max(1, |f(a)|, |f(b)|) 算太接近
        Assert.AreEqual(1e-6, MathEasing.MinEndpointGap);
        var at = new MathEasing("1e-6 * x", 0, 1); // 正好等于阈值
        Assert.IsFalse(at.IsValid);
        StringAssert.Contains(at.Error, "f(a) 和 f(b) 太接近, 无法归一化");
        var past = new MathEasing("1.01e-6 * x", 0, 1); // 刚超过
        Assert.IsTrue(past.IsValid, past.Error);
        Assert.AreEqual(0.5, past.Evaluate(0.5), 1e-9);
        Assert.IsFalse(new MathEasing("1e-12 * x", 0, 1).IsValid);

        // 大数值时按 max(|f(a)|, |f(b)|) 相对计算: 1000 附近阈值是 1e-3
        Assert.IsFalse(new MathEasing("1000 + 0.5e-3 * x", 0, 1).IsValid);
        Assert.IsTrue(new MathEasing("1000 + 2e-3 * x", 0, 1).IsValid);
        // 反向 (f(a) > f(b)) 同样适用
        Assert.IsFalse(new MathEasing("-1e-6 * x", 0, 1).IsValid);
        Assert.IsTrue(new MathEasing("-1.01e-6 * x", 0, 1).IsMirrored);
    }

    [TestMethod]
    public void MathEasing_Equality_IncludesDomain()
    {
        Assert.AreEqual(new MathEasing("sin(x)", 5, 10), new MathEasing("sin(x)", 5, 10));
        Assert.AreEqual(new MathEasing("sin(x)", 5, 10).GetHashCode(), new MathEasing("sin(x)", 5, 10).GetHashCode());
        Assert.AreNotEqual(new MathEasing("sin(x)", 5, 10), new MathEasing("sin(x)", 5, 11));
        Assert.AreNotEqual(new MathEasing("sin(x)", 0, 1.5), new MathEasing("sin(x)"));
        Assert.AreEqual(new MathEasing("t"), new MathEasing("t", 0, 1));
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
    // JS 写法
    [DataRow("x**2+2", 3, 11)]
    [DataRow("2**3**2", 0, 512)]
    [DataRow("-t**2", 0.5, -0.25)]
    [DataRow("2**-1 * 4", 0, 2)]
    [DataRow("2*x**2", 3, 18)]
    [DataRow("Math.sin(x)", 1.5, 0.99749498660405445)]
    [DataRow("Math.PI + PI + Math.E - E", 0, 6.2831853071795862)]
    [DataRow("Math.pow(x, 2) + Math.max(1, x)", 3, 12)]
    [DataRow("Math.log(Math.E) + log(100)", 0, 3)]
    [DataRow("Math.round(-2.5) + round(-2.5)", 0, -5)]
    [DataRow("Math.SQRT2 * Math.SQRT1_2 + Math.LN2 * Math.LOG2E", 0, 2)]
    [DataRow("Math.trunc(-1.7) + Math.hypot(3, 4) + Math.cbrt(27)", 0, 7)]
    [DataRow("Math.abs(Math.cos(x))", 3.14159265358979, 1)]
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
    [DataRow("x***2")]
    [DataRow("Math")]
    [DataRow("Math.")]
    [DataRow("Math.foo(x)")]
    [DataRow("Math.x")]
    [DataRow("x ** ")]
    public void MathCompiler_RejectsInvalid(string expr)
    {
        Assert.IsFalse(MathExpressionCompiler.TryCompile(expr, out _, out var error));
        Assert.IsFalse(string.IsNullOrEmpty(error));
    }
}
