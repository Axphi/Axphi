using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests.Timing;

/// <summary>
/// 在尺子道里拖动尺子的纯计算 (<see cref="RulerEdits.Shifted"/>、<see cref="RulerEdits.EndpointMoved"/>、<see cref="RulerEdits.MoveProblem"/>)
/// 和 <see cref="MoveRulerCommand"/>。120 BPM: 1 拍 = 500ms; 母尺按每拍 1 份落 (beatDivision = 1)。
/// </summary>
[TestClass]
public sealed class RulerMoveTests
{
    private static readonly RulerId R1 = new("R1"), R2 = new("R2"), R3 = new("R3");

    /// <summary>R1: 第 4~8 拍每拍 3 等分 (12 格); R2: 挂在 R1 的第 3、9 格上 (第 5~7 拍), 2 等分。</summary>
    private static (RulerGraph G, MeterMap M) Nested()
    {
        var g = new RulerGraph(new TempoMap(120));
        g.Add(new Ruler { Id = R1, Start = TimeRef.Beat(4), End = TimeRef.Beat(8), DivisionsPerBeat = 3, Beats = 4 });
        g.Add(new Ruler { Id = R2, Start = new TimeRef(R1, 3), End = new TimeRef(R1, 9), DivisionsPerBeat = 2, Beats = 1 });
        return (g, new MeterMap(g));
    }

    [TestMethod]
    public void Shifted_MovesBothEnds_KeepsDivisions_DependentsAndTicksFollow()
    {
        var (g, _) = Nested();
        var r1 = g.Find(R1)!;
        var targets = RulerEdits.LandingTargets(g, R1);
        double tick5 = g.ToMs(new TimeRef(R1, 5)), r2Start = g.ToMs(g.Find(R2)!.Start);

        // 拖了 4.1 拍: 落到最近的拍上 (第 8 拍), 终点按同样的量
        var moved = RulerEdits.Shifted(g, targets, r1, 4.1 * 500, beatDivision: 1)!;
        Assert.AreEqual(TimeRef.Beat(8), moved.Start);
        Assert.AreEqual(TimeRef.Beat(12), moved.End);
        Assert.AreEqual(r1.Segments, moved.Segments, "等分数不变");

        g.Replace(moved);
        Assert.AreEqual(tick5 + 2000, g.ToMs(new TimeRef(R1, 5)), 1e-9, "落在它刻度上的东西跟着移动");
        Assert.AreEqual(r2Start + 2000, g.ToMs(g.Find(R2)!.Start), 1e-9, "挂在它上面的尺子跟着移动");
    }

    [TestMethod]
    public void Shifted_ByLessThanHalfATick_StaysWhereItWas()
    {
        var (g, _) = Nested();
        var r1 = g.Find(R1)!;
        var same = RulerEdits.Shifted(g, RulerEdits.LandingTargets(g, R1), r1, 100, 1)!;
        Assert.AreEqual(r1, same, "回到原位时保持原来的写法");
    }

    [TestMethod]
    public void EndpointMoved_OnlyThatEnd_TicksStretch()
    {
        var (g, _) = Nested();
        var r1 = g.Find(R1)!;
        var targets = RulerEdits.LandingTargets(g, R1);
        var longer = RulerEdits.EndpointMoved(g, targets, r1, start: false, ms: 10 * 500 + 80, beatDivision: 1)!;
        Assert.AreEqual(TimeRef.Beat(4), longer.Start);
        Assert.AreEqual(TimeRef.Beat(10), longer.End);
        Assert.AreEqual(12, longer.Segments);
        g.Replace(longer);
        Assert.AreEqual(7 * 500, g.ToMs(new TimeRef(R1, 6)), 1e-9, "第 6 格在第 4~10 拍的正中间");
    }

    [TestMethod]
    public void EndpointMoved_ChildLandsOnParentTicks_NotOnItselfOrDependents()
    {
        var (g, _) = Nested();
        g.Add(new Ruler { Id = R3, Start = new TimeRef(R2, 0), End = new TimeRef(R2, 1), DivisionsPerBeat = 3, Beats = 1 });
        Assert.IsFalse(RulerEdits.CanAttach(g, R1, R1), "自己");
        Assert.IsFalse(RulerEdits.CanAttach(g, R1, R2), "挂在它上面的 (会成环)");
        Assert.IsFalse(RulerEdits.CanAttach(g, R1, R3), "间接挂在它上面的");
        Assert.IsFalse(RulerEdits.CanAttach(g, R1, RulerId.Time), "毫秒根");
        Assert.IsTrue(RulerEdits.CanAttach(g, R2, R1));
        Assert.IsTrue(RulerEdits.CanAttach(g, R1, RulerId.Beat));

        // R2 的终点拖到第 7⅓ 拍附近: R1 是那里的显示尺 (R2、R3 被排除), 落在 R1 的第 10 格上
        var r2 = g.Find(R2)!;
        var moved = RulerEdits.EndpointMoved(g, RulerEdits.LandingTargets(g, R2), r2, false, (7 + 1.0 / 3) * 500 + 20, 1)!;
        Assert.AreEqual(new TimeRef(R1, 10), moved.End);

        // R1 拖到 R2 的地方: 只能落在母尺上
        var targets = RulerEdits.LandingTargets(g, R1);
        Assert.AreEqual(RulerId.Beat, targets.At(5.5 * 500));
        Assert.AreEqual(TimeRef.Beat(6), RulerEdits.Landing(targets, 6 * 500 + 30, 1));
        StringAssert.Contains(RulerEdits.MoveProblem(g, g.Find(R1)! with { End = new TimeRef(R2, 1) }), "R2");
    }

    [TestMethod]
    public void InvalidTargets_AreRejected()
    {
        var (g, _) = Nested();
        var r1 = g.Find(R1)!;
        var targets = RulerEdits.LandingTargets(g, R1);
        Assert.IsNull(RulerEdits.EndpointMoved(g, targets, r1, start: true, ms: 9 * 500, beatDivision: 1), "起点越过终点");
        Assert.IsNull(RulerEdits.EndpointMoved(g, targets, r1, start: true, ms: 8 * 500, beatDivision: 1), "长度为 0");
        Assert.IsNotNull(RulerEdits.MoveProblem(g, r1 with { Start = TimeRef.Beat(8) }));

        // R2 的终点在 R1 外面 (第 9 拍): R1 往后移 6 拍时 R2 会反过来, 不行
        g.Replace(g.Find(R2)! with { End = TimeRef.Beat(9) });
        Assert.IsNull(RulerEdits.Shifted(g, targets, r1, 6 * 500, 1));
        StringAssert.Contains(RulerEdits.MoveProblem(g, r1 with { Start = TimeRef.Beat(10), End = TimeRef.Beat(14) }), "R2");
        Assert.IsNotNull(RulerEdits.Shifted(g, targets, r1, 1 * 500, 1), "移 1 拍没问题");
        Assert.IsNull(RulerEdits.Shifted(g, targets, g.Find(RulerId.Beat)!, 500, 1), "母尺不能移动");
    }

    [TestMethod]
    public void NotIntoAFreeze()
    {
        // 第 8 拍 (4000ms) BPM 变成 0, 6000ms 恢复
        var g = new RulerGraph(new TempoMap(120));
        g.Tempo.SetKeyframes([new TempoKeyframe(TimeRef.Beat(8), 0), new TempoKeyframe(TimeRef.Ms(6000), 120)]);
        g.Add(new Ruler { Id = R1, Start = TimeRef.Beat(4), End = TimeRef.Beat(6), DivisionsPerBeat = 2, Beats = 1 });
        var r1 = g.Find(R1)!;
        StringAssert.Contains(RulerEdits.MoveProblem(g, r1 with { End = TimeRef.Ms(5000) }), "冻结");
        // 冻结里没有能落的刻度: 拍子的刻度在冻结两边
        var targets = RulerEdits.LandingTargets(g, R1);
        var landing = RulerEdits.Landing(targets, 5000, 1);
        Assert.IsNotNull(landing);
        Assert.AreEqual(RulerId.Beat, landing.Value.Ruler);
        Assert.IsFalse(TimePlacement.IsFrozen(g.ToMs(landing.Value), g));
        // 终点拖进冻结: 落在冻结起点 (第 8 拍) 或之后, 不在冻结里
        var moved = RulerEdits.EndpointMoved(g, targets, r1, false, 5000, 1);
        Assert.IsTrue(moved is null || !TimePlacement.IsFrozen(g.ToMs(moved.End), g));
    }

    [TestMethod]
    public void MoveChanges_RenamesAutoNamedRulers_AndDependents()
    {
        var (g, m) = Nested();
        g.Replace(g.Find(R1)! with { Name = RulerNames.NameFor(g, m, g.Find(R1)!) });
        g.Replace(g.Find(R2)! with { Name = RulerNames.NameFor(g, m, g.Find(R2)!) });
        var r1 = g.Find(R1)!;
        var moved = r1 with { Start = TimeRef.Beat(8), End = TimeRef.Beat(12) };
        var changes = RulerEdits.MoveChanges(g, m, r1, moved);
        Assert.AreEqual(R1, changes[0].New.Id);
        StringAssert.Contains(changes[0].New.Name, "第 3 小节");
        Assert.HasCount(2, changes, "挂在它上面的尺子按新的范围改名");

        // 手起的名字不改
        g.Replace(r1 with { Name = "我的尺子" });
        Assert.AreEqual("我的尺子", RulerEdits.MoveChanges(g, m, g.Find(R1)!, moved with { Name = "我的尺子" })[0].New.Name);
    }

    [TestMethod]
    public void MoveRulerCommand_MergesInATransaction_OneUndoStep()
    {
        var (g, m) = Nested();
        var undo = new UndoStack();
        var r1 = g.Find(R1)!;
        using (var tx = undo.BeginTransaction("移动尺子"))
        {
            foreach (double beat in new[] { 5.0, 6, 7 })
            {
                var to = r1 with { Start = TimeRef.Beat(beat), End = TimeRef.Beat(beat + 4) };
                undo.Execute(new MoveRulerCommand(g, RulerEdits.MoveChanges(g, m, r1, to), "移动尺子"));
            }
            tx.Commit();
        }
        Assert.AreEqual(TimeRef.Beat(7), g.Find(R1)!.Start);
        undo.Undo();
        Assert.AreEqual(r1, g.Find(R1));
        undo.Redo();
        Assert.AreEqual(TimeRef.Beat(11), g.Find(R1)!.End);
    }
}
