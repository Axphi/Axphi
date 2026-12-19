using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

[TestClass]
public class CurveViewerTests
{
    [TestMethod]
    public void Overlay_SelectionKeepsBothPropertiesAndTheirOwnKeys()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        var line = s.Chart.Lines[0];
        line.Properties.Rotation.Add(new(TimeRef.Ms(500), 40));
        line.Properties.Position.Add(new(TimeRef.Ms(501), new Vec2(3, 4)));
        t.SetViewport(500, 200);
        t.ExpandLine(line);
        var rows = t.Rows.OfType<PropertyRow>().ToList();
        t.SelectProperty(rows.Single(r => r.Id == "rotation"), false);
        t.SelectProperty(rows.Single(r => r.Id == "position"), true);
        var curves = t.VisibleCurves();
        Assert.HasCount(2, curves);
        var position = curves.Single(c => c.Row.Id == "position");
        t.SelectCurveKey(position, position.Points.Single(p => p.Key != null));
        Assert.AreEqual(501, t.Playhead.Ms);
        Assert.HasCount(2, t.VisibleCurves());
    }

    [TestMethod]
    public void Curve_UsesHeaderUnits_AndDrawsBothSidesOfJumps()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        t.SetViewport(500, 200);
        var line = s.Chart.Lines[0];
        var opacity = line.Properties.Opacity;
        opacity.SetAll([new(TimeRef.Ms(0), 0.2, Easing.Hold), new(TimeRef.Ms(501), 0.7)]);
        t.ExpandLine(line);
        t.ShowCurves = true;
        Assert.IsNull(t.VisibleCurve());
        t.SelectProperty(t.Rows.OfType<PropertyRow>().Single(row => row.Property == opacity), false);
        var graph = t.VisibleCurve()!;
        int i = Array.FindIndex(graph.Points, p => p.Ms == 501);
        Assert.AreEqual(20, graph.Points[i - 1].X, 1e-8);
        Assert.AreEqual(70, graph.Points[i].X, 1e-8);
        t.SelectCurveKey(graph, graph.Points[i]);
        Assert.AreEqual(501, t.Playhead.Ms);
        Assert.HasCount(1, t.Selection.Keyframes);
        Assert.AreSame(graph, t.VisibleCurve());
        t.SetValueAtPlayhead(opacity, "透明度", 0.8);
        Assert.AreEqual(80, t.VisibleCurve()!.Max, 1e-8);
    }

    [TestMethod]
    public void Curve_VectorsUseBothComponents_AndZoomAdaptsSampling()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        var line = s.Chart.Lines[0];
        line.Properties.Position.SetAll([new(TimeRef.Ms(0), new Vec2(0, 1)), new(TimeRef.Ms(2000), new Vec2(4, 3))]);
        t.SetViewport(500, 200);
        t.PxPerMs = 0.1;
        t.ScrollTo(0);
        t.ExpandLine(line);
        var row = t.Rows.OfType<PropertyRow>().Single(r => r.Property == line.Properties.Position);
        t.SelectProperty(row, false);
        var part = t.CurveValue(row, 1000);
        Assert.AreEqual(2, part.X);
        Assert.AreEqual(2, part.Y);
        var curve = t.VisibleCurve();
        t.PxPerMs = 1;
        Assert.AreNotSame(curve, t.VisibleCurve());
        Assert.AreEqual(500d, t.VisibleCurve()!.End);
    }
}
