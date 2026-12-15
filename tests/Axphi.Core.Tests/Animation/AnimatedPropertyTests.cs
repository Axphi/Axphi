using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests.Animation;

[TestClass]
public sealed class AnimatedPropertyTests
{
    private static RulerGraph Time(double bpm = 120) => new(new TempoMap(bpm));

    [TestMethod]
    public void NoKeyframes_ReturnsInitialValue()
    {
        var p = new AnimatedProperty<double>(1) { InitialValue = 3 };
        Assert.AreEqual(3, p.Evaluate(12345, Time()));
        Assert.AreEqual(1, p.DefaultValue);
    }

    [TestMethod]
    public void HoldsOutsideAndInterpolatesBetween()
    {
        var time = Time();
        var p = new AnimatedProperty<double>();
        p.Add(new Keyframe<double>(TimeRef.Ms(1000), 10));
        p.Add(new Keyframe<double>(TimeRef.Ms(2000), 20));

        Assert.AreEqual(10, p.Evaluate(0, time));
        Assert.AreEqual(15, p.Evaluate(1500, time), 1e-12);
        Assert.AreEqual(20, p.Evaluate(5000, time));
    }

    [TestMethod]
    public void EasingBelongsToLeftKeyframe()
    {
        var time = Time();
        var p = new AnimatedProperty<double>();
        p.Add(new Keyframe<double>(TimeRef.Ms(0), 0, new PresetEasing(EasingPreset.QuadIn)));
        p.Add(new Keyframe<double>(TimeRef.Ms(100), 100, Easing.Hold));
        p.Add(new Keyframe<double>(TimeRef.Ms(200), 0));

        Assert.AreEqual(25, p.Evaluate(50, time), 1e-9);
        Assert.AreEqual(100, p.Evaluate(199, time)); // hold
        Assert.AreEqual(0, p.Evaluate(200, time));
    }

    [TestMethod]
    public void Vec2_Interpolates()
    {
        var time = Time();
        var p = new AnimatedProperty<Vec2>();
        p.Add(new Keyframe<Vec2>(TimeRef.Ms(0), new Vec2(0, 0)));
        p.Add(new Keyframe<Vec2>(TimeRef.Ms(100), new Vec2(10, -4)));
        Assert.AreEqual(new Vec2(5, -2), p.Evaluate(50, time));
    }

    [TestMethod]
    public void DiscreteValues_Step()
    {
        var time = Time();
        var p = new AnimatedProperty<NoteKind>(NoteKind.Tap);
        p.Add(new Keyframe<NoteKind>(TimeRef.Ms(0), NoteKind.Tap));
        p.Add(new Keyframe<NoteKind>(TimeRef.Ms(100), NoteKind.Flick));
        Assert.AreEqual(NoteKind.Tap, p.Evaluate(99.9, time));
        Assert.AreEqual(NoteKind.Flick, p.Evaluate(100, time));
    }

    [TestMethod]
    public void ResortsWhenTempoChanges()
    {
        // 拍 2 的关键帧和 T0:1500 的关键帧: 120BPM 时拍 2 = 1000ms 在前; 60BPM 时拍 2 = 2000ms 在后
        var tempo = new TempoMap(120);
        var time = new RulerGraph(tempo);
        var p = new AnimatedProperty<double>();
        p.Add(new Keyframe<double>(TimeRef.Ms(1500), 1));
        p.Add(new Keyframe<double>(TimeRef.Beat(2), 2));

        Assert.AreEqual(2, p.Resolve(time).Keyframes[0].Value);
        Assert.AreEqual(1, p.Evaluate(1600, time));

        tempo.InitialBpm = 60;
        Assert.AreEqual(1, p.Resolve(time).Keyframes[0].Value);
        Assert.AreEqual(2, p.Evaluate(2100, time));
    }

    [TestMethod]
    public void SameTime_LaterAddedWins()
    {
        var time = Time();
        var p = new AnimatedProperty<double>();
        p.Add(new Keyframe<double>(TimeRef.Ms(100), 1));
        p.Add(new Keyframe<double>(TimeRef.Beat(0.2), 2)); // 0.2 拍 = 100ms
        Assert.AreEqual(2, p.Evaluate(100, time));
        Assert.AreEqual(1, p.Evaluate(99, time));
    }
}
