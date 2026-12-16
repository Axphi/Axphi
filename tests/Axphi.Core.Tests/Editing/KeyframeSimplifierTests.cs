using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests.Editing;

[TestClass]
public sealed class KeyframeSimplifierTests
{
    private const double U = KeyframeSimplifier.UnitBeats;

    [TestMethod]
    public void MergeUnitRamps_RemovesRampStart_KeepsValuesAtEveryUnit_Undoable()
    {
        var chart = new Chart(120);
        var line = new JudgeLine();
        chart.AddLine(line);
        var rot = line.Properties.Rotation;
        rot.Add(new Keyframe<double>(TimeRef.Beat(0), 0));                         // 不变到 1 拍
        rot.Add(new Keyframe<double>(TimeRef.Beat(1), 0));                         // 1 单位线性斜坡 → 可合并
        rot.Add(new Keyframe<double>(TimeRef.Beat(1 + U), 10, new PresetEasing(EasingPreset.CubicOut)));
        rot.Add(new Keyframe<double>(TimeRef.Beat(2), 0));                         // 2 单位的斜坡: 不合并
        rot.Add(new Keyframe<double>(TimeRef.Beat(2 + 2 * U), 5));
        rot.Add(new Keyframe<double>(TimeRef.Beat(3), 7));                         // 前一帧不同值的 1 单位斜坡: 不合并
        rot.Add(new Keyframe<double>(TimeRef.Beat(3 + U), 9));
        var rulers = chart.Rulers;
        double[] Units() => Enumerable.Range(0, 4 * 32 + 1)
            .Select(i => (double)((IAnimatedProperty)rot).EvaluateBoxed(rulers.ToMs(TimeRef.Beat(i * U)), rulers)).ToArray();
        var before = Units();

        var changes = KeyframeSimplifier.MergeUnitRamps(rot, rulers);
        Assert.HasCount(2, changes);
        var history = new UndoStack();
        history.Execute(new KeyframesCommand("合并", changes));

        Assert.HasCount(6, rot.Keyframes);
        Assert.AreEqual(Easing.Hold, rot.Keyframes[0].Easing);
        Assert.AreEqual(TimeRef.Beat(1 + U), rot.Keyframes[1].Time);
        CollectionAssert.AreEqual(before, Units());
        // 1 单位之内从斜坡变成在终点跳变
        Assert.AreEqual(0, (double)((IAnimatedProperty)rot).EvaluateBoxed(rulers.ToMs(TimeRef.Beat(1 + U / 2)), rulers), 1e-9);

        history.Undo();
        Assert.HasCount(7, rot.Keyframes);
        Assert.AreEqual(Easing.Linear, rot.Keyframes[0].Easing);
    }

    [TestMethod]
    public void MergeUnitRamps_OnlyFilter_AndVec2()
    {
        var chart = new Chart(120);
        var line = new JudgeLine();
        chart.AddLine(line);
        var pos = line.Properties.Position;
        pos.Add(new Keyframe<Axphi.Core.Mathematics.Vec2>(TimeRef.Beat(0), new(1, 2)));
        var c = new Keyframe<Axphi.Core.Mathematics.Vec2>(TimeRef.Beat(1), new(1, 2));
        pos.Add(c);
        pos.Add(new Keyframe<Axphi.Core.Mathematics.Vec2>(TimeRef.Beat(1 + U), new(3, 2)));
        Assert.IsEmpty(KeyframeSimplifier.MergeUnitRamps(pos, chart.Rulers, k => false));
        Assert.HasCount(2, KeyframeSimplifier.MergeUnitRamps(pos, chart.Rulers, k => ReferenceEquals(k, c)));
    }
}
