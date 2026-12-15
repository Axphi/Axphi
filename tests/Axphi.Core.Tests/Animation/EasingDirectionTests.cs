using Axphi.Core.Animation;
using Axphi.Core.IO;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests.Animation;

[TestClass]
public sealed class EasingDirectionTests
{
    private static AnimatedProperty<double> Prop()
    {
        // 第一个关键帧定格, 第二个线性: 向后时 0~1000 定格, 向前时 0~1000 线性
        var p = new AnimatedProperty<double>();
        p.Add(new Keyframe<double>(TimeRef.Ms(0), 0, Easing.Hold));
        p.Add(new Keyframe<double>(TimeRef.Ms(1000), 2, Easing.Linear));
        return p;
    }

    [TestMethod]
    public void Value_UsesOutgoingOrIncomingEasing()
    {
        var time = new RulerGraph(new TempoMap(120));
        var p = Prop();
        Assert.AreEqual(0, p.Evaluate(500, time), 1e-12);
        time.EasingDirection = EasingDirection.FromPrevious;
        Assert.AreEqual(1, p.Evaluate(500, time), 1e-12);
    }

    [TestMethod]
    public void SpeedIntegral_FollowsDirection_AndInvalidatesCache()
    {
        var time = new RulerGraph(new TempoMap(120));
        var s = new SpeedIntegrator(Prop());
        Assert.AreEqual(0, s.Distance(0, 1000, time), 1e-12);
        long v = time.Version;
        time.EasingDirection = EasingDirection.FromPrevious;
        Assert.AreNotEqual(v, time.Version);
        Assert.AreEqual(1, s.Distance(0, 1000, time), 1e-12); // 0→2 线性, 面积 1
    }

    [TestMethod]
    public void RoundTrip_PreservesDirection()
    {
        var chart = new Chart(120) { EasingDirection = EasingDirection.FromPrevious };
        using var ms = new MemoryStream();
        AxpFile.Save(new Project { Chart = chart }, ms);
        ms.Position = 0;
        Assert.AreEqual(EasingDirection.FromPrevious, AxpFile.Load(ms).Chart.EasingDirection);
    }
}
