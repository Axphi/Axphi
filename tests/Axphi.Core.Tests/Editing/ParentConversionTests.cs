using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests.Editing;

/// <summary>设置父级时保持判定线在画面上不动 (同 AE)。</summary>
[TestClass]
public sealed class ParentConversionTests
{
    private static readonly double[] SampleTimes = [0, 250, 500, 1000, 1500, 2000, 3000];

    private static (Chart Chart, JudgeLine Parent, JudgeLine Child) Create(bool illegal = false)
    {
        var chart = new Chart(120) { IsIllegalMode = illegal };
        var parent = new JudgeLine { Name = "P" };
        var child = new JudgeLine { Name = "C" };
        chart.AddLine(parent);
        chart.AddLine(child);
        return (chart, parent, child);
    }

    /// <summary>换父级 (保持位置), 返回执行过的命令。</summary>
    private static (SetParentCommand Command, ParentConversionResult Plan) Reparent(Chart chart, JudgeLine line, JudgeLine? parent, double ms)
    {
        var plan = ParentConversion.Plan(chart, line, parent?.Id, ms);
        var cmd = new SetParentCommand(line, parent?.Id, plan.Old, plan.New);
        cmd.Execute();
        return (cmd, plan);
    }

    private static void AssertSame(Affine2 expected, Affine2 actual, string what, double tol = 1e-9)
    {
        Assert.AreEqual(expected.M11, actual.M11, tol, what + " M11");
        Assert.AreEqual(expected.M12, actual.M12, tol, what + " M12");
        Assert.AreEqual(expected.M21, actual.M21, tol, what + " M21");
        Assert.AreEqual(expected.M22, actual.M22, tol, what + " M22");
        Assert.AreEqual(expected.M31, actual.M31, tol, what + " M31");
        Assert.AreEqual(expected.M32, actual.M32, tol, what + " M32");
    }

    private static Affine2[] Worlds(Chart chart, JudgeLine line) =>
        SampleTimes.Select(t => ParentConversion.WorldAt(chart, line, t)).ToArray();

    private static void AssertWorlds(Affine2[] before, Chart chart, JudgeLine line)
    {
        var after = Worlds(chart, line);
        for (int i = 0; i < before.Length; i++) AssertSame(before[i], after[i], $"t={SampleTimes[i]}");
    }

    [TestMethod]
    public void StaticChild_RotatedParentWithAnchor_StaysInPlace()
    {
        var (chart, parent, child) = Create();
        parent.Properties.Position.InitialValue = new Vec2(3, -1);
        parent.Properties.Rotation.InitialValue = 30;
        parent.Properties.Anchor.InitialValue = new Vec2(1, 2);
        child.Properties.Position.InitialValue = new Vec2(-2, 1.5);
        child.Properties.Rotation.InitialValue = 15;
        child.Properties.Anchor.InitialValue = new Vec2(0.5, -0.25);
        var before = Worlds(chart, child);

        var (_, plan) = Reparent(chart, child, parent, 0);
        Assert.AreEqual(parent.Id, child.ParentId);
        Assert.IsEmpty(plan.Warnings);
        AssertWorlds(before, chart, child);
        // 旋转减去父级的 30°, 锚点不变
        Assert.AreEqual(-15, child.Properties.Rotation.InitialValue, 1e-9);
        Assert.AreEqual(new Vec2(0.5, -0.25), child.Properties.Anchor.InitialValue);
    }

    [TestMethod]
    public void AnimatedChild_StaticParent_WholeAnimationStaysInPlace_IncludingSplitKeyframes()
    {
        var (chart, parent, child) = Create();
        parent.Properties.Position.InitialValue = new Vec2(-4, 2);
        parent.Properties.Rotation.InitialValue = -70;
        var pos = child.Properties.Position;
        pos.Add(new Keyframe<Vec2>(TimeRef.Ms(0), new Vec2(0, 0), Easing.Linear));
        pos.Add(new Keyframe<Vec2>(TimeRef.Ms(1000), new Vec2(3, 1), Easing.Linear) { InValue = new Vec2(2, 2) });
        pos.Add(new Keyframe<Vec2>(TimeRef.Ms(2000), new Vec2(-1, 4), Easing.Linear));
        var rot = child.Properties.Rotation;
        rot.Add(new Keyframe<double>(TimeRef.Ms(0), 0, Easing.Linear));
        rot.Add(new Keyframe<double>(TimeRef.Ms(2000), 720, Easing.Linear));
        var before = Worlds(chart, child);
        var beforeLeft = ParentConversion.WorldAt(chart, child, 999.999);

        Reparent(chart, child, parent, 1500);
        AssertWorlds(before, chart, child);
        AssertSame(beforeLeft, ParentConversion.WorldAt(chart, child, 999.999), "进入值");
        Assert.IsTrue(pos.Keyframes[1].IsSplit);
        // 旋转动画的形状不变 (只加上父级转角的相反数)
        Assert.AreEqual(70, rot.Keyframes[0].Value, 1e-9);
        Assert.AreEqual(790, rot.Keyframes[1].Value, 1e-9);
    }

    [TestMethod]
    public void FlippedParent_LegalMode_ScaleStaysSignOnly()
    {
        var (chart, parent, child) = Create();
        parent.Properties.Scale.InitialValue = new Vec2(-1, 1);
        parent.Properties.Rotation.InitialValue = 40;
        parent.Properties.Position.InitialValue = new Vec2(1, 1);
        parent.Properties.Anchor.InitialValue = new Vec2(-0.5, 0.75);
        child.Properties.Position.InitialValue = new Vec2(2, -3);
        child.Properties.Rotation.InitialValue = 10;
        var rot = child.Properties.Rotation;
        rot.Add(new Keyframe<double>(TimeRef.Ms(0), 10, Easing.Linear));
        rot.Add(new Keyframe<double>(TimeRef.Ms(2000), 100, Easing.Linear));
        var before = Worlds(chart, child);

        Reparent(chart, child, parent, 500);
        AssertWorlds(before, chart, child);
        Assert.IsTrue(SignScale.IsSignOnly(child.Properties.Scale), $"缩放 {child.Properties.Scale.InitialValue}");
        Assert.AreNotEqual(Vec2.One, child.Properties.Scale.InitialValue, "翻转转到子线自己的缩放上");

        // 解除父级: 回到原来的数值 (翻转再翻回来)
        Reparent(chart, child, null, 500);
        AssertWorlds(before, chart, child);
        Assert.AreEqual(Vec2.One, child.Properties.Scale.InitialValue);
        Assert.AreEqual(10, rot.Keyframes[0].Value, 1e-9);
        Assert.AreEqual(100, rot.Keyframes[1].Value, 1e-9);
    }

    [TestMethod]
    public void FlippedParent_PicksFlipAxisThatKeepsRotation()
    {
        var (chart, parent, child) = Create();
        parent.Properties.Scale.InitialValue = new Vec2(-1, 1); // 左右翻转
        chart.SetParent(child, parent.Id);
        var before = Worlds(chart, child);

        Reparent(chart, child, null, 0);
        AssertWorlds(before, chart, child);
        // 子线也左右翻转, 而不是上下翻转再转 180°
        Assert.AreEqual(new Vec2(-1, 1), child.Properties.Scale.InitialValue);
        Assert.AreEqual(0, child.Properties.Rotation.InitialValue, 1e-9);
    }

    [TestMethod]
    public void Chain_Grandparent_AndBackToRoot()
    {
        var (chart, parent, child) = Create();
        var grand = new JudgeLine { Name = "G" };
        chart.AddLine(grand);
        grand.Properties.Position.InitialValue = new Vec2(2, 2);
        grand.Properties.Rotation.InitialValue = 90;
        grand.Properties.Scale.InitialValue = new Vec2(1, -1);
        chart.SetParent(parent, grand.Id);
        parent.Properties.Position.InitialValue = new Vec2(1, 0);
        parent.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Ms(0), 0, Easing.Linear));
        parent.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Ms(2000), 180, Easing.Linear));
        child.Properties.Position.InitialValue = new Vec2(0.3, -0.7);
        child.Properties.Rotation.InitialValue = 5;
        var original = LineTransformState.Of(child);
        var worldAt1000 = ParentConversion.WorldAt(chart, child, 1000);

        Reparent(chart, child, parent, 1000);
        AssertSame(worldAt1000, ParentConversion.WorldAt(chart, child, 1000), "设为父级的时刻");

        // 父级在转, 只保证设置父级的那一刻不动 (同 AE); 再解除父级也在同一时刻换算, 回到原来的数值
        Reparent(chart, child, null, 1000);
        AssertSame(worldAt1000, ParentConversion.WorldAt(chart, child, 1000), "解除父级");
        Assert.AreEqual(original.PositionInitial.X, child.Properties.Position.InitialValue.X, 1e-9);
        Assert.AreEqual(original.PositionInitial.Y, child.Properties.Position.InitialValue.Y, 1e-9);
        Assert.AreEqual(original.RotationInitial, child.Properties.Rotation.InitialValue, 1e-9);
        Assert.AreEqual(original.ScaleInitial, child.Properties.Scale.InitialValue);
    }

    [TestMethod]
    public void ChangeParent_FromOneParentToAnother()
    {
        var (chart, a, child) = Create();
        var b = new JudgeLine { Name = "B" };
        chart.AddLine(b);
        a.Properties.Position.InitialValue = new Vec2(-3, 1);
        a.Properties.Rotation.InitialValue = 45;
        b.Properties.Position.InitialValue = new Vec2(2, -2);
        b.Properties.Scale.InitialValue = new Vec2(1, -1);
        chart.SetParent(child, a.Id);
        child.Properties.Position.Add(new Keyframe<Vec2>(TimeRef.Beat(0), new Vec2(1, 0), Easing.Linear));
        child.Properties.Position.Add(new Keyframe<Vec2>(TimeRef.Beat(4), new Vec2(0, 2), Easing.Linear));
        var before = Worlds(chart, child);

        Reparent(chart, child, b, 0);
        Assert.AreEqual(b.Id, child.ParentId);
        AssertWorlds(before, chart, child);
    }

    [TestMethod]
    public void IllegalMode_UniformScaleParent_ScalesChild()
    {
        var (chart, parent, child) = Create(illegal: true);
        parent.Properties.Scale.InitialValue = new Vec2(2, 2);
        parent.Properties.Rotation.InitialValue = 20;
        child.Properties.Position.InitialValue = new Vec2(1, 1);
        child.Properties.Scale.InitialValue = new Vec2(3, 1.5);
        var before = Worlds(chart, child);

        var (_, plan) = Reparent(chart, child, parent, 0);
        Assert.IsEmpty(plan.Warnings);
        AssertWorlds(before, chart, child);
        Assert.AreEqual(1.5, child.Properties.Scale.InitialValue.X, 1e-9);
        Assert.AreEqual(0.75, child.Properties.Scale.InitialValue.Y, 1e-9);
    }

    [TestMethod]
    public void IllegalMode_NonUniformParent_Warns()
    {
        var (chart, parent, child) = Create(illegal: true);
        parent.Properties.Scale.InitialValue = new Vec2(2, 1);
        parent.Properties.Rotation.InitialValue = 30;
        var (_, plan) = Reparent(chart, child, parent, 0);
        Assert.IsTrue(plan.Warnings.Any(w => w.Contains("不均匀")));
    }

    [TestMethod]
    public void KeyframeExpression_ConvertsStoredConstant_AndWarns()
    {
        var (chart, parent, child) = Create();
        parent.Properties.Position.InitialValue = new Vec2(5, 0);
        child.Properties.Position.Add(new Keyframe<Vec2>(TimeRef.Ms(0), new Vec2(1, 1), Easing.Linear) { ValueExpression = "value + [0, time]" });

        var (_, plan) = Reparent(chart, child, parent, 0);
        var k = child.Properties.Position.Keyframes.Single();
        Assert.AreEqual(new Vec2(-4, 1), k.Value);
        Assert.AreEqual("value + [0, time]", k.ValueExpression);
        Assert.IsTrue(plan.Warnings.Any(w => w.Contains("表达式")));
    }

    [TestMethod]
    public void PropertyExpression_LeavesPropertyAlone_AndWarns()
    {
        var (chart, parent, child) = Create();
        parent.Properties.Position.InitialValue = new Vec2(5, 0);
        parent.Properties.Rotation.InitialValue = 90;
        child.Properties.Position.InitialValue = new Vec2(1, 1);
        child.Properties.Position.ExpressionEnabled = true;
        child.Properties.Position.ExpressionText = "[time, 0]";

        var (_, plan) = Reparent(chart, child, parent, 0);
        Assert.AreEqual(new Vec2(1, 1), child.Properties.Position.InitialValue);
        Assert.AreEqual(-90, child.Properties.Rotation.InitialValue, 1e-9, "其他属性照样换算");
        Assert.IsTrue(plan.Warnings.Any(w => w.Contains("位置带有表达式")));
    }

    [TestMethod]
    public void NotesAndAnchor_Unchanged_NoteWorldPositionKept()
    {
        var (chart, parent, child) = Create();
        parent.Properties.Position.InitialValue = new Vec2(1, 2);
        parent.Properties.Rotation.InitialValue = 135;
        child.Properties.Anchor.InitialValue = new Vec2(0.5, 0.5);
        child.Properties.Position.InitialValue = new Vec2(-1, 0);
        var note = new Note(NoteKind.Tap, TimeRef.Ms(2000));
        note.Properties.Position.InitialValue = new Vec2(1.25, 0);
        child.AddNote(note);
        var eval = new Axphi.Core.Scene.SceneEvaluator(chart);
        Assert.IsTrue(eval.TryEvaluateNote(1, 0, 0, out var before));

        Reparent(chart, child, parent, 0);
        eval.Invalidate();
        Assert.IsTrue(eval.TryEvaluateNote(1, 0, 0, out var after));
        AssertSame(before.World, after.World, "note");
        Assert.AreEqual(new Vec2(1.25, 0), note.Properties.Position.InitialValue);
        Assert.AreEqual(new Vec2(0.5, 0.5), child.Properties.Anchor.InitialValue);
    }

    [TestMethod]
    public void AnimatedAnchor_Warns()
    {
        var (chart, parent, child) = Create();
        parent.Properties.Rotation.InitialValue = 90;
        child.Properties.Anchor.Add(new Keyframe<Vec2>(TimeRef.Ms(0), Vec2.Zero, Easing.Linear));
        child.Properties.Anchor.Add(new Keyframe<Vec2>(TimeRef.Ms(1000), new Vec2(1, 0), Easing.Linear));
        var (_, plan) = Reparent(chart, child, parent, 0);
        Assert.IsTrue(plan.Warnings.Any(w => w.Contains("锚点")));
    }

    [TestMethod]
    public void IdenticalParentTransform_ChangesNothing()
    {
        var (chart, parent, child) = Create();
        child.Properties.Position.InitialValue = new Vec2(0.1, 0.2);
        var plan = ParentConversion.Plan(chart, child, parent.Id, 0);
        Assert.IsNull(plan.New, "父级在原点不动: 数值不用改");
    }

    [TestMethod]
    public void Command_Undo_RestoresParentAndValues()
    {
        var (chart, parent, child) = Create();
        parent.Properties.Position.InitialValue = new Vec2(3, 3);
        parent.Properties.Rotation.InitialValue = 60;
        child.Properties.Position.Add(new Keyframe<Vec2>(TimeRef.Ms(0), new Vec2(1, 0), Easing.Linear));
        child.Properties.Rotation.InitialValue = 12;
        var keys = child.Properties.Position.Keyframes.ToList();
        var stack = new UndoStack();
        var plan = ParentConversion.Plan(chart, child, parent.Id, 0);
        stack.Execute(new SetParentCommand(child, parent.Id, plan.Old, plan.New));
        Assert.AreEqual(parent.Id, child.ParentId);
        Assert.AreNotEqual(12, child.Properties.Rotation.InitialValue);

        stack.Undo();
        Assert.IsNull(child.ParentId);
        Assert.AreEqual(12, child.Properties.Rotation.InitialValue);
        Assert.AreSame(keys[0], child.Properties.Position.Keyframes[0], "撤销后是原来的关键帧");

        stack.Redo();
        Assert.AreEqual(parent.Id, child.ParentId);
        Assert.AreEqual(-48, child.Properties.Rotation.InitialValue, 1e-9);
    }

    [TestMethod]
    public void KeepValuesCommand_OnlyChangesParent()
    {
        var (chart, parent, child) = Create();
        parent.Properties.Position.InitialValue = new Vec2(3, 3);
        child.Properties.Position.InitialValue = new Vec2(1, 0);
        var cmd = new SetParentCommand(child, parent.Id);
        cmd.Execute();
        Assert.AreEqual(new Vec2(1, 0), child.Properties.Position.InitialValue);
        cmd.Undo();
        Assert.IsNull(child.ParentId);
        Assert.AreEqual(new Vec2(1, 0), child.Properties.Position.InitialValue);
    }
}
