using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Scene;
using Axphi.Core.Timing;

namespace Axphi.Expressions.Tests;

[TestClass]
public sealed class ExpressionRuntimeTests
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

    private static void SetExpr<T>(AnimatedProperty<T> p, string code) where T : struct
    {
        p.ExpressionText = code;
        p.ExpressionEnabled = true;
    }

    [TestMethod]
    public void Expression_UsesValueAndTime()
    {
        var (chart, a, _, rt) = Create();
        a.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Ms(0), 0));
        a.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Ms(1000), 100));
        SetExpr(a.Properties.Rotation, "value + sec * 10 + beat");
        rt.Bind(chart);

        Assert.AreEqual(1, rt.BoundCount);
        // 500ms: 原值 50, sec 0.5, beat 1 (120 BPM)
        Assert.AreEqual(50 + 5 + 1, a.Properties.Rotation.Evaluate(500, chart.Rulers), 1e-9);
        Assert.AreEqual(50, a.Properties.Rotation.EvaluateKeyframes(500, chart.Rulers), 1e-9);
    }

    [TestMethod]
    public void Vec2_ObjectArrayAndHelpers()
    {
        var (chart, a, b, rt) = Create();
        a.Properties.Position.InitialValue = new Vec2(1, 2);
        SetExpr(a.Properties.Position, "add(value, vec(10, 20))");
        SetExpr(b.Properties.Position, "[time / 1000, -1]");
        rt.Bind(chart);
        Assert.AreEqual(new Vec2(11, 22), a.Properties.Position.Evaluate(0, chart.Rulers));
        Assert.AreEqual(new Vec2(2, -1), b.Properties.Position.Evaluate(2000, chart.Rulers));
    }

    [TestMethod]
    public void StatementBlock_WithReturn()
    {
        var (chart, a, _, rt) = Create();
        SetExpr(a.Properties.Opacity, "var x = time / 1000;\nif (x > 1) return 0;\nreturn 1;");
        rt.Bind(chart);
        Assert.AreEqual(1, a.Properties.Opacity.Evaluate(500, chart.Rulers));
        Assert.AreEqual(0, a.Properties.Opacity.Evaluate(1500, chart.Rulers));
    }

    [TestMethod]
    public void ReferencesOtherLines_Parent_AndAt()
    {
        var (chart, a, b, rt) = Create();
        b.ParentId = a.Id;
        a.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Ms(0), 0));
        a.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Ms(1000), 90));
        SetExpr(b.Properties.Rotation, "-parent.rotation + line('A').at('rotation', time - 500)");
        SetExpr(b.Properties.Opacity, "line(\"不存在\") === null ? 0.25 : 1");
        rt.Bind(chart);
        // 1000ms: -90 + A(500ms)=45
        Assert.AreEqual(-45, b.Properties.Rotation.Evaluate(1000, chart.Rulers), 1e-9);
        Assert.AreEqual(0.25, b.Properties.Opacity.Evaluate(0, chart.Rulers));
    }

    [TestMethod]
    public void SyntaxError_KeepsKeyframedValue_AndIsReported()
    {
        var (chart, a, _, rt) = Create();
        a.Properties.Rotation.InitialValue = 7;
        SetExpr(a.Properties.Rotation, "value +* 2");
        rt.Bind(chart);
        Assert.AreEqual(7, a.Properties.Rotation.Evaluate(0, chart.Rulers));
        Assert.IsNull(a.Properties.Rotation.ExpressionBinding);
        Assert.HasCount(1, rt.Errors);
        Assert.IsNotNull(rt.ErrorOf(a.Properties.Rotation));
    }

    [TestMethod]
    public void WrongResultType_IsRuntimeError_ThenClearedWhenFixed()
    {
        var (chart, a, _, rt) = Create();
        a.Properties.Rotation.InitialValue = 3;
        SetExpr(a.Properties.Rotation, "time > 100 ? 'oops' : 5");
        rt.Bind(chart);
        Assert.AreEqual(5, a.Properties.Rotation.Evaluate(0, chart.Rulers));
        Assert.IsNull(rt.ErrorOf(a.Properties.Rotation));
        Assert.AreEqual(3, a.Properties.Rotation.Evaluate(200, chart.Rulers));
        StringAssert.Contains(rt.ErrorOf(a.Properties.Rotation), "数字");
    }

    [TestMethod]
    public void CyclicReference_DoesNotOverflow()
    {
        var (chart, a, b, rt) = Create();
        SetExpr(a.Properties.Rotation, "line('B').rotation + 1");
        SetExpr(b.Properties.Rotation, "line('A').rotation + 1");
        rt.Bind(chart);
        double v = a.Properties.Rotation.Evaluate(0, chart.Rulers);
        Assert.IsTrue(double.IsFinite(v));
        StringAssert.Contains(rt.ErrorOf(a.Properties.Rotation), "循环");
    }

    [TestMethod]
    public void DisabledExpression_IsNotBound()
    {
        var (chart, a, _, rt) = Create();
        a.Properties.Rotation.ExpressionText = "123";
        rt.Bind(chart);
        Assert.AreEqual(0, rt.BoundCount);
        Assert.AreEqual(0, a.Properties.Rotation.Evaluate(0, chart.Rulers));
        a.Properties.Rotation.ExpressionEnabled = true;
        rt.Bind(chart);
        Assert.AreEqual(123, a.Properties.Rotation.Evaluate(0, chart.Rulers));
    }

    [TestMethod]
    public void NoteKindAndFake()
    {
        var (chart, a, _, rt) = Create();
        var n = new Note(NoteKind.Tap, TimeRef.Beat(4));
        a.AddNote(n);
        SetExpr(n.Properties.Kind, "time < 1000 ? 'flick' : value");
        SetExpr(n.Properties.IsFake, "thisLine.name === 'A'");
        rt.Bind(chart);
        Assert.AreEqual(NoteKind.Flick, n.Properties.Kind.Evaluate(0, chart.Rulers));
        Assert.AreEqual(NoteKind.Tap, n.Properties.Kind.Evaluate(1500, chart.Rulers));
        Assert.IsTrue(n.Properties.IsFake.Evaluate(0, chart.Rulers));
    }

    [TestMethod]
    public void SpeedExpression_IsIntegratedNumerically()
    {
        var (chart, a, _, rt) = Create();
        var integrator = new SpeedIntegrator(a.Properties.Speed);
        SetExpr(a.Properties.Speed, "2");
        rt.Bind(chart);
        Assert.AreEqual(2, integrator.Distance(0, 1000, chart.Rulers), 1e-9);

        SetExpr(a.Properties.Speed, "sec"); // ∫0..1 t dt = 0.5
        rt.Bind(chart);
        Assert.AreEqual(0.5, integrator.Distance(0, 1000, chart.Rulers), 1e-4);
        Assert.AreEqual(-0.5, integrator.Distance(1000, 0, chart.Rulers), 1e-4);
        Assert.AreEqual(-0.5, integrator.Distance(-1000, 0, chart.Rulers), 1e-4); // ∫-1..0 t dt (负时间一侧)
    }

    [TestMethod]
    public void SceneEvaluator_UsesExpressions()
    {
        var (chart, a, _, rt) = Create();
        SetExpr(a.Properties.Position, "vec(3, 0)");
        rt.Bind(chart);
        var frame = new SceneEvaluator(chart).Evaluate(0);
        Assert.AreEqual(3, frame.Lines[0].World.M31, 1e-6);
    }
}
