using Axphi.Core.Animation;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests.Timing;

/// <summary>
/// BPM 为 0 的冻结: 冻结区间 (<see cref="TempoMap.Freezes"/>)、能到达的最大拍、BPM 曲线的终点是 0、
/// 定格 120 → 0 → 150 (150 在 T0 上结束冻结, 拍子从冻结的那一拍接着走)。
/// </summary>
[TestClass]
public sealed class TempoFreezeTests
{
    [TestMethod]
    public void NoFreeze_MaxReachableBeatIsInfinite()
    {
        var map = new TempoMap(120);
        map.AddKeyframe(new TempoKeyframe(TimeRef.Beat(4), 180));
        Assert.IsEmpty(map.Freezes);
        Assert.IsTrue(double.IsPositiveInfinity(map.MaxReachableBeat));
        Assert.IsNull(map.FreezeAt(5000));
    }

    [TestMethod]
    public void HoldToZero_EndlessFreeze_BeatsBeforeStayFinite()
    {
        var map = new TempoMap(120);
        map.AddKeyframe(new TempoKeyframe(TimeRef.Beat(4), 120));
        map.AddKeyframe(new TempoKeyframe(TimeRef.Beat(12), 0));

        var f = map.Freezes.Single();
        Assert.AreEqual(6000, f.StartMs, 1e-9);
        Assert.IsTrue(f.IsEndless);
        Assert.AreEqual(12, f.Beat);
        Assert.AreEqual(12, map.MaxReachableBeat);
        // 冻结之前 (包括第一个关键帧之前) 的拍照常换算
        Assert.AreEqual(0, map.BeatToMs(0));
        Assert.AreEqual(1000, map.BeatToMs(2), 1e-9);
        Assert.AreEqual(6000, map.BeatToMs(12), 1e-9, "冻结的那一拍取冻结起点");
        Assert.IsTrue(double.IsPositiveInfinity(map.BeatToMs(13)), "冻结之后的拍到不了");
        Assert.AreEqual(12, map.MsToBeat(60000), 1e-9);
        Assert.AreEqual(f, map.FreezeAt(7000));
        Assert.IsNull(map.FreezeAt(6000), "冻结的起点不算在冻结里");
    }

    [TestMethod]
    public void LinearRampToZero_IsFinite_ThenEndlessFreeze()
    {
        // 120 → 0 (线性) 积分相等: 曲线限制在 1 BPM 以上, 每一份都走得完, 不会出现 NaN / ∞
        var map = new TempoMap(120);
        map.AddKeyframe(new TempoKeyframe(TimeRef.Beat(4), 120) { Easing = Easing.Linear });
        map.AddKeyframe(new TempoKeyframe(TimeRef.Beat(12), 0));

        var ramp = map.Ramps.Single();
        Assert.IsTrue(ramp.Values.All(v => double.IsFinite(v) && v >= TempoCurve.MinStepBpm));
        Assert.IsTrue(ramp.BoundaryMs.All(double.IsFinite));
        Assert.IsTrue(map.Segments.All(s => double.IsFinite(s.Ms) && double.IsFinite(s.Beat) && double.IsFinite(s.Bpm)));
        Assert.AreEqual(ramp.EndMs, map.BeatToMs(12), 1e-6);
        for (double b = 0; b <= 12; b += 0.25)
            Assert.IsTrue(double.IsFinite(map.BeatToMs(b)), $"第 {b} 拍");

        var f = map.Freezes.Single();
        Assert.AreEqual(ramp.EndMs, f.StartMs, 1e-9);
        Assert.IsTrue(f.IsEndless);
        Assert.AreEqual(12, map.MaxReachableBeat);
    }

    [TestMethod]
    public void RampFromZero_IsNotAFreeze()
    {
        // 0 → 150 (线性): 曲线从 1 BPM 起, 拍子在走
        var map = new TempoMap(120);
        map.AddKeyframe(new TempoKeyframe(TimeRef.Beat(4), 0) { Easing = Easing.Linear });
        map.AddKeyframe(new TempoKeyframe(TimeRef.Beat(8), 150));
        Assert.IsEmpty(map.Freezes);
        Assert.IsTrue(double.IsFinite(map.BeatToMs(8)));
    }

    [TestMethod]
    public void Hold_120_0_150_FreezeEndsAtTimeKeyframe_BeatsResumeThere()
    {
        var map = new TempoMap(120);
        map.AddKeyframe(new TempoKeyframe(TimeRef.Beat(4), 120));
        map.AddKeyframe(new TempoKeyframe(TimeRef.Beat(12), 0));
        map.AddKeyframe(new TempoKeyframe(TimeRef.Ms(9000), 150));

        var f = map.Freezes.Single();
        Assert.AreEqual(6000, f.StartMs, 1e-9);
        Assert.AreEqual(9000, f.EndMs, 1e-9);
        Assert.IsFalse(f.IsEndless);
        Assert.AreEqual(12, f.Beat);
        Assert.IsTrue(double.IsPositiveInfinity(map.MaxReachableBeat));

        // 冻结里 BPM 是 0, 拍子停在 12; 9000 起 150 BPM, 从第 12 拍接着走
        Assert.AreEqual(0, map.BpmAtMs(7500));
        Assert.AreEqual(12, map.MsToBeat(8999), 1e-9);
        Assert.AreEqual(150, map.BpmAtMs(9000));
        Assert.AreEqual(12, map.MsToBeat(9000), 1e-9);
        Assert.AreEqual(9400, map.BeatToMs(13), 1e-9);
        Assert.AreEqual(6000, map.BeatToMs(12), 1e-9, "第 12 拍取冻结起点; 冻结终点只能用 T0 表示");
        Assert.AreEqual(f, map.FreezeAt(8000));
        Assert.IsNull(map.FreezeAt(9000));
    }

    [TestMethod]
    public void BeatKeyframeAfterEndlessFreeze_IsUnreachable()
    {
        // B0 上的关键帧结束不了冻结 (冻结里拍子不走): 它永远到不了, 冻结一直持续
        var map = new TempoMap(120);
        map.AddKeyframe(new TempoKeyframe(TimeRef.Beat(4), 0));
        map.AddKeyframe(new TempoKeyframe(TimeRef.Beat(8), 150));
        Assert.IsTrue(map.Freezes.Single().IsEndless);
        Assert.IsTrue(double.IsPositiveInfinity(map.BeatToMs(8)));
        Assert.AreEqual(4, map.MaxReachableBeat);
    }
}
