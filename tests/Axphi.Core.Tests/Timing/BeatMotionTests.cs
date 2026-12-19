using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Scene;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests.Timing;

[TestClass]
public class BeatMotionTests
{
    [TestMethod]
    public void EquivalentCubicSegments_StayTogetherWhenTempoChanges()
    {
        var chart = new Chart(150);
        chart.Tempo.SetKeyframes([new(TimeRef.Beat(112), 150) { Easing = Easing.Linear }, new(TimeRef.Beat(116), 0)]);
        var a = new AnimatedProperty<double>(0);
        var b = new AnimatedProperty<double>(0);
        a.SetAll([new(TimeRef.Beat(112), -2.7, new PresetEasing(EasingPreset.CubicInOut)), new(TimeRef.Beat(116), -3.15)]);
        b.SetAll([new(TimeRef.Beat(114), -2.925, new PresetEasing(EasingPreset.CubicOut)), new(TimeRef.Beat(116), -3.15)]);
        for (double beat = 114; beat <= 116; beat += 0.125)
        {
            double ms = chart.Tempo.BeatToMs(beat);
            Assert.AreEqual(a.Evaluate(ms, chart.Time), b.Evaluate(ms, chart.Time), 1e-10);
        }
    }

    [TestMethod]
    [DataRow(SpeedMode.Integral, HoldTailMode.Fixed)]
    [DataRow(SpeedMode.Realtime, HoldTailMode.Fixed)]
    [DataRow(SpeedMode.Realtime, HoldTailMode.Varying)]
    public void Freeze_StopsOrdinaryMotionAndHold_NotAnExistingEffect(SpeedMode mode, HoldTailMode tail)
    {
        var chart = new Chart(120);
        chart.Tempo.SetKeyframes([new(TimeRef.Ms(5000), 0), new(TimeRef.Ms(10000), 120)]);
        var line = new JudgeLine { SpeedMode = mode, HoldTail = tail };
        chart.AddLine(line);
        line.Properties.Position.SetAll([new(TimeRef.Ms(4000), Vec2.Zero), new(TimeRef.Beat(12), new Vec2(0, 2))]);
        line.Properties.Speed.SetAll([new(TimeRef.Beat(8), 1), new(TimeRef.Beat(12), 3)]);
        line.AddNote(new Note(NoteKind.Hold, TimeRef.Beat(9)) { HoldEnd = TimeRef.Beat(12) });
        line.AddNote(new Note(NoteKind.Tap, TimeRef.Beat(11)));
        var ev = new SceneEvaluator(chart);
        Assert.IsTrue(ev.TryEvaluateNote(0, 0, 5000, out var hold));
        Assert.IsTrue(ev.TryEvaluateNote(0, 1, 5000, out var tap));
        Assert.IsTrue(ev.TryEvaluateNote(0, 0, 9200, out var stalled));
        Assert.IsTrue(ev.TryEvaluateNote(0, 1, 9200, out var waiting));
        Assert.AreEqual(1, line.Properties.Position.Evaluate(9200, chart.Time).Y);
        Assert.AreEqual(hold.HoldLength, stalled.HoldLength);
        Assert.AreEqual(tap.Head, waiting.Head);
        Assert.AreEqual(mode == SpeedMode.Integral ? 2.25 : 2, tap.Head / SceneMetrics.FlowPerBeat, 1e-9);
        Assert.AreEqual(0.5f, ev.Evaluate(5250).Effects.Single().Progress, 1e-6);
        Assert.IsEmpty(ev.Evaluate(6000).Effects);
        Assert.IsEmpty(ev.Evaluate(10000).Effects);
        Assert.IsTrue(ev.TryEvaluateNote(0, 1, 10200, out var resumed));
        Assert.IsLessThan(waiting.Head, resumed.Head);
    }

    [TestMethod]
    public void EndlessFreeze_UnreachableFutureKeysAndNotesStillHaveBeatDistances()
    {
        var chart = new Chart();
        chart.Tempo.AddKeyframe(new(TimeRef.Beat(2), 0));
        var line = new JudgeLine();
        chart.AddLine(line);
        line.Properties.Rotation.SetAll([new(TimeRef.Beat(0), 0), new(TimeRef.Beat(4), 90)]);
        line.AddNote(new Note(NoteKind.Tap, TimeRef.Beat(3)));
        Assert.AreEqual(45, line.Properties.Rotation.Evaluate(5000, chart.Time));
        var ev = new SceneEvaluator(chart);
        Assert.IsTrue(ev.TryEvaluateNote(0, 0, 5000, out var state));
        Assert.AreEqual(SceneMetrics.FlowPerBeat, state.Head, 1e-9);
        Assert.HasCount(1, ev.Evaluate(5000).Notes);
    }
}
