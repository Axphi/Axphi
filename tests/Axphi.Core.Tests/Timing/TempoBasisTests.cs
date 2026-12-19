using Axphi.Core.Animation;
using Axphi.Core.IO;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests.Timing;

[TestClass]
public sealed class TempoBasisTests
{
    private static TempoKeyframe Down(TempoBasis basis, Easing? curve = null) =>
        new(TimeRef.Beat(0), 150) { Basis = basis, Easing = curve ?? Easing.Linear };

    [TestMethod]
    public void Seconds_EqualTimeSteps_BothAnchorKinds_RoundTrip()
    {
        foreach (var end in new[] { TimeRef.Beat(4), TimeRef.Ms(3200) })
        {
            var project = new Project();
            project.Chart.Tempo.SetKeyframes([Down(TempoBasis.Seconds), new(end, 0)]);
            using var stream = new MemoryStream();
            AxpFile.Save(project, stream);
            stream.Position = 0;
            var map = AxpFile.Load(stream).Chart.Tempo;
            var ramp = map.Ramps.Single();
            Assert.AreEqual(TempoBasis.Seconds, ramp.From.Basis);
            Assert.IsEmpty(map.Issues);
            Assert.AreEqual(3200, ramp.EndMs, 1e-8);
            for (int i = 0; i <= 16; i++)
            {
                double u = i / 16d;
                Assert.AreEqual(200 * i, ramp.BoundaryMs[i], 1e-8);
                Assert.AreEqual(4 * (2 * u - u * u), ramp.BoundaryBeat(i), 1e-8);
                Assert.AreEqual(200 * i, map.BeatToMs(ramp.BoundaryBeat(i)), 1e-8);
            }
            Assert.AreEqual(75, map.CurveAtMs(1600), 1e-8);
            Assert.AreEqual(0, map.CurveAtMs(3200));
        }
    }

    [TestMethod]
    public void BeatLinearZero_FallsBackWithoutOverwritingKeys_AndRecovers()
    {
        var map = new TempoMap();
        var down = Down(TempoBasis.Beat);
        map.SetKeyframes([down, new(TimeRef.Beat(4), 0) { Easing = Easing.Linear }, new(TimeRef.Beat(8), 150)]);
        Assert.HasCount(2, map.Issues);
        Assert.IsTrue(map.Ramps.All(r => r.Basis == TempoBasis.Seconds && r.From.Basis == TempoBasis.Beat));
        Assert.AreEqual(0, map.CurveAtMs(map.BeatToMs(4)));
        Assert.IsGreaterThan(0, map.BpmAtMs(map.BeatToMs(4)));
        Assert.AreEqual(6400, map.BeatToMs(8), 1e-8);
        Assert.IsEmpty(map.Freezes);
        map.ReplaceKeyframe(1, map.Keyframes[1] with { Bpm = 60 });
        Assert.IsEmpty(map.Issues);
        Assert.AreEqual(TempoBasis.Beat, map.Ramps[0].Basis);
    }

    [TestMethod]
    public void ApproachingZero_StillUsesTheOriginalBeatCurve()
    {
        var map = new TempoMap();
        const double to = 0.000001;
        map.SetKeyframes([Down(TempoBasis.Beat), new(TimeRef.Beat(4), to)]);
        Assert.IsEmpty(map.Issues);
        Assert.AreEqual(240000 * Math.Log(150 / to) / (150 - to), map.BeatToMs(4), 1e-6);
        Assert.AreEqual(to, map.CurveAtMs(map.BeatToMs(4)));
    }

    [TestMethod]
    public void InsertingOnBlueBar_InheritsBasisOnBothSides()
    {
        var chart = new Chart();
        var map = chart.Tempo;
        map.SetKeyframes([Down(TempoBasis.Seconds), new(TimeRef.Beat(4), 0)]);
        var inserted = chart.TempoProperty.CreateKeyframe(TimeRef.Beat(3), 75d, Easing.Linear);
        chart.TempoProperty.AddKeyframe(inserted);
        Assert.HasCount(2, map.Ramps);
        Assert.IsTrue(map.Ramps.All(r => r.From.Basis == TempoBasis.Seconds));
        Assert.IsEmpty(map.Issues);
        Assert.AreEqual(3200, map.BeatToMs(4), 1e-8);
    }

    [TestMethod]
    public void SquareRoot_ReachesZeroOnBeats()
    {
        var map = new TempoMap();
        map.SetKeyframes([Down(TempoBasis.Beat, new MathEasing("sqrt(1-x)")), new(TimeRef.Beat(4), 0)]);
        Assert.IsEmpty(map.Issues);
        Assert.AreEqual(3200, map.BeatToMs(4), 0.01);
        Assert.AreEqual(1600, map.BeatToMs(3), 0.01);
    }

    [TestMethod]
    public void MixedAnchors_ChangingRateDoesNotSwapKeys()
    {
        var map = new TempoMap(120);
        var a = new TempoKeyframe(TimeRef.Beat(4), 120);
        var b = new TempoKeyframe(TimeRef.Ms(3000), 160);
        map.SetKeyframes([b, a]);
        Assert.IsEmpty(map.Issues);
        map.InitialBpm = 60;
        Assert.AreSame(b, map.Issues.Single().Key);
        Assert.IsTrue(map.Issues[0].IsError);
        Assert.AreEqual(4000, map.BeatToMs(4));
        map.InitialBpm = 120;
        Assert.IsEmpty(map.Issues);
    }
}
