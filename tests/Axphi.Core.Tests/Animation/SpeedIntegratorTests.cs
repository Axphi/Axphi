using Axphi.Core.Animation;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests.Animation;

[TestClass]
public sealed class SpeedIntegratorTests
{
    private static readonly RulerGraph Time = new(new TempoMap(120));

    [TestMethod]
    public void Constant_IsSpeedTimesSeconds()
    {
        var s = new SpeedIntegrator(new AnimatedProperty<double>(2));
        Assert.AreEqual(3, s.Distance(500, 2000, Time), 1e-12);
    }

    [TestMethod]
    public void LinearRamp_MatchesAnalytic()
    {
        // 0~1000ms 速度从 0 线性到 2: 面积 = 1
        var speed = new AnimatedProperty<double>();
        speed.Add(new Keyframe<double>(TimeRef.Ms(0), 0));
        speed.Add(new Keyframe<double>(TimeRef.Ms(1000), 2));
        var s = new SpeedIntegrator(speed);

        Assert.AreEqual(1, s.Distance(0, 1000, Time), 1e-12);
        Assert.AreEqual(0.25, s.Distance(0, 500, Time), 1e-12);
        Assert.AreEqual(1 + 2, s.Distance(0, 2000, Time), 1e-12);   // 之后保持 2
        Assert.AreEqual(-0.25, s.Distance(500, 0, Time), 1e-12);
    }

    [TestMethod]
    public void HoldAndEasedSegments()
    {
        var speed = new AnimatedProperty<double>();
        speed.Add(new Keyframe<double>(TimeRef.Ms(0), 1, Easing.Hold));
        speed.Add(new Keyframe<double>(TimeRef.Ms(1000), 3, new PresetEasing(EasingPreset.QuadIn)));
        speed.Add(new Keyframe<double>(TimeRef.Ms(2000), 0));
        var s = new SpeedIntegrator(speed);

        Assert.AreEqual(1, s.Distance(0, 1000, Time), 1e-12);
        // 3 + (0 - 3) * t², 积分 = 3 - 1 = 2
        Assert.AreEqual(2, s.Distance(1000, 2000, Time), 1e-9);
        Assert.AreEqual(3, s.Distance(0, 2000, Time), 1e-9);
    }

    [TestMethod]
    public void RebuildsWhenKeyframesChange()
    {
        var speed = new AnimatedProperty<double>();
        speed.Add(new Keyframe<double>(TimeRef.Ms(0), 1));
        var s = new SpeedIntegrator(speed);
        Assert.AreEqual(1, s.Distance(0, 1000, Time), 1e-12);

        speed.Replace(0, new Keyframe<double>(TimeRef.Ms(0), 4));
        Assert.AreEqual(4, s.Distance(0, 1000, Time), 1e-12);
    }

    [TestMethod]
    public void NegativeSpeed_GivesNegativeDistance()
    {
        var s = new SpeedIntegrator(new AnimatedProperty<double>(-1));
        Assert.AreEqual(-1, s.Distance(0, 1000, Time), 1e-12);
    }
}
