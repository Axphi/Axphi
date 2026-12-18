using Axphi.Core.Timing;

namespace Axphi.Core.Tests.Timing;

/// <summary>尺子的纯计算: 连音尺生成、改范围、改等分数、创建尺子、名字、颜色、尺子道的排法。</summary>
[TestClass]
public sealed class RulerEditsTests
{
    private static (RulerGraph Graph, MeterMap Meters) New()
    {
        var g = new RulerGraph(new TempoMap(120));
        return (g, new MeterMap(g));
    }

    private static Ruler Add(RulerGraph g, TimeRef start, TimeRef end, int div, int beats = 1)
    {
        var r = new Ruler { Id = g.NextFreeId(), Start = start, End = end, DivisionsPerBeat = div, Beats = beats };
        g.Add(r);
        return r;
    }

    // ================= 连音 =================

    [TestMethod]
    public void BuildTuplets_GroupsBarsWithSameSignature_AndSkipsExisting()
    {
        var (g, m) = New();
        // 第 3 小节 (第 8 拍) 起 3/4
        m.SetPoints(m.With(8.0, new TimeSignature(3, 4)));
        var list = RulerEdits.BuildTuplets(g, m, 0, 4, TupletMode.PerPulse, 3);
        Assert.HasCount(2, list);
        Assert.AreEqual(TimeRef.Beat(0), list[0].Start);
        Assert.AreEqual(TimeRef.Beat(8), list[0].End);
        Assert.AreEqual(8, list[0].Beats); // 2 小节 × 4 拍
        Assert.AreEqual(3, list[0].DivisionsPerBeat);
        Assert.AreEqual("三连音 (每拍 3 等分) 第 1–2 小节", list[0].Name);
        Assert.AreEqual(TimeRef.Beat(14), list[1].End); // 2 小节 × 3 拍
        Assert.AreEqual(6, list[1].Beats);
        Assert.AreNotEqual(list[0].Id, list[1].Id);

        g.Add(list[0]);
        var again = RulerEdits.BuildTuplets(g, m, 0, 2, TupletMode.PerPulse, 3);
        Assert.IsEmpty(again, "已有完全相同的尺子时不重复生成");
        Assert.IsEmpty(RulerEdits.BuildTuplets(g, m, 0, 2, TupletMode.PerPulse, 1), "n < 2 不生成");
    }

    [TestMethod]
    public void BuildTuplets_TruncatedBar_PerPulseCoversWholePulsesOnly()
    {
        var (g, m) = New();
        // 第 2 小节 (第 4 拍起) 在第 6.5 拍被截短: 只有 2.5 拍
        m.SetPoints(m.With(6.5, new TimeSignature(4, 4)));
        var bar = m.Bar(1);
        Assert.IsTrue(bar.IsTruncated);
        Assert.AreEqual(2, RulerEdits.WholePulses(bar));
        var list = RulerEdits.BuildTuplets(g, m, 1, 2, TupletMode.PerPulse, 3);
        Assert.HasCount(1, list);
        Assert.AreEqual(TimeRef.Beat(6), list[0].End);
        Assert.AreEqual(2, list[0].Beats);
        var perBar = RulerEdits.BuildTuplets(g, m, 1, 2, TupletMode.PerBar, 3);
        Assert.AreEqual(TimeRef.Beat(6.5), perBar[0].End);
        Assert.AreEqual(1, perBar[0].Beats);

        Assert.AreEqual(4 * 3 + 2 * 3, RulerEdits.TupletSegments(m, 0, 2, TupletMode.PerPulse, 3));
        Assert.AreEqual(2 * 5, RulerEdits.TupletSegments(m, 0, 2, TupletMode.PerBar, 5));
    }

    [TestMethod]
    public void DerivedAt_ListsBeatRulersCoveringTheBeat()
    {
        var (g, _) = New();
        var a = Add(g, TimeRef.Beat(0), TimeRef.Beat(4), 3, 4);
        var b = Add(g, TimeRef.Beat(4), TimeRef.Beat(8), 5, 4);
        CollectionAssert.AreEqual(new[] { a.Id }, RulerEdits.DerivedAt(g, 2).Select(r => r.Id).ToArray());
        CollectionAssert.AreEqual(new[] { a.Id, b.Id }, RulerEdits.DerivedAt(g, 4).Select(r => r.Id).ToArray(), "端点算在里面");
        Assert.IsEmpty(RulerEdits.DerivedAt(g, 9));
    }

    // ================= 改范围、等分数 =================

    [TestMethod]
    public void Resized_SnapsToBarLinesKeepingTickSpacing()
    {
        var (g, m) = New();
        var r = Add(g, TimeRef.Beat(0), TimeRef.Beat(8), 3, 8);
        Assert.IsTrue(RulerEdits.CanResize(r));
        var longer = RulerEdits.Resized(g, m, r, start: false, beat: 11.2)!;
        Assert.AreEqual(TimeRef.Beat(12), longer.End);
        Assert.AreEqual(12, longer.Beats);
        Assert.AreEqual(TimeRef.Beat(0), longer.Start);
        Assert.AreEqual("三连音 (每拍 3 等分) 第 1–3 小节", longer.Name);
        Assert.AreSame(r, RulerEdits.Resized(g, m, r, start: false, beat: 8.3), "回到原来的位置");
        Assert.IsNull(RulerEdits.Resized(g, m, r, start: true, beat: double.NaN));

        var child = Add(g, new TimeRef(r.Id, 0), new TimeRef(r.Id, 12), 2);
        Assert.IsFalse(RulerEdits.CanResize(child), "端点不直接在拍子上");
        Assert.IsNull(RulerEdits.Resized(g, m, child, start: false, beat: 12));
    }

    [TestMethod]
    public void WithDivisions_RenamesAndRejectsSameOrOutOfRange()
    {
        var (g, m) = New();
        var r = Add(g, TimeRef.Beat(0), TimeRef.Beat(4), 3, 4);
        var five = RulerEdits.WithDivisions(g, m, r, 5)!;
        Assert.AreEqual(5, five.DivisionsPerBeat);
        Assert.AreEqual(4, five.Beats);
        Assert.AreEqual("五连音 (每拍 5 等分) 第 1 小节", five.Name);
        Assert.IsNull(RulerEdits.WithDivisions(g, m, r, 3));
        Assert.IsNull(RulerEdits.WithDivisions(g, m, r, TempoCurve.MaxSteps + 1));
        Assert.IsNull(RulerEdits.WithDivisions(g, m, r, TempoCurve.MinSteps - 1));
    }

    // ================= 创建 =================

    [TestMethod]
    public void DefaultDraft_OnMother_IsTheBarWithTriplets()
    {
        var (g, m) = New();
        // 第 5 拍 = 2500 ms (120 BPM), 第 2 小节
        var (draft, problem) = RulerEdits.DefaultDraft(g, m, RulerId.Beat, 2500);
        Assert.IsNull(problem);
        Assert.AreEqual(new RulerDraft(TimeRef.Beat(4), TimeRef.Beat(8), 12), draft);
    }

    [TestMethod]
    public void DefaultDraft_OnDerivedRuler_SplitsEachSegmentInTwo()
    {
        var (g, m) = New();
        var r = Add(g, TimeRef.Beat(0), TimeRef.Beat(4), 3, 4);
        var (draft, _) = RulerEdits.DefaultDraft(g, m, r.Id, 1000);
        Assert.AreEqual(new RulerDraft(new TimeRef(r.Id, 0), new TimeRef(r.Id, 12), 24), draft);
        var (missing, why) = RulerEdits.DefaultDraft(g, m, new RulerId("R99"), 1000);
        Assert.IsNull(missing);
        Assert.IsNull(why, "尺子不在: 不进入, 也不提示");
    }

    [TestMethod]
    public void DefaultDraft_InFreeze_IsRefusedWithNotice()
    {
        var (g, m) = New();
        // 第 2 拍 (1000ms) 起冻结 (BPM=0), 2000ms 起 120 BPM: 冻结里只有毫秒
        g.Tempo.AddKeyframe(new TempoKeyframe(TimeRef.Beat(2), 0));
        g.Tempo.AddKeyframe(new TempoKeyframe(TimeRef.Ms(2000), 120));
        var (draft, problem) = RulerEdits.DefaultDraft(g, m, RulerId.Beat, 1500);
        Assert.IsNull(draft);
        Assert.AreEqual(RulerEdits.CannotCreateHere, problem);
    }

    [TestMethod]
    public void Create_NamesNewRuler_AndRefusesDuplicates()
    {
        var (g, m) = New();
        var draft = new RulerDraft(TimeRef.Beat(4), TimeRef.Beat(8), 12);
        var (ruler, problem) = RulerEdits.Create(g, g, m, draft);
        Assert.IsNull(problem);
        Assert.AreEqual(g.NextFreeId(), ruler!.Id);
        Assert.AreEqual(12, ruler.Segments);
        Assert.AreEqual("每小节 12 等分 第 2 小节", ruler.Name);
        g.Add(ruler);
        var (dup, why) = RulerEdits.Create(g, g, m, draft);
        Assert.IsNull(dup);
        Assert.AreEqual("这里已经有一把同样的尺子", why);
        Assert.IsNotNull(RulerEdits.Create(g, g, m, draft with { Divisions = 6 }).Ruler, "等分数不同就不算重复");
    }

    // ================= 名字、颜色 =================

    [TestMethod]
    public void Names_RangeAndDivision()
    {
        var (g, m) = New();
        Assert.AreEqual("第 3 小节", RulerNames.BarRange(2, 3));
        Assert.AreEqual("第 3–5 小节", RulerNames.BarRange(2, 5));
        Assert.AreEqual("每小节 4 等分", RulerNames.Tuplet(TupletMode.PerBar, 4));
        Assert.AreEqual("9 连音 (每拍 9 等分)", RulerNames.Tuplet(TupletMode.PerPulse, 9));
        Assert.AreEqual("第 2 小节", RulerNames.BeatRange(m, 8, 4), "起止顺序无关");
        Assert.AreEqual("第 1–2 小节", RulerNames.BeatRange(m, 0, 8));
        Assert.AreEqual("第 1 小节第 2 拍 – 第 2 小节第 1.5 拍", RulerNames.BeatRange(m, 1, 4.5));
        Assert.AreEqual("?", RulerNames.BeatRange(m, 0, double.NaN));

        var bars = Add(g, TimeRef.Beat(0), TimeRef.Beat(8), 4, 2);
        Assert.AreEqual("每小节 4 等分", RulerNames.Division(g, m, bars));
        var free = Add(g, TimeRef.Beat(1), TimeRef.Beat(3), 5, 1);
        Assert.AreEqual("整段 5 等分", RulerNames.Division(g, m, free));
        Assert.AreEqual("第 1 小节第 2 拍 – 第 1 小节第 4 拍, 整段 5 等分, 共 5 格", RulerNames.Describe(g, m, free));
        Assert.AreEqual(free.Id.Value, RulerNames.Display(free));
        Assert.AreEqual("5", RulerNames.Label(free));
    }

    [TestMethod]
    public void Colors_FollowIdNumber()
    {
        Assert.AreEqual(-1, RulerColors.IndexOf(RulerId.Beat));
        Assert.AreEqual(0, RulerColors.IndexOf(new RulerId("R1")));
        Assert.AreEqual(1, RulerColors.IndexOf(new RulerId("R2")));
        Assert.AreEqual(0, RulerColors.IndexOf(new RulerId("R" + (RulerColors.Count + 1))));
        int other = RulerColors.IndexOf(new RulerId("tuplet"));
        Assert.IsTrue(other is >= 0 and < RulerColors.Count);
        Assert.AreEqual(other, RulerColors.IndexOf(new RulerId("tuplet")));
    }

    // ================= 尺子道 =================

    [TestMethod]
    public void LaneLayout_HangsChildrenUnderParents_AndFindsHangingFeet()
    {
        var (g, _) = New();
        var a = Add(g, TimeRef.Beat(0), TimeRef.Beat(8), 3, 8);          // 第 0 排
        var b = Add(g, TimeRef.Beat(8), TimeRef.Beat(12), 5, 4);         // 第 0 排 (首尾相接不算重叠)
        var c = Add(g, new TimeRef(a.Id, 0), new TimeRef(a.Id, 6), 2);   // 挂在 a 下面: 第 1 排
        var d = Add(g, new TimeRef(c.Id, 0), TimeRef.Beat(4), 2);        // 起点挂在 c 上, 终点挂在母尺上: 第 2 排
        var layout = RulerLaneLayout.Of(g);
        CollectionAssert.AreEqual(new[] { a.Id, b.Id, c.Id, d.Id }, layout.Rulers.Select(r => r.Id).ToArray());
        CollectionAssert.AreEqual(new[] { 0, 0, 1, 2 }, layout.Rows.ToArray());
        Assert.AreEqual(3, layout.RowCount);
        Assert.AreEqual(1, layout.RowOf(c.Id));
        Assert.IsNull(layout.RowOf(RulerId.Beat));

        Assert.AreEqual(RulerLaneLayout.MotherRow, layout.AttachRow(a.Start));
        Assert.IsFalse(layout.IsHanging(0, a.Start), "第 0 排挂在母尺上: 脚碰到母尺");
        Assert.IsFalse(layout.IsHanging(1, c.Start));
        Assert.IsFalse(layout.IsHanging(2, d.Start));
        Assert.IsTrue(layout.IsHanging(2, d.End), "第 2 排的终点在母尺上: 悬空");

        Assert.IsTrue(layout.IsCurrentFor(g));
        Add(g, TimeRef.Beat(12), TimeRef.Beat(16), 3, 4);
        Assert.IsFalse(layout.IsCurrentFor(g));
    }
}
