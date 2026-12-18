using System.Diagnostics;
using Axphi.Core.Animation;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Expressions.Tests;

/// <summary>死循环保护: 超时的表达式停用 (取退路值), 重新挂接不解除, 改了文本才重新运行。</summary>
[TestClass]
public sealed class ExpressionTimeoutTests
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

    private static Keyframe<double> Kf(double ms, double value, string? expr = null) =>
        new(TimeRef.Ms(ms), value, Easing.Linear) { ValueExpression = expr };

    private static double Timed(Func<double> f, out long elapsedMs)
    {
        var sw = Stopwatch.StartNew();
        double v = f();
        elapsedMs = sw.ElapsedMilliseconds;
        return v;
    }

    [TestMethod]
    public void PropertyExpression_InfiniteLoop_StoppedDisabledUntilEdited()
    {
        var (chart, a, _, rt) = Create();
        var rot = a.Properties.Rotation;
        rot.InitialValue = 7;
        rot.ExpressionText = "while (true) {}";
        rot.ExpressionEnabled = true;
        rt.Bind(chart);

        double v = Timed(() => rot.Evaluate(0, chart.Rulers), out long ms);
        Assert.AreEqual(7, v, "取退路值 (原值)");
        Assert.IsLessThan(1000L, ms, $"很快停下 ({ms} ms)");
        Assert.AreEqual(ExpressionRuntime.TimeoutError, rt.ErrorOf(rot));
        Assert.AreEqual("表达式执行超时 (可能是死循环), 已停用, 修改后重新启用", rt.ErrorOf(rot));

        // 已停用: 不再运行 (立即返回), 重新挂接 (谱面的其他修改) 也不解除, 错误一挂上就有
        v = Timed(() => rot.Evaluate(100, chart.Rulers), out ms);
        Assert.AreEqual(7, v);
        Assert.IsLessThan(20L, ms, $"停用后不再运行 ({ms} ms)");
        chart.Lines[1].Name = "B2";
        rt.Bind(chart);
        Assert.AreEqual(ExpressionRuntime.TimeoutError, rt.ErrorOf(rot));
        Assert.IsTrue(rt.Errors.Any(e => e.Message == ExpressionRuntime.TimeoutError));
        v = Timed(() => rot.Evaluate(0, chart.Rulers), out ms);
        Assert.AreEqual(7, v);
        Assert.IsLessThan(20L, ms);

        // 改了文本: 重新运行
        rot.ExpressionText = "value + 1";
        rt.Bind(chart);
        Assert.AreEqual(8, rot.Evaluate(0, chart.Rulers));
        Assert.IsNull(rt.ErrorOf(rot));

        // 改回死循环: 又超时 (停用记录还在, 立即取退路值)
        rot.ExpressionText = "while (true) {}";
        rt.Bind(chart);
        Assert.AreEqual(7, rot.Evaluate(0, chart.Rulers));
        Assert.AreEqual(ExpressionRuntime.TimeoutError, rt.ErrorOf(rot));
    }

    [TestMethod]
    public void TryCatch_CannotSwallowTheTimeout()
    {
        var (chart, a, _, rt) = Create();
        var rot = a.Properties.Rotation;
        rot.ExpressionText = "for (;;) { try { var x = 1; } catch (e) { } }";
        rot.ExpressionEnabled = true;
        rt.Bind(chart);
        Assert.AreEqual(0, Timed(() => rot.Evaluate(0, chart.Rulers), out long ms));
        Assert.IsLessThan(1000L, ms);
        Assert.AreEqual(ExpressionRuntime.TimeoutError, rt.ErrorOf(rot));
    }

    [TestMethod]
    public void KeyframeExpression_InfiniteLoop_StoppedDisabledUntilEdited()
    {
        var (chart, a, _, rt) = Create();
        var rot = a.Properties.Rotation;
        rot.SetAll([Kf(0, 3, "while (true) {}"), Kf(1000, 3)]);
        rt.Bind(chart);

        double v = Timed(() => rot.Evaluate(0, chart.Rulers), out long ms);
        Assert.AreEqual(3, v, "取值槽存的常量");
        Assert.IsLessThan(1000L, ms);
        var k0 = rot.Keyframes[0];
        Assert.AreEqual(ExpressionRuntime.TimeoutError, rt.KeyframeErrorOf(rot, k0, false));

        // 重新挂接 (例如挪动了关键帧, 关键帧是新对象) 不解除: 挂上就带着错误, 求值立即返回
        var moved = k0 with { Time = TimeRef.Ms(10) };
        rot.Replace(k0, moved);
        rt.Bind(chart);
        Assert.AreEqual(ExpressionRuntime.TimeoutError, rt.KeyframeErrorOf(rot, moved, false));
        v = Timed(() => rot.Evaluate(500, chart.Rulers), out ms);
        Assert.AreEqual(3, v);
        Assert.IsLessThan(20L, ms);

        // 改了表达式: 重新运行
        var edited = moved.WithExpression(false, "value * 2");
        rot.Replace(moved, edited);
        rt.Bind(chart);
        Assert.AreEqual(6, rot.Evaluate(10, chart.Rulers));
        Assert.IsNull(rt.KeyframeErrorOf(rot, edited, false));
    }

    [TestMethod]
    public void Nested_DisablesTheLoopingOne_NotTheCaller()
    {
        var (chart, a, b, rt) = Create();
        b.Properties.Rotation.ExpressionText = "while (true) {}";
        b.Properties.Rotation.ExpressionEnabled = true;
        a.Properties.Rotation.ExpressionText = "line('B').rotation + 1";
        a.Properties.Rotation.ExpressionEnabled = true;
        rt.Bind(chart);

        double v = Timed(() => a.Properties.Rotation.Evaluate(0, chart.Rulers), out long ms);
        Assert.IsLessThan(1000L, ms);
        Assert.AreEqual(0, v, "这一次 A 也算不出来, 取原值");
        Assert.AreNotEqual(ExpressionRuntime.TimeoutError, rt.ErrorOf(a.Properties.Rotation), "A 没有被停用");
        // 下一次: B 已停用 (取原值 0), A 照常运行
        Assert.AreEqual(1, a.Properties.Rotation.Evaluate(0, chart.Rulers));
        Assert.IsNull(rt.ErrorOf(a.Properties.Rotation));
        b.Properties.Rotation.Evaluate(0, chart.Rulers);
        Assert.AreEqual(ExpressionRuntime.TimeoutError, rt.ErrorOf(b.Properties.Rotation));
    }

    [TestMethod]
    public void NormalHeavyExpression_NotStopped()
    {
        var (chart, a, _, rt) = Create();
        var rot = a.Properties.Rotation;
        rot.ExpressionText = "var s = 0; for (var i = 0; i < 20000; i++) s += i % 3; return s;";
        rot.ExpressionEnabled = true;
        rt.Bind(chart);
        Assert.AreEqual(19999, rot.Evaluate(0, chart.Rulers));
        Assert.IsNull(rt.ErrorOf(rot));
    }
}
