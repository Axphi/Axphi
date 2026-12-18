using Axphi.Core.Timing;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>时间线的显示尺按尺子的版本号缓存 (<see cref="Snapper.DisplayMap"/>): 尺子的任何会影响显示的修改 (包括显隐) 都要让缓存失效。</summary>
[TestClass]
public sealed class SnapperDisplayMapTests
{
    [TestMethod]
    public void HidingARuler_RebuildsTheCachedDisplayMap()
    {
        var graph = new RulerGraph(new TempoMap(120));
        var id = new RulerId("R1");
        graph.Add(new Ruler { Id = id, Start = TimeRef.Beat(0), End = TimeRef.Beat(4), DivisionsPerBeat = 3 });
        var snapper = new Snapper();
        Assert.IsTrue(snapper.DisplayMap(graph).Spans.Any(s => s.Ruler == id));

        graph.Replace(graph.Find(id)! with { Visible = false });
        Assert.IsFalse(snapper.DisplayMap(graph).Spans.Any(s => s.Ruler == id), "隐藏的尺子不再是显示尺");

        graph.Replace(graph.Find(id)! with { Visible = true });
        Assert.IsTrue(snapper.DisplayMap(graph).Spans.Any(s => s.Ruler == id));
    }
}
