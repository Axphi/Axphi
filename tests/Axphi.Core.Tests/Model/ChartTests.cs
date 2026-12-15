using Axphi.Core.Animation;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests.Model;

[TestClass]
public sealed class ChartTests
{
    [TestMethod]
    public void AddAndRemoveLine_MaintainsLayoutAndParents()
    {
        var chart = new Chart();
        var a = new JudgeLine();
        var b = new JudgeLine();
        chart.AddLine(a);
        chart.AddLine(b);
        chart.SetParent(b, a.Id);

        Assert.IsTrue(chart.RemoveLine(a.Id));
        Assert.IsNull(b.ParentId);
        Assert.HasCount(1, chart.Layout.Children);
        Assert.AreEqual(b.Id, ((LineTrack)chart.Layout.Children[0]).LineId);
    }

    [TestMethod]
    public void SetParent_RejectsCycle()
    {
        var chart = new Chart();
        var a = new JudgeLine();
        var b = new JudgeLine();
        chart.AddLine(a);
        chart.AddLine(b);
        chart.SetParent(b, a.Id);
        Assert.ThrowsExactly<InvalidOperationException>(() => chart.SetParent(a, b.Id));
        Assert.ThrowsExactly<InvalidOperationException>(() => chart.SetParent(a, a.Id));
    }

    [TestMethod]
    public void Groups_CannotContainThemselves()
    {
        var outer = new LineGroup();
        var inner = new LineGroup();
        outer.Add(inner);
        Assert.ThrowsExactly<InvalidOperationException>(() => inner.Add(outer));
        Assert.ThrowsExactly<InvalidOperationException>(() => outer.Add(outer));
    }

    [TestMethod]
    public void MovingTrackBetweenGroups_DetachesFromOld()
    {
        var chart = new Chart();
        var line = new JudgeLine();
        chart.AddLine(line);
        var group = new LineGroup();
        chart.Layout.Add(group);
        group.Add(chart.Layout.FindTrack(line.Id)!);

        Assert.HasCount(1, chart.Layout.Children);
        Assert.AreSame(group, chart.Layout.FindTrack(line.Id)!.Parent);
    }

    [TestMethod]
    public void RulerRemoval_BlockedByKeyframeUse()
    {
        var chart = new Chart();
        chart.Rulers.Add(new Ruler { Id = new RulerId("R1"), Start = TimeRef.Beat(0), End = TimeRef.Beat(1), DivisionsPerBeat = 3 });
        var line = new JudgeLine();
        line.Properties.Rotation.Add(new Keyframe<double>(new TimeRef(new RulerId("R1"), 1), 90));
        chart.AddLine(line);

        Assert.IsFalse(chart.TryRemoveRuler(new RulerId("R1"), out var reason));
        StringAssert.Contains(reason, "R1");

        line.Properties.Rotation.Clear();
        Assert.IsTrue(chart.TryRemoveRuler(new RulerId("R1"), out _));
    }

    [TestMethod]
    public void IsActiveAt_RespectsStartEnd()
    {
        var chart = new Chart(120);
        var line = new JudgeLine { Start = TimeRef.Beat(2), End = TimeRef.Beat(4) };
        Assert.IsFalse(line.IsActiveAt(999, chart.Time));
        Assert.IsTrue(line.IsActiveAt(1000, chart.Time));
        Assert.IsFalse(line.IsActiveAt(2000, chart.Time));
    }
}
