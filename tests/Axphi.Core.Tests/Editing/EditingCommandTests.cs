using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests.Editing;

[TestClass]
public sealed class EditingCommandTests
{
    [TestMethod]
    public void DragKeyframe_MergesToOneUndoEntry()
    {
        var prop = new AnimatedProperty<double>();
        var k0 = new Keyframe<double>(TimeRef.Beat(1), 5);
        prop.Add(k0);
        IAnimatedProperty p = prop;
        var stack = new UndoStack();

        var tx = stack.BeginTransaction("移动关键帧");
        IKeyframe cur = k0;
        for (int i = 2; i <= 10; i++)
        {
            var next = cur.WithTime(TimeRef.Beat(i));
            stack.Execute(new KeyframesCommand("移动关键帧", [new KeyframeChange(p, cur, next)], "drag"));
            cur = next;
        }
        tx.Commit();

        Assert.AreEqual(TimeRef.Beat(10), prop.Keyframes[0].Time);
        var top = (KeyframesCommand)stack.Top!;
        Assert.HasCount(1, top.Changes);
        Assert.AreSame(k0, top.Changes[0].Old);

        stack.Undo();
        Assert.AreSame(k0, prop.Keyframes[0]);
        stack.Redo();
        Assert.AreEqual(TimeRef.Beat(10), prop.Keyframes[0].Time);
    }

    [TestMethod]
    public void RemoveThenUndo_RestoresOrderForTies()
    {
        // 同一时刻的两个关键帧, 后添加的生效; 删除后撤销必须回到原位置
        var time = new RulerGraph(new TempoMap(120));
        var prop = new AnimatedProperty<double>();
        var a = new Keyframe<double>(TimeRef.Ms(100), 1);
        var b = new Keyframe<double>(TimeRef.Ms(100), 2);
        prop.Add(a);
        prop.Add(b);
        var stack = new UndoStack();
        stack.Execute(new KeyframesCommand("删除", [new KeyframeChange(prop, a, null)]));
        stack.Undo();
        Assert.AreSame(a, prop.Keyframes[0]);
        Assert.AreEqual(2, prop.Evaluate(100, time));
    }

    [TestMethod]
    public void AddedThenRemovedInSameDrag_Disappears()
    {
        IAnimatedProperty p = new AnimatedProperty<double>();
        var k = p.CreateKeyframe(TimeRef.Beat(0), 1.0, Easing.Linear);
        var c1 = new KeyframesCommand("x", [new KeyframeChange(p, null, k)], "m");
        c1.Execute();
        var c2 = new KeyframesCommand("x", [new KeyframeChange(p, k, null)], "m");
        c2.Execute();
        Assert.IsTrue(c1.TryMerge(c2));
        Assert.HasCount(0, c1.Changes);
    }

    [TestMethod]
    public void IdenticalKeyframes_AreDistinguishedByReference()
    {
        var prop = new AnimatedProperty<double>();
        var a = new Keyframe<double>(TimeRef.Ms(0), 1);
        var b = new Keyframe<double>(TimeRef.Ms(0), 1);
        prop.Add(a);
        prop.Add(b);
        Assert.IsTrue(prop.Remove(b));
        Assert.AreSame(a, prop.Keyframes[0]);
    }

    [TestMethod]
    public void RemoveLine_UndoRestoresPositionGroupAndChildren()
    {
        var chart = new Chart();
        var group = new LineGroup { Name = "g" };
        chart.Layout.Add(group);
        var a = new JudgeLine { Name = "a" };
        var b = new JudgeLine { Name = "b" };
        var c = new JudgeLine { Name = "c" };
        chart.AddLine(a, group);
        chart.AddLine(b, group);
        chart.AddLine(c);
        chart.SetParent(c, b.Id);
        var track = chart.Layout.FindTrack(b.Id);

        var stack = new UndoStack();
        stack.Execute(new RemoveLineCommand(chart, b));
        Assert.IsNull(c.ParentId);
        stack.Undo();

        CollectionAssert.AreEqual(new[] { a, b, c }, chart.Lines.ToArray());
        Assert.AreSame(track, group.Children[1]);
        Assert.AreEqual(b.Id, c.ParentId);
    }

    [TestMethod]
    public void MoveTrack_WithinAndAcrossGroups()
    {
        var chart = new Chart();
        var lines = Enumerable.Range(0, 3).Select(i => new JudgeLine { Name = $"L{i}" }).ToArray();
        foreach (var l in lines) chart.AddLine(l);
        var root = chart.Layout;
        var t0 = root.Children[0];
        var stack = new UndoStack();

        // 把 L0 拖到 L2 后面 (指示线位置 3)
        stack.Execute(new MoveTrackNodeCommand(t0, root, 3));
        CollectionAssert.AreEqual(new[] { "L1", "L2", "L0" }, Names(chart));
        stack.Undo();
        CollectionAssert.AreEqual(new[] { "L0", "L1", "L2" }, Names(chart));

        var group = new LineGroup();
        stack.Execute(new AddGroupCommand(root, group, 1));
        stack.Execute(new MoveTrackNodeCommand(t0, group, 0));
        Assert.AreSame(group, t0.Parent);
        stack.Undo();
        stack.Undo();
        CollectionAssert.AreEqual(new[] { "L0", "L1", "L2" }, Names(chart));
        Assert.HasCount(3, root.Children);
    }

    [TestMethod]
    public void UndoDeleteThenUndoMove_DoesNotDuplicateTrack()
    {
        var chart = new Chart();
        var a = new JudgeLine();
        chart.AddLine(a);
        chart.AddLine(new JudgeLine());
        var track = chart.Layout.FindTrack(a.Id)!;
        var stack = new UndoStack();
        stack.Execute(new MoveTrackNodeCommand(track, chart.Layout, 2));
        stack.Execute(new RemoveLineCommand(chart, a));
        stack.Undo();
        stack.Undo();
        Assert.HasCount(2, chart.Layout.Children);
        Assert.AreSame(track, chart.Layout.Children[0]);
    }

    [TestMethod]
    public void RemoveEmptyGroup_RejectsNonEmpty()
    {
        var root = new LineGroup();
        var g = new LineGroup();
        root.Add(g);
        g.Add(new LineTrack("x"));
        Assert.ThrowsExactly<InvalidOperationException>(() => new RemoveEmptyGroupCommand(g).Execute());
    }

    private static string[] Names(Chart chart) =>
        chart.Layout.Descendants().OfType<LineTrack>().Select(t => chart.FindLine(t.LineId)!.Name).ToArray();
}
