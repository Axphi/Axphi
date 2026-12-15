using Axphi.Core.Timing;

namespace Axphi.Core.Tests.Timing;

[TestClass]
public sealed class TempoMapTests
{
    private const double Eps = 1e-9;

    [TestMethod]
    public void ConstantBpm_ConvertsBothWays()
    {
        var tempo = new TempoMap(120); // 1 拍 = 500ms
        Assert.AreEqual(1000, tempo.BeatToMs(2), Eps);
        Assert.AreEqual(2, tempo.MsToBeat(1000), Eps);
        Assert.AreEqual(-500, tempo.BeatToMs(-1), Eps);
    }

    [TestMethod]
    public void BpmChange_OnBeat()
    {
        var tempo = new TempoMap(120);
        tempo.AddKeyframe(new TempoKeyframe(TimeRef.Beat(4), 240)); // 前 4 拍 2000ms, 之后 1 拍 250ms
        Assert.AreEqual(2000, tempo.BeatToMs(4), Eps);
        Assert.AreEqual(2500, tempo.BeatToMs(6), Eps);
        Assert.AreEqual(6, tempo.MsToBeat(2500), Eps);
        Assert.AreEqual(240, tempo.BpmAtMs(2000));
        Assert.AreEqual(120, tempo.BpmAtMs(1999));
    }

    [TestMethod]
    public void KeyframeAtZero_OverridesInitialBpm()
    {
        var tempo = new TempoMap(120);
        tempo.AddKeyframe(new TempoKeyframe(TimeRef.Beat(0), 60));
        Assert.AreEqual(1000, tempo.BeatToMs(1), Eps);
        Assert.HasCount(1, tempo.Segments);
    }

    [TestMethod]
    public void Freeze_BeatInsideFreezeMapsToFreezeStart()
    {
        // 120 BPM, 5s~10s 冻结, 之后恢复 120
        var tempo = new TempoMap(120);
        tempo.AddKeyframe(new TempoKeyframe(TimeRef.Ms(5000), 0));
        tempo.AddKeyframe(new TempoKeyframe(TimeRef.Ms(10000), 120));

        Assert.AreEqual(10, tempo.MsToBeat(5000), Eps);
        Assert.AreEqual(10, tempo.MsToBeat(7000), Eps);  // 冻结期间拍子不动
        Assert.AreEqual(10, tempo.MsToBeat(10000), Eps);
        Assert.AreEqual(5000, tempo.BeatToMs(10), Eps);  // 冻结点取起点
        Assert.AreEqual(10500, tempo.BeatToMs(11), Eps); // 冻结后继续
        Assert.AreEqual(4500, tempo.BeatToMs(9), Eps);
    }

    [TestMethod]
    public void MixedDomains_MergeInTimeOrder()
    {
        // 拍 4 (=2000ms) 变 60, 然后 T0:3000 (=拍 5) 变 120
        var tempo = new TempoMap(120);
        tempo.AddKeyframe(new TempoKeyframe(TimeRef.Ms(3000), 120));
        tempo.AddKeyframe(new TempoKeyframe(TimeRef.Beat(4), 60));
        Assert.AreEqual(5, tempo.MsToBeat(3000), Eps);
        Assert.AreEqual(3500, tempo.BeatToMs(6), Eps);
    }

    [TestMethod]
    public void InfiniteFreeze_BeatsAfterAreUnreachable()
    {
        var tempo = new TempoMap(120);
        tempo.AddKeyframe(new TempoKeyframe(TimeRef.Beat(2), 0));
        tempo.AddKeyframe(new TempoKeyframe(TimeRef.Beat(4), 120)); // 永远到不了
        Assert.AreEqual(1000, tempo.BeatToMs(2), Eps);
        Assert.IsTrue(double.IsPositiveInfinity(tempo.BeatToMs(3)));
        Assert.AreEqual(2, tempo.MsToBeat(99999), Eps);
    }

    [TestMethod]
    public void RejectsNegativeBpmAndForeignRulers()
    {
        var tempo = new TempoMap();
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => tempo.AddKeyframe(new TempoKeyframe(TimeRef.Beat(1), -1)));
        Assert.ThrowsExactly<ArgumentException>(() => tempo.AddKeyframe(new TempoKeyframe(new TimeRef(new RulerId("R1"), 1), 100)));
    }

    [TestMethod]
    public void VersionIncrementsOnChange()
    {
        var tempo = new TempoMap();
        long v = tempo.Version;
        tempo.InitialBpm = 150;
        Assert.IsGreaterThan(v, tempo.Version);
    }
}
