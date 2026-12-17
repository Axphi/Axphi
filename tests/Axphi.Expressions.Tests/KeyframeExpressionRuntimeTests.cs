using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Scene;
using Axphi.Core.Timing;

namespace Axphi.Expressions.Tests;

/// <summary>关键帧表达式在 JavaScript 引擎里的求值: 可用的量、类型转换、错误回退、与属性表达式叠加。</summary>
[TestClass]
public sealed class KeyframeExpressionRuntimeTests
{
    private static (Chart Chart, JudgeLine A, JudgeLine B, ExpressionRuntime Rt) Create()
    {
        var chart = new Chart(120);
        var a = new JudgeLine { Name = "A" };
        var b = new JudgeLine { Name = "B" };
        chart.AddLine(a);
        chart.AddLine(b);
        return (chart, a, b, new ExpressionRuntime());
    }

    private static Keyframe<T> Kf<T>(double ms, T value, string? expr = null, Easing? easing = null) where T : struct =>
        new Keyframe<T>(TimeRef.Ms(ms), value, easing ?? Easing.Linear) { ValueExpression = expr };

    [TestMethod]
    public void Bind_AttachesOnlyWhereKeyframesHaveExpressions()
    {
        var (chart, a, b, rt) = Create();
        a.Properties.Rotation.SetAll([Kf(0, 0.0, "value + 1"), Kf(1000, 10.0)]);
        b.Properties.Rotation.SetAll([Kf(0, 0.0), Kf(1000, 10.0)]);
        rt.Bind(chart);
        Assert.IsNotNull(a.Properties.Rotation.KeyframeExpressionBinding);
        Assert.IsNull(b.Properties.Rotation.KeyframeExpressionBinding);
        Assert.AreEqual(1, rt.KeyframeExpressionCount);
        Assert.AreEqual(0, rt.BoundCount, "属性表达式另算");

        rt.Unbind(chart);
        Assert.IsNull(a.Properties.Rotation.KeyframeExpressionBinding);
    }

    [TestMethod]
    public void Variables_ValueIsSlotConstant_TimeIsCurrentTime()
    {
        var (chart, a, _, rt) = Create();
        // 0 ms: value + sec * 10 + beat; 1000 ms: 常量 100
        a.Properties.Rotation.SetAll([Kf(0, 4.0, "value + sec * 10 + beat"), Kf(1000, 100.0)]);
        rt.Bind(chart);
        var p = a.Properties.Rotation;
        // 500 ms: a = 4 + 5 + 1 = 10, b = 100, 线性 p = 0.5
        Assert.AreEqual(55, p.Evaluate(500, chart.Rulers), 1e-9);
        Assert.AreEqual(4, p.Evaluate(0, chart.Rulers), 1e-9);
        // 第一个之前: 表达式在当前时刻的值 (sec = -1, beat = -2)
        Assert.AreEqual(4 - 10 - 2, p.Evaluate(-1000, chart.Rulers), 1e-9);
    }

    [TestMethod]
    public void Vec2_AndReferencesToOtherProperties()
    {
        var (chart, a, b, rt) = Create();
        b.Properties.Rotation.InitialValue = 30;
        a.Properties.Position.SetAll([Kf(0, new Vec2(1, 2), "vec(value.x + line('B').rotation, time)"), Kf(1000, new Vec2(0, 0), "[1, 1]")]);
        rt.Bind(chart);
        var p = a.Properties.Position;
        Assert.AreEqual(new Vec2(31, 0), p.Evaluate(0, chart.Rulers));
        // 500 ms: a = (31, 500), b = (1, 1)
        Assert.AreEqual(new Vec2(16, 250.5), p.Evaluate(500, chart.Rulers));
    }

    [TestMethod]
    public void SyntaxError_FallsBackToConstant_ReportedPerSlot()
    {
        var (chart, a, _, rt) = Create();
        a.Properties.Rotation.SetAll([Kf(0, 7.0, "value +* 2"), Kf(1000, 9.0)]);
        rt.Bind(chart);
        var p = a.Properties.Rotation;
        var k = p.Keyframes[0];
        Assert.IsNotNull(rt.KeyframeErrorOf(p, k, false), "编译错误挂接时就知道");
        Assert.IsNull(rt.KeyframeErrorOf(p, k, true));
        Assert.AreEqual(7, p.Evaluate(0, chart.Rulers), 1e-12);
        Assert.AreEqual(8, p.Evaluate(500, chart.Rulers), 1e-12);
        var error = rt.Errors.Single();
        Assert.AreSame(k, error.Keyframe);
        Assert.IsFalse(error.InSlot);
    }

    [TestMethod]
    public void RuntimeAndTypeErrors_FallBackToConstant_ClearedOnSuccess()
    {
        var (chart, a, _, rt) = Create();
        a.Properties.Rotation.SetAll([Kf(0, 7.0, "time > 500 ? 'oops' : value * 2"), Kf(1000, 9.0)]);
        rt.Bind(chart);
        var p = a.Properties.Rotation;
        var k = p.Keyframes[0];
        Assert.AreEqual(7 * 2, p.EvaluateSlot(k, false, 100, chart.Rulers), 1e-12);
        Assert.IsNull(rt.KeyframeErrorOf(p, k, false));
        Assert.AreEqual(7, p.EvaluateSlot(k, false, 800, chart.Rulers), 1e-12, "类型不对: 退回存的值");
        StringAssert.Contains(rt.KeyframeErrorOf(p, k, false), "数字");
        p.EvaluateSlot(k, false, 0, chart.Rulers);
        Assert.IsNull(rt.KeyframeErrorOf(p, k, false));
    }

    [TestMethod]
    public void SelfReference_ReportsCycle()
    {
        var (chart, a, _, rt) = Create();
        a.Properties.Rotation.SetAll([Kf(0, 1.0, "thisLine.rotation + 1")]);
        rt.Bind(chart);
        var p = a.Properties.Rotation;
        p.Evaluate(0, chart.Rulers);
        StringAssert.Contains(rt.KeyframeErrorOf(p, p.Keyframes[0], false), "循环");
    }

    [TestMethod]
    public void PropertyExpression_AppliesOnTopOfKeyframeExpressionResult()
    {
        var (chart, a, _, rt) = Create();
        var p = a.Properties.Rotation;
        p.SetAll([Kf(0, 1.0, "value * 10")]);
        p.ExpressionText = "value + 0.5";
        p.ExpressionEnabled = true;
        rt.Bind(chart);
        Assert.AreEqual(10.5, p.Evaluate(0, chart.Rulers), 1e-12);
        Assert.AreEqual(10, p.EvaluateKeyframes(0, chart.Rulers), 1e-12);
    }

    [TestMethod]
    public void LegalModeLineScale_ExpressionResultSnappedToSign()
    {
        var (chart, a, _, rt) = Create();
        a.Properties.Scale.SetAll([Kf(0, Vec2.One, "vec(-0.3, 2)", Easing.Hold)]);
        rt.Bind(chart);
        Assert.AreEqual(new Vec2(-0.3, 2), a.Properties.Scale.Evaluate(0, chart.Rulers));
        var frame = new SceneEvaluator(chart).Evaluate(0);
        var w = frame.Lines[0].World;
        // 合法模式: 按正负号取 ±1 → X 翻转, Y 不缩放
        Assert.AreEqual(-1, w.M11, 1e-9);
        Assert.AreEqual(1, w.M22, 1e-9);
    }

    [TestMethod]
    public void SpeedIntegral_UsesKeyframeExpressions()
    {
        var (chart, a, _, rt) = Create();
        var speed = a.Properties.Speed;
        speed.SetAll([Kf(0, 1.0, "value + sec"), Kf(2000, 1.0)]);
        rt.Bind(chart);
        var s = new SpeedIntegrator(speed);
        // v(t) = (1 + t)(1 − t/2) + 1·t/2 (t 为秒) = 1 + t − t²/2, 在 [0, 2] 上 ∫ = 2 + 2 − 8/6
        double expected = 2 + 2 - 8.0 / 6;
        Assert.AreEqual(expected, s.Distance(0, 2000, chart.Rulers), 1e-4);
    }
}
