using Axphi.Core.Timing;

namespace Axphi.Core.Tests.Timing;

/// <summary>
/// 落点规则 (<see cref="TimePlacement"/>): 放到显示尺的刻度上 (母尺是最小单位, 1/32 拍)、BPM 为 0 的冻结里用整毫秒、
/// 冻结结束点是一个单独的刻度、吸附的网格候选、按刻度步进、等量平移、Hold 的最短长度、拖动 BPM 关键帧不会拖丢。
/// 120 BPM: 一拍 500 ms, 最小单位 15.625 ms。
/// </summary>
[TestClass]
public sealed class TimePlacementTests
{
    private static RulerGraph NewGraph(double bpm = 120) => new(new TempoMap(bpm));

    /// <summary>120 BPM; 第 12 拍 (6000 ms) 变成 0, T0 的 <paramref name="resumeMs"/> 处 150 结束冻结。</summary>
    private static RulerGraph Frozen(double resumeMs)
    {
        var g = NewGraph();
        g.Tempo.AddKeyframe(new TempoKeyframe(TimeRef.Beat(12), 0));
        g.Tempo.AddKeyframe(new TempoKeyframe(TimeRef.Ms(resumeMs), 150));
        return g;
    }

    private static DisplayRulerMap Display(RulerGraph g) => DisplayRulerMap.Build(g);

    [TestMethod]
    public void Place_OnMotherUnits_DirectionLimitsTheSide()
    {
        var map = Display(NewGraph());
        Assert.AreEqual(TimeRef.Beat(6.0 / 32), TimePlacement.Place(100, map), "100 ms = 6.4 个单位");
        Assert.AreEqual(TimeRef.Beat(7.0 / 32), TimePlacement.Place(100, map, +1));
        Assert.AreEqual(TimeRef.Beat(6.0 / 32), TimePlacement.Place(100, map, -1));
        Assert.AreEqual(93.75, TimePlacement.PlaceMs(100, map), 1e-9);
        Assert.AreEqual(100, TimePlacement.PlaceMs(100.4, map, free: true), "自由游标: 整毫秒");
    }

    [TestMethod]
    public void Place_InsideADerivedRuler_UsesItsTicks()
    {
        var g = NewGraph();
        var tri = new Ruler { Id = g.NextFreeId(), Start = TimeRef.Beat(4), End = TimeRef.Beat(8), DivisionsPerBeat = 3, Beats = 4 };
        g.Add(tri);
        Assert.AreEqual(new TimeRef(tri.Id, 1), TimePlacement.Place(2000 + 150, Display(g)), "母尺的单位被三连音尺盖住");
    }

    [TestMethod]
    public void Freeze_BeatAt_Free_IsFrozen()
    {
        var g = Frozen(9000);
        Assert.AreEqual(6, TimePlacement.BeatAt(3000, g), 1e-9);
        Assert.IsTrue(double.IsNaN(TimePlacement.BeatAt(7000, g)), "冻结里拍子分不出时刻");
        Assert.IsTrue(TimePlacement.IsFrozen(7000, g));
        Assert.IsFalse(TimePlacement.IsFrozen(3000, g));
        Assert.AreEqual(TimeRef.Ms(7000), TimePlacement.Free(7000, g));
        Assert.AreEqual(TimeRef.Beat(6), TimePlacement.Free(3000, g));
    }

    [TestMethod]
    public void Freeze_PlacesOnWholeMs_FreezeEndIsATick()
    {
        var g = Frozen(9000.4);
        var map = Display(g);
        var end = TimeRef.Ms(9000.4);
        Assert.AreEqual(TimeRef.Ms(8000), TimePlacement.Place(8000.2, map), "冻结中间是整毫秒");
        Assert.AreEqual(end, TimePlacement.Place(9000.3, map), "冻结里: 比取整更近");
        Assert.AreEqual(end, TimePlacement.Place(9000.45, map), "冻结刚结束: 比下一个最小单位近");
        Assert.AreEqual(TimeRef.Ms(9000), TimePlacement.Place(9000.3, map, -1), "向前取: 结束点在后面, 不取");
        CollectionAssert.AreEqual(new[] { 9000.4 }, TimePlacement.FreezeEnds(9010, map, 20).ToArray());
        Assert.IsEmpty(TimePlacement.FreezeEnds(9100, map, 20).ToList());
    }

    [TestMethod]
    public void SnapCandidates_GridTicks_FrozenMs_FreezeEnd()
    {
        var g = Frozen(9000.4);
        var map = Display(g);
        // 冻结之后: 前后的拍线 (1/4 拍), 冻结结束点
        var after = TimePlacement.SnapCandidates(9030, map, 4, 50).ToList();
        Assert.IsTrue(after.Any(c => c.Time == TimeRef.Ms(9000.4)));
        Assert.IsTrue(after.All(c => c.Time.Ruler != RulerId.Beat || Math.Abs(c.Time.Local * 4 - Math.Round(c.Time.Local * 4)) < 1e-9));
        // 冻结里: 毫秒尺启用吸附时吸到整毫秒 (默认不吸附)
        Assert.IsFalse(TimePlacement.SnapCandidates(7000.3, map, 4, 50).Any(c => c.Time == TimeRef.Ms(7000)));
        g.Replace(g.Find(RulerId.Time)! with { SnapEnabled = true });
        Assert.IsTrue(TimePlacement.SnapCandidates(7000.3, Display(g), 4, 50).Any(c => c.Time == TimeRef.Ms(7000)));
        // 母尺不吸附时没有拍线和冻结结束点
        g.Replace(g.Find(RulerId.Beat)! with { SnapEnabled = false });
        Assert.IsFalse(TimePlacement.SnapCandidates(9030, Display(g), 4, 50).Any());
    }

    [TestMethod]
    public void Step_MovesByDisplayTicks_FirstStepLandsOnATick()
    {
        var map = Display(NewGraph());
        Assert.AreEqual(375, TimePlacement.Step(0, 3, map, 4), 1e-9);
        Assert.AreEqual(125, TimePlacement.Step(100, 1, map, 4), 1e-9, "不在刻度上: 先落到后一个刻度");
        Assert.AreEqual(0, TimePlacement.Step(100, -1, map, 4), 1e-9);
        Assert.AreEqual(250, TimePlacement.Step(250, 0, map, 4), 1e-9);
    }

    [TestMethod]
    public void Shift_ByBeatsOnB0_ByMsOnT0_Normalize()
    {
        var g = NewGraph();
        g.Tempo.AddKeyframe(new TempoKeyframe(TimeRef.Beat(4), 60));
        var from = TimeRef.Beat(1);
        var to = TimeRef.Beat(2);
        Assert.AreEqual(TimeRef.Beat(6), TimePlacement.Shift(TimeRef.Beat(5), from, to, g), "按拍差");
        Assert.AreEqual(TimeRef.Ms(600), TimePlacement.Shift(TimeRef.Ms(100), from, to, g), "按毫秒差 (一拍 500 ms)");
        Assert.AreEqual(4.25, TimePlacement.Normalize(4.2500000001));
        Assert.AreEqual(1.0 / 3, TimePlacement.Normalize(0.33333333334), 0);
    }

    [TestMethod]
    public void HoldEnd_AtLeastOneDivision()
    {
        var g = NewGraph();
        Assert.AreEqual(TimeRef.Beat(2.25), TimePlacement.MinimumHoldEnd(TimeRef.Beat(2), g, 4));
        Assert.AreEqual(TimeRef.Beat(2.25), TimePlacement.ClampHoldEnd(TimeRef.Beat(2), TimeRef.Beat(1), g, 4));
        Assert.AreEqual(TimeRef.Beat(2.25), TimePlacement.ClampHoldEnd(TimeRef.Beat(2), TimeRef.Beat(2), g, 4), "一样长也不行");
        Assert.AreEqual(TimeRef.Beat(3), TimePlacement.ClampHoldEnd(TimeRef.Beat(2), TimeRef.Beat(3), g, 4));
    }

    [TestMethod]
    public void KeepTempoKeyframesReachable_UnreachableBeatMovesToMs()
    {
        // 120 → 第 12 拍 0 → 9000 ms 处 150: 把 150 拖到第 14 拍上, 冻结就不会结束了, 第 14 拍到不了
        var g = Frozen(9000);
        var resume = g.Tempo.Keyframes.Single(k => k.Bpm == 150);
        var targets = new[] { TimeRef.Beat(14) };
        TimePlacement.KeepTempoKeyframesReachable(g.Tempo, [resume], targets, [9000], g);
        Assert.AreEqual(TimeRef.Ms(9800), targets[0], "按算出目标的那一份 (150 在 9000 ms): 第 14 拍在 9800 ms");

        // 到得了的不动
        targets[0] = TimeRef.Beat(10);
        TimePlacement.KeepTempoKeyframesReachable(g.Tempo, [resume], targets, [9000], g);
        Assert.AreEqual(TimeRef.Beat(10), targets[0]);
    }
}
