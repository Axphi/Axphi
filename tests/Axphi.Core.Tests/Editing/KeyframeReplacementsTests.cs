using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests.Editing;

/// <summary>
/// 命令里"一个关键帧换成另一个"的对应 (<see cref="KeyframeReplacements"/>) 和撤销栈的生效通知 (<see cref="UndoStack.Applied"/> 带上命令和方向):
/// 选择据此自动跟着换。
/// </summary>
[TestClass]
public sealed class KeyframeReplacementsTests
{
    private static List<(IAnimatedProperty P, IKeyframe From, IKeyframe To)> Of(IUndoableCommand c, HistoryDirection d) =>
        KeyframeReplacements.Of(c, d).ToList();

    [TestMethod]
    public void KeyframesCommand_ListsOnlyReplacements_ForwardForDoAndRedo_BackwardForUndo()
    {
        var p = new AnimatedProperty<double>();
        IKeyframe a = new Keyframe<double>(TimeRef.Beat(1), 1);
        var a2 = a.WithValue(2.0);
        var added = new Keyframe<double>(TimeRef.Beat(2), 5);
        var removed = new Keyframe<double>(TimeRef.Beat(3), 7);
        var cmd = new KeyframesCommand("改", [new(p, a, a2), new(p, null, added), new(p, removed, null)]);

        var forward = Of(cmd, HistoryDirection.Do);
        Assert.HasCount(1, forward);
        Assert.AreSame(a, forward[0].From);
        Assert.AreSame(a2, forward[0].To);
        Assert.AreSame(p, forward[0].P);
        Assert.AreSame(a2, Of(cmd, HistoryDirection.Redo).Single().To);

        var back = Of(cmd, HistoryDirection.Undo).Single();
        Assert.AreSame(a2, back.From);
        Assert.AreSame(a, back.To);
    }

    [TestMethod]
    public void Composite_ChainsInOrder_UndoReversed()
    {
        var p = new AnimatedProperty<double>();
        IKeyframe k0 = new Keyframe<double>(TimeRef.Beat(1), 1);
        var k1 = k0.WithValue(2.0);
        var k2 = k1.WithValue(3.0);
        var composite = new CompositeCommand("两步",
        [
            new KeyframesCommand("一", [new(p, k0, k1)]),
            new SetValueCommand<int>("无关", new object(), "x", _ => { }, 0, 1),
            new KeyframesCommand("二", [new(p, k1, k2)]),
        ]);

        CollectionAssert.AreEqual(new IKeyframe[] { k0, k1 }, Of(composite, HistoryDirection.Do).Select(x => x.From).ToArray());
        CollectionAssert.AreEqual(new IKeyframe[] { k1, k2 }, Of(composite, HistoryDirection.Do).Select(x => x.To).ToArray());
        CollectionAssert.AreEqual(new IKeyframe[] { k2, k1 }, Of(composite, HistoryDirection.Undo).Select(x => x.From).ToArray());
        CollectionAssert.AreEqual(new IKeyframe[] { k1, k0 }, Of(composite, HistoryDirection.Undo).Select(x => x.To).ToArray());
    }

    [TestMethod]
    public void CommandsWithoutKeyframes_ListNothing()
    {
        Assert.HasCount(0, Of(new SetValueCommand<int>("改", new object(), "x", _ => { }, 0, 1), HistoryDirection.Do));
        var line = new JudgeLine();
        Assert.HasCount(0, Of(new SetParentCommand(line, "p"), HistoryDirection.Do), "只改父级 (保留数值) 不换关键帧");
        Assert.HasCount(0, Of(new LineTimingCommand("移动图层", [(line, TimeRef.Beat(1), (TimeRef?)null)], null, null), HistoryDirection.Do));
    }

    [TestMethod]
    public void LineTimingCommand_ListsItsKeyframePart()
    {
        var line = new JudgeLine { Start = TimeRef.Beat(0) };
        IKeyframe k = new Keyframe<double>(TimeRef.Beat(0), 10);
        ((IAnimatedProperty)line.Properties.Rotation).AddKeyframe(k);
        var moved = k.WithTime(TimeRef.Beat(2));
        var cmd = new LineTimingCommand("移动图层", [(line, TimeRef.Beat(2), (TimeRef?)null)],
            new KeyframesCommand("移动图层", [new(line.Properties.Rotation, k, moved)]), null);

        var r = Of(cmd, HistoryDirection.Do).Single();
        Assert.AreSame(k, r.From);
        Assert.AreSame(moved, r.To);
    }

    [TestMethod]
    public void SetParentKeepingPlacement_PairsTheConvertedKeyframes()
    {
        var chart = new Chart(120);
        var parent = new JudgeLine { Name = "P" };
        var child = new JudgeLine { Name = "C" };
        chart.AddLine(parent);
        chart.AddLine(child);
        parent.Properties.Position.InitialValue = new Vec2(3, -1);
        var k = new Keyframe<Vec2>(TimeRef.Beat(1), new Vec2(1, 1));
        child.Properties.Position.Add(k);

        var plan = ParentConversion.Plan(chart, child, parent.Id, 0);
        var cmd = new SetParentCommand(child, parent.Id, plan.Old, plan.New);
        cmd.Execute();

        var r = Of(cmd, HistoryDirection.Do).Single(x => ReferenceEquals(x.P, child.Properties.Position));
        Assert.AreSame(k, r.From);
        Assert.AreSame(child.Properties.Position.Keyframes[0], r.To);
        var back = Of(cmd, HistoryDirection.Undo).Single(x => ReferenceEquals(x.P, child.Properties.Position));
        Assert.AreSame(r.To, back.From);
        Assert.AreSame(k, back.To);
    }

    // ================= 撤销栈的通知 =================

    [TestMethod]
    public void Applied_CarriesCommandAndDirection()
    {
        var stack = new UndoStack();
        var log = new List<(IUndoableCommand Command, HistoryDirection Direction)>();
        stack.Applied += (_, e) => log.Add((e.Command, e.Direction));
        var cmd = new SetValueCommand<int>("改", new object(), "x", _ => { }, 0, 1);

        stack.Execute(cmd);
        stack.Undo();
        stack.Redo();

        Assert.HasCount(3, log);
        Assert.IsTrue(log.All(x => ReferenceEquals(x.Command, cmd)));
        CollectionAssert.AreEqual(new[] { HistoryDirection.Do, HistoryDirection.Undo, HistoryDirection.Redo }, log.Select(x => x.Direction).ToArray());
    }

    [TestMethod]
    public void Applied_TransactionSteps_ThenRollbackAsUndoOfAllSteps()
    {
        var p = new AnimatedProperty<double>();
        IKeyframe k0 = new Keyframe<double>(TimeRef.Beat(1), 1);
        ((IAnimatedProperty)p).AddKeyframe(k0);
        var stack = new UndoStack();
        var log = new List<HistoryAppliedEventArgs>();
        stack.Applied += (_, e) => log.Add(e);

        var tx = stack.BeginTransaction("拖动");
        var k1 = k0.WithValue(2.0);
        var k2 = k1.WithValue(3.0);
        var step1 = new KeyframesCommand("拖动", [new(p, k0, k1)], "drag");
        var step2 = new KeyframesCommand("拖动", [new(p, k1, k2)], "drag");
        stack.Execute(step1);
        stack.Execute(step2);
        Assert.AreSame(step2, log[^1].Command, "事务里每一步都通知, 带的是刚执行的那一步 (即使它合并进了前一步)");
        Assert.AreSame(k2, KeyframeReplacements.Of(log[^1].Command, log[^1].Direction).Single().To);

        tx.Rollback();
        var rollback = log[^1];
        Assert.AreEqual(HistoryDirection.Undo, rollback.Direction);
        var r = KeyframeReplacements.Of(rollback.Command, rollback.Direction).Single();
        Assert.AreSame(k2, r.From, "回滚: 从最新的换回最初的");
        Assert.AreSame(k0, r.To);
        Assert.AreSame(k0, p.Keyframes[0]);
    }

    [TestMethod]
    public void Applied_EmptyRollback_NotRaised()
    {
        var stack = new UndoStack();
        int raised = 0;
        stack.Applied += (_, _) => raised++;
        stack.BeginTransaction("空").Rollback();
        Assert.AreEqual(0, raised);
    }
}
