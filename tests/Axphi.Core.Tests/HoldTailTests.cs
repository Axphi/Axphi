using Axphi.Core.Animation;
using Axphi.Core.Model;
using Axphi.Core.Scene;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests;

/// <summary>
/// 实时模式下 Hold 的长度 (判定线的"Hold 尾部"): 不变 = 按打击时刻的流速定长, 按住时匀速缩短; 变化 = 跟着当前流速伸缩。
/// 积分模式不受这个设置影响。
/// </summary>
[TestClass]
public sealed class HoldTailTests
{
    private const double Flow = SceneMetrics.FlowPerSecond;

    private static Keyframe<double> Kf(double ms, double value, Easing? easing = null) =>
        new(TimeRef.Ms(ms), value, easing ?? Easing.Linear);

    /// <summary>
    /// 线速 1 (0~1000ms) → 线性升到 3 (2500ms); Hold 2000~3000ms。打击时刻线速 = 1 + 2 × 1000/1500 = 7/3。
    /// </summary>
    private static (Chart Chart, JudgeLine Line) Create(SpeedMode mode, HoldTailMode tail, double noteSpeed = 1)
    {
        var chart = new Chart(120);
        var line = new JudgeLine { Name = "L", SpeedMode = mode, HoldTail = tail };
        line.Properties.Speed.SetAll([Kf(0, 1), Kf(1000, 1), Kf(2500, 3)]);
        chart.AddLine(line);
        var hold = new Note(NoteKind.Hold, TimeRef.Ms(2000)) { HoldEnd = TimeRef.Ms(3000) };
        hold.Properties.Speed.InitialValue = noteSpeed;
        line.AddNote(hold);
        return (chart, line);
    }

    private static NoteState At(Chart chart, double ms)
    {
        Assert.IsTrue(new SceneEvaluator(chart).TryEvaluateNote(0, 0, ms, out var st), $"{ms}ms 时 Hold 应该在");
        return st;
    }

    [TestMethod]
    public void NewLine_DefaultsToFixed()
    {
        var line = new JudgeLine();
        Assert.AreEqual(SpeedMode.Integral, line.SpeedMode, "新判定线默认积分模式");
        Assert.AreEqual(HoldTailMode.Fixed, line.HoldTail);
        line.SpeedMode = SpeedMode.Realtime;
        Assert.IsFalse(line.HasVaryingHoldTails);
        line.HoldTail = HoldTailMode.Varying;
        Assert.IsTrue(line.HasVaryingHoldTails);
        line.SpeedMode = SpeedMode.Integral;
        Assert.IsFalse(line.HasVaryingHoldTails, "积分模式下设置不起作用");
    }

    [TestMethod]
    public void Fixed_BeforeHit_LengthUsesSpeedAtHitTime_HeadFollowsCurrentSpeed()
    {
        var (chart, _) = Create(SpeedMode.Realtime, HoldTailMode.Fixed);
        double length = Flow * 7.0 / 3 * 1.0; // 打击时刻线速 × 1 秒
        foreach (var (ms, speedNow) in new[] { (0.0, 1.0), (500, 1), (1500, 5.0 / 3), (1900, 1 + 2 * 900 / 1500.0) })
        {
            var st = At(chart, ms);
            Assert.AreEqual(length, st.HoldLength, 1e-9, $"{ms}ms: 打击前长度不随流速变化");
            Assert.AreEqual(Flow * speedNow * (2000 - ms) / 1000, st.Head, 1e-9, $"{ms}ms: 头的位置仍是 当前线速 × 剩余时间");
            Assert.AreEqual(st.Head + length, st.Tail, 1e-9);
            Assert.IsFalse(st.Holding);
        }
    }

    [TestMethod]
    public void Fixed_WhileJudged_ShrinksAtConstantRate_IgnoringSpeedChange()
    {
        var (chart, _) = Create(SpeedMode.Realtime, HoldTailMode.Fixed);
        double rate = Flow * 7.0 / 3 / 1000; // 每毫秒缩短多少
        foreach (double ms in new[] { 2000.0, 2200, 2500, 2800, 2999 })
        {
            var st = At(chart, ms);
            Assert.IsTrue(st.Holding);
            Assert.AreEqual(0, st.Head, 1e-12);
            Assert.AreEqual(rate * (3000 - ms), st.HoldLength, 1e-9, $"{ms}ms: 匀速缩短, 结束时正好缩完");
        }
    }

    [TestMethod]
    public void Varying_LengthFollowsCurrentSpeed_BeforeAndWhileJudged()
    {
        var (chart, _) = Create(SpeedMode.Realtime, HoldTailMode.Varying);
        Assert.AreEqual(Flow * 1 * 1.0, At(chart, 500).HoldLength, 1e-9);
        Assert.AreEqual(Flow * 5.0 / 3 * 1.0, At(chart, 1500).HoldLength, 1e-9);
        Assert.AreEqual(Flow * 3 * 0.5, At(chart, 2500).HoldLength, 1e-9, "按住期间 = 当前线速 × 剩余时间");
        Assert.AreEqual(Flow * 3 * 0.2, At(chart, 2800).HoldLength, 1e-9);
    }

    [TestMethod]
    public void NoteSpeedMultiplier_IsPartOfTheLength()
    {
        var (fixedChart, _) = Create(SpeedMode.Realtime, HoldTailMode.Fixed, noteSpeed: 2);
        Assert.AreEqual(2 * Flow * 7.0 / 3, At(fixedChart, 500).HoldLength, 1e-9);
        Assert.AreEqual(2 * Flow * 7.0 / 3 * 0.5, At(fixedChart, 2500).HoldLength, 1e-9);
        var (varying, _) = Create(SpeedMode.Realtime, HoldTailMode.Varying, noteSpeed: 2);
        Assert.AreEqual(2 * Flow * 1.0, At(varying, 500).HoldLength, 1e-9);
    }

    [TestMethod]
    public void ConstantSpeed_BothSettingsAgree()
    {
        foreach (var tail in new[] { HoldTailMode.Fixed, HoldTailMode.Varying })
        {
            var (chart, line) = Create(SpeedMode.Realtime, tail);
            line.Properties.Speed.SetAll([]);
            line.Properties.Speed.InitialValue = 1.5;
            Assert.AreEqual(Flow * 1.5, At(chart, 500).HoldLength, 1e-9, tail.ToString());
            Assert.AreEqual(Flow * 1.5 * 0.25, At(chart, 2750).HoldLength, 1e-9, tail.ToString());
        }
    }

    [TestMethod]
    public void IntegralMode_IgnoresTheSetting()
    {
        var (a, _) = Create(SpeedMode.Integral, HoldTailMode.Fixed);
        var (b, _) = Create(SpeedMode.Integral, HoldTailMode.Varying);
        var ea = new SceneEvaluator(a);
        var eb = new SceneEvaluator(b);
        for (double ms = 0; ms < 3000; ms += 97)
        {
            Assert.IsTrue(ea.TryEvaluateNote(0, 0, ms, out var x));
            Assert.IsTrue(eb.TryEvaluateNote(0, 0, ms, out var y));
            Assert.AreEqual(x.HoldLength, y.HoldLength, 1e-12);
            Assert.AreEqual(x.Head, y.Head, 1e-12);
        }
        // 积分模式: 打击前长度 = 速度积分的差 (不变), 按住期间随线速缩短
        double len = ea.SpeedIntegral(0, 3000) - ea.SpeedIntegral(0, 2000);
        Assert.AreEqual(Flow * len, At(a, 500).HoldLength, 1e-9);
        Assert.AreEqual(Flow * (ea.SpeedIntegral(0, 3000) - ea.SpeedIntegral(0, 2500)), At(a, 2500).HoldLength, 1e-9);
    }

    [TestMethod]
    public void Fixed_BodyDirectionFollowsHitTime()
    {
        // 线速 -1 定格到 1500ms 再变成 1: 打击前头在线的下方, 但身体按打击时刻 (线速 1) 朝上
        var chart = new Chart(120);
        var line = new JudgeLine { SpeedMode = SpeedMode.Realtime };
        line.Properties.Speed.SetAll([Kf(0, -1, Easing.Hold), Kf(1500, 1)]);
        chart.AddLine(line);
        line.AddNote(new Note(NoteKind.Hold, TimeRef.Ms(2000)) { HoldEnd = TimeRef.Ms(2500) });

        var st = At(chart, 500);
        Assert.AreEqual(-Flow * 1.5, st.Head, 1e-9);
        Assert.IsFalse(st.Below, "不变: 身体朝向按打击时刻");
        Assert.AreEqual(Flow * 0.5, st.HoldLength, 1e-9);
        Assert.AreEqual(st.Head + Flow * 0.5, st.Tail, 1e-9);

        line.HoldTail = HoldTailMode.Varying;
        var v = At(chart, 500);
        Assert.IsTrue(v.Below, "变化: 跟着当前流速朝下");
        Assert.AreEqual(Flow * 0.5, v.HoldLength, 1e-9);
    }

    [TestMethod]
    public void FrameVisuals_UseTheSameLength()
    {
        var (chart, _) = Create(SpeedMode.Realtime, HoldTailMode.Fixed);
        var frame = new SceneEvaluator(chart).Evaluate(1500);
        Assert.AreEqual(Flow * 7.0 / 3, frame.Notes.Single().HoldLength, 1e-4);
        var forced = new SceneEvaluator(Create(SpeedMode.Realtime, HoldTailMode.Varying).Chart) { ForceFixedHoldTails = true }.Evaluate(1500);
        Assert.AreEqual(Flow * 7.0 / 3, forced.Notes.Single().HoldLength, 1e-4, "导出用的求值器把变化按不变求");
    }
}
