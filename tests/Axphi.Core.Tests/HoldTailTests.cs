using Axphi.Core.Animation;
using Axphi.Core.Model;
using Axphi.Core.Scene;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests;

/// <summary>
/// 实时模式下 Hold 的长度 (判定线的"Hold 尾部"): 不变 = 从打击开始按官谱规则 (尾部在结束时刻的积分位置上):
/// 打击前长度 = 打击到结束的线速积分 × 打击时刻的 note 速度, 按住期间剩下的部分按线的当前速度消耗; 变化 = 跟着当前流速伸缩。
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
    /// 打击到结束的线速积分 = (7/3 + 3) / 2 × 0.5 + 3 × 0.5 = 17/6。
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

    /// <summary>线速从 <paramref name="from"/> 到 3000ms 的积分 (见 <see cref="Create"/>)。</summary>
    private static double Remaining(double from) => from <= 2500
        ? (1 + 2 * (from - 1000) / 1500 + 3) / 2 * (2500 - from) / 1000 + 1.5
        : 3 * (3000 - from) / 1000;

    [TestMethod]
    public void Fixed_BeforeHit_LengthIsSpeedIntegralOverHold_HeadFollowsCurrentSpeed()
    {
        var (chart, _) = Create(SpeedMode.Realtime, HoldTailMode.Fixed);
        Assert.AreEqual(17.0 / 6, Remaining(2000), 1e-12);
        double length = Flow * 17.0 / 6; // 打击到结束的线速积分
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
    public void Fixed_WhileJudged_RemainderIsSpeedIntegralToEnd_ConsumedAtCurrentLineSpeed()
    {
        var (chart, _) = Create(SpeedMode.Realtime, HoldTailMode.Fixed);
        foreach (double ms in new[] { 2000.0, 2200, 2500, 2800, 2999 })
        {
            var st = At(chart, ms);
            Assert.IsTrue(st.Holding);
            Assert.AreEqual(0, st.Head, 1e-12);
            Assert.AreEqual(Flow * Remaining(ms), st.HoldLength, 1e-9, $"{ms}ms: 剩下 = 当前到结束的线速积分");
        }
        Assert.IsFalse(new SceneEvaluator(chart).TryEvaluateNote(0, 0, 3000, out _), "结束时刻消失");
    }

    [TestMethod]
    public void Fixed_MatchesIntegralMode_FromTheHitOn()
    {
        // 打击之后 (以及打击前的长度) 与积分模式完全一样, 只有打击前头的位置按实时公式
        var (rt, _) = Create(SpeedMode.Realtime, HoldTailMode.Fixed);
        var (it, _) = Create(SpeedMode.Integral, HoldTailMode.Fixed);
        foreach (double ms in new[] { 300.0, 1700, 2000, 2400, 2900 })
            Assert.AreEqual(At(it, ms).HoldLength, At(rt, ms).HoldLength, 1e-9, $"{ms}ms");
    }

    [TestMethod]
    public void Fixed_SpeedSpikeRightAfterHit_LooksUnchangedWhilePressed_ThenVanishes()
    {
        // 长 Hold 1000~3000ms, 线速 1, 2900ms 起爆到 200: 打击前长度 = 1.9 + 0.1 × 200 = 21.9 (远超画面),
        // 按住期间直到 2900ms 剩下的部分几乎不变 (只消耗了线速 1 的那一点), 然后 0.1 秒内消耗完
        var chart = new Chart(120);
        var line = new JudgeLine { SpeedMode = SpeedMode.Realtime, HoldTail = HoldTailMode.Fixed };
        line.Properties.Speed.SetAll([Kf(0, 1, Easing.Hold), Kf(2900, 200, Easing.Hold)]);
        chart.AddLine(line);
        line.AddNote(new Note(NoteKind.Hold, TimeRef.Ms(1000)) { HoldEnd = TimeRef.Ms(3000) });
        Assert.AreEqual(Flow * 21.9, At(chart, 500).HoldLength, 1e-9);
        Assert.AreEqual(Flow * 20.9, At(chart, 2000).HoldLength, 1e-9);
        Assert.AreEqual(Flow * 20.0, At(chart, 2900).HoldLength, 1e-9);
        Assert.AreEqual(Flow * 10.0, At(chart, 2950).HoldLength, 1e-9);
        Assert.AreEqual(Flow * 0.2, At(chart, 2999).HoldLength, 1e-9);
        Assert.IsFalse(new SceneEvaluator(chart).TryEvaluateNote(0, 0, 3000, out _));
    }

    [TestMethod]
    public void Fixed_ShortHoldWithHugeSpeedAtHit_IsLongWhileFalling_VanishesOnContact()
    {
        // 只有 20ms 的 Hold, 打击时刻线速从 1 爆到 500: 下落时长度 = 500 × 0.02 = 10 (很长), 碰到线后 20ms 就没了
        var chart = new Chart(120);
        var line = new JudgeLine { SpeedMode = SpeedMode.Realtime, HoldTail = HoldTailMode.Fixed };
        line.Properties.Speed.SetAll([Kf(0, 1, Easing.Hold), Kf(2000, 500, Easing.Hold), Kf(2020, 1, Easing.Hold)]);
        chart.AddLine(line);
        line.AddNote(new Note(NoteKind.Hold, TimeRef.Ms(2000)) { HoldEnd = TimeRef.Ms(2020) });
        var falling = At(chart, 1500);
        Assert.AreEqual(Flow * 0.5, falling.Head, 1e-9, "头按实时公式: 当前线速 × 剩余时间");
        Assert.AreEqual(Flow * 10, falling.HoldLength, 1e-9);
        Assert.AreEqual(Flow * 5, At(chart, 2010).HoldLength, 1e-9);
        Assert.IsFalse(new SceneEvaluator(chart).TryEvaluateNote(0, 0, 2020, out _));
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
        Assert.AreEqual(2 * Flow * 17.0 / 6, At(fixedChart, 500).HoldLength, 1e-9);
        Assert.AreEqual(2 * Flow * 3 * 0.5, At(fixedChart, 2500).HoldLength, 1e-9);
        var (varying, _) = Create(SpeedMode.Realtime, HoldTailMode.Varying, noteSpeed: 2);
        Assert.AreEqual(2 * Flow * 1.0, At(varying, 500).HoldLength, 1e-9);
    }

    [TestMethod]
    public void Fixed_NoteSpeedMultiplier_TakenAtHitTime()
    {
        // note 速度 1 → 4 (1000~2500ms 线性): 不变的长度只看打击时刻的 note 速度 (2000ms: 3), 打击前后都不跟着 note 速度变
        var (chart, line) = Create(SpeedMode.Realtime, HoldTailMode.Fixed);
        line.Notes[0].Properties.Speed.SetAll([Kf(1000, 1), Kf(2500, 4)]);
        Assert.AreEqual(3 * Flow * 17.0 / 6, At(chart, 500).HoldLength, 1e-9);
        Assert.AreEqual(3 * Flow * 17.0 / 6, At(chart, 1800).HoldLength, 1e-9);
        Assert.AreEqual(3 * Flow * 1.5, At(chart, 2500).HoldLength, 1e-9);
        Assert.AreEqual(3 * Flow * 0.3, At(chart, 2900).HoldLength, 1e-9);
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
    public void Fixed_BodyDirectionFollowsTheHoldItself()
    {
        // 线速 -1 定格到 1500ms 再变成 1: 打击前头在线的下方, 但身体按 Hold 自己那段时间的线速积分 (正) 朝上
        var chart = new Chart(120);
        var line = new JudgeLine { SpeedMode = SpeedMode.Realtime };
        line.Properties.Speed.SetAll([Kf(0, -1, Easing.Hold), Kf(1500, 1)]);
        chart.AddLine(line);
        line.AddNote(new Note(NoteKind.Hold, TimeRef.Ms(2000)) { HoldEnd = TimeRef.Ms(2500) });

        var st = At(chart, 500);
        Assert.AreEqual(-Flow * 1.5, st.Head, 1e-9);
        Assert.IsFalse(st.Below, "不变: 身体朝向按打击到结束的线速积分的正负");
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
        Assert.AreEqual(Flow * 17.0 / 6, frame.Notes.Single().HoldLength, 1e-4);
        var forced = new SceneEvaluator(Create(SpeedMode.Realtime, HoldTailMode.Varying).Chart) { ForceFixedHoldTails = true }.Evaluate(1500);
        Assert.AreEqual(Flow * 17.0 / 6, forced.Notes.Single().HoldLength, 1e-4, "导出用的求值器把变化按不变求");
    }
}
