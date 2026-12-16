using Axphi.Core.Animation;
using Axphi.Core.IO;
using Axphi.Core.IO.Rpe;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests.Animation;

/// <summary>双向关键帧: 同一时刻有进入值和离开值, 在这一时刻瞬间跳变。</summary>
[TestClass]
public sealed class SplitKeyframeTests
{
    private static RulerGraph Time(double bpm = 120) => new(new TempoMap(bpm));

    /// <summary>0 →(线性) 第 1000 ms 到达 10, 瞬间跳到 -5 →(线性) 第 2000 ms 到 5。</summary>
    private static AnimatedProperty<double> JumpInMotion()
    {
        var p = new AnimatedProperty<double>();
        p.Add(new Keyframe<double>(TimeRef.Ms(0), 0));
        p.Add(new Keyframe<double>(TimeRef.Ms(1000), -5) { InValue = 10 });
        p.Add(new Keyframe<double>(TimeRef.Ms(2000), 5));
        return p;
    }

    [TestMethod]
    public void Evaluate_ApproachesInValue_ThenOutValueFromTheKeyframeOn()
    {
        var time = Time();
        var p = JumpInMotion();
        Assert.AreEqual(5, p.Evaluate(500, time), 1e-12);
        Assert.AreEqual(10, p.Evaluate(1000 - 1e-6, time), 1e-6);
        Assert.AreEqual(-5, p.Evaluate(1000, time), 1e-12);
        Assert.AreEqual(0, p.Evaluate(1500, time), 1e-12);
        Assert.AreEqual(5, p.Evaluate(3000, time), 1e-12);
    }

    [TestMethod]
    public void Evaluate_FirstKeyframeSplit_InValueBeforeIt()
    {
        var time = Time();
        var p = new AnimatedProperty<double>();
        p.Add(new Keyframe<double>(TimeRef.Ms(1000), 1, Easing.Hold) { InValue = 0 });
        Assert.AreEqual(0, p.Evaluate(500, time));
        Assert.AreEqual(1, p.Evaluate(1000, time));
        Assert.AreEqual(1, p.Evaluate(5000, time));
    }

    [TestMethod]
    public void Evaluate_Vec2_InterpolatesToInValue()
    {
        var time = Time();
        var p = new AnimatedProperty<Vec2>();
        p.Add(new Keyframe<Vec2>(TimeRef.Ms(0), new Vec2(0, 0)));
        p.Add(new Keyframe<Vec2>(TimeRef.Ms(1000), new Vec2(9, 9)) { InValue = new Vec2(2, 4) });
        Assert.AreEqual(new Vec2(1, 2), p.Evaluate(500, time));
        Assert.AreEqual(new Vec2(9, 9), p.Evaluate(1000, time));
    }

    [TestMethod]
    public void MergeSameTime_KeepsEvaluation_BothEasingDirections()
    {
        foreach (var direction in new[] { EasingDirection.ToNext, EasingDirection.FromPrevious })
        {
            var chart = new Chart(120) { EasingDirection = direction };
            var time = chart.Rulers;
            var quad = new PresetEasing(EasingPreset.QuadIn);
            var cubic = new PresetEasing(EasingPreset.CubicOut);
            var pairs = new AnimatedProperty<double>();
            pairs.SetAll(
            [
                new Keyframe<double>(TimeRef.Ms(0), 0, quad),
                new Keyframe<double>(TimeRef.Ms(1000), 10, direction == EasingDirection.ToNext ? Easing.Linear : quad),
                new Keyframe<double>(TimeRef.Ms(1000), -5, direction == EasingDirection.ToNext ? cubic : Easing.Linear),
                new Keyframe<double>(TimeRef.Ms(2000), 5, direction == EasingDirection.ToNext ? Easing.Linear : cubic),
            ]);
            var expected = Enumerable.Range(0, 41).Select(i => pairs.Evaluate(i * 50.0 - 0.001, time)).ToList();

            Assert.IsTrue(KeyframeJumps.Normalize(pairs, time));
            Assert.HasCount(3, pairs.Keyframes);
            var (sorted, _) = pairs.Resolve(time);
            Assert.AreEqual(10.0, sorted[1].InValue);
            Assert.AreEqual(-5, sorted[1].Value);
            for (int i = 0; i <= 40; i++)
                Assert.AreEqual(expected[i], pairs.Evaluate(i * 50.0 - 0.001, time), 1e-9, $"{direction} t={i * 50}");
            Assert.IsFalse(KeyframeJumps.Normalize(pairs, time));
        }
    }

    [TestMethod]
    public void MergeSameTime_EqualValues_PlainKeyframe_DiscreteKeepsLast()
    {
        var time = Time();
        var p = new AnimatedProperty<double>();
        p.SetAll([new Keyframe<double>(TimeRef.Ms(0), 0), new Keyframe<double>(TimeRef.Ms(1000), 3), new Keyframe<double>(TimeRef.Ms(1000), 3, Easing.Hold)]);
        KeyframeJumps.Normalize(p, time);
        Assert.HasCount(2, p.Keyframes);
        Assert.IsFalse(p.Keyframes[1].IsSplit);
        Assert.AreEqual(Easing.Hold, p.Keyframes[1].Easing);

        var kind = new AnimatedProperty<NoteKind>(NoteKind.Tap);
        kind.SetAll([new Keyframe<NoteKind>(TimeRef.Ms(1000), NoteKind.Tap), new Keyframe<NoteKind>(TimeRef.Ms(1000), NoteKind.Flick)]);
        KeyframeJumps.Normalize(kind, time);
        Assert.HasCount(1, kind.Keyframes);
        Assert.IsFalse(kind.Keyframes[0].IsSplit);
        Assert.AreEqual(NoteKind.Flick, kind.Keyframes[0].Value);
    }

    [TestMethod]
    public void SpeedIntegral_UsesInValue()
    {
        var time = Time();
        var speed = new AnimatedProperty<double>(1);
        // 速度 0 →(线性) 1000 ms 时到 2, 跳到 0 并保持
        speed.Add(new Keyframe<double>(TimeRef.Ms(0), 0));
        speed.Add(new Keyframe<double>(TimeRef.Ms(1000), 0, Easing.Hold) { InValue = 2 });
        var integrator = new SpeedIntegrator(speed);
        Assert.AreEqual(1, integrator.Integral(1000, time), 1e-9); // ∫0..1s 2t dt = 1
        Assert.AreEqual(1, integrator.Integral(3000, time), 1e-9);
    }

    [TestMethod]
    public void Axp_RoundTrip_KeepsInValue_OldSameTimePairsMerged()
    {
        var chart = new Chart(120);
        var line = new JudgeLine();
        line.Properties.Rotation.SetAll(JumpInMotion().Keyframes);
        // 旧版导入的写法: 同一时刻两个关键帧
        line.Properties.Opacity.SetAll([
            new Keyframe<double>(TimeRef.Ms(0), 0), new Keyframe<double>(TimeRef.Ms(500), 1), new Keyframe<double>(TimeRef.Ms(500), 0.5)]);
        chart.AddLine(line);

        var copy = AxpFile.CloneChart(chart);
        var rot = copy.Lines[0].Properties.Rotation;
        Assert.HasCount(3, rot.Keyframes);
        Assert.AreEqual(10.0, rot.Keyframes[1].InValue);
        var op = copy.Lines[0].Properties.Opacity;
        Assert.HasCount(2, op.Keyframes);
        Assert.AreEqual(1.0, op.Keyframes[1].InValue);
        Assert.AreEqual(0.5, op.Keyframes[1].Value);
        Assert.AreEqual(0.8, op.Evaluate(400, copy.Rulers), 1e-12);
    }

    [TestMethod]
    public void Rpe_ExportThenImport_KeepsJump()
    {
        var project = new Project { Chart = new Chart(120) };
        var line = new JudgeLine();
        line.Properties.Rotation.SetAll(JumpInMotion().Keyframes);
        project.Chart.AddLine(line);
        var rpe = RpeChartExporter.ToRpe(project, new RpeWarnings());
        var back = RpeChartImporter.Import(rpe).Project.Chart;
        var rot = back.Lines[0].Properties.Rotation;
        var (sorted, times) = rot.Resolve(back.Rulers);
        for (int i = 0; i + 1 < times.Count; i++) Assert.AreNotEqual(times[i], times[i + 1], 1e-6, "同一时刻不应有两个关键帧");
        var time = back.Rulers;
        foreach (double ms in new[] { 0.0, 500, 999.9, 1000, 1500, 2500 })
            Assert.AreEqual(line.Properties.Rotation.Evaluate(ms, project.Chart.Rulers), rot.Evaluate(ms, time), 0.01, $"t={ms}");
        Assert.IsTrue(sorted.Any(k => k.IsSplit));
    }
}
