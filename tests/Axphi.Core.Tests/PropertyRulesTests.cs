using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests;

/// <summary>编辑约束: 不透明度 0~1, 合法模式下判定线缩放只能 ±1 且关键帧定格。</summary>
[TestClass]
public sealed class PropertyRulesTests
{
    [TestMethod]
    public void Roles_AreAssigned()
    {
        var line = new JudgeLine();
        var note = new Note();
        Assert.AreEqual(PropertyRole.LineScale, ((IAnimatedProperty)line.Properties.Scale).Role);
        Assert.AreEqual(PropertyRole.Opacity, ((IAnimatedProperty)line.Properties.Opacity).Role);
        Assert.AreEqual(PropertyRole.Rotation, ((IAnimatedProperty)line.Properties.Rotation).Role);
        Assert.AreEqual(PropertyRole.NoteScale, ((IAnimatedProperty)note.Properties.Scale).Role);
        Assert.AreEqual(PropertyRole.Opacity, ((IAnimatedProperty)note.Properties.Opacity).Role);
        Assert.AreEqual(PropertyRole.LinePosition, ((IAnimatedProperty)line.Properties.Position).Role);
        Assert.AreEqual(PropertyRole.Anchor, ((IAnimatedProperty)line.Properties.Anchor).Role);
        Assert.AreEqual(PropertyRole.NotePosition, ((IAnimatedProperty)note.Properties.Position).Role);
        Assert.AreEqual(PropertyRole.Anchor, ((IAnimatedProperty)note.Properties.Anchor).Role);
        Assert.AreEqual(PropertyRole.Rotation, ((IAnimatedProperty)note.Properties.Rotation).Role);
        Assert.AreEqual(PropertyRole.LineSpeed, ((IAnimatedProperty)line.Properties.Speed).Role);
        Assert.AreEqual(PropertyRole.None, ((IAnimatedProperty)note.Properties.Speed).Role, "note 的速度倍率不换算");
        Assert.IsFalse(PropertyCatalog.Line.Single(p => p.Id == "scale").IsIllegal, "判定线缩放在合法模式下也显示");
        Assert.IsTrue(PropertyCatalog.Note.Single(p => p.Id == "scale").IsIllegal, "note 缩放仍是非法属性");
    }

    [TestMethod]
    public void SignSnapping()
    {
        Assert.AreEqual(new Vec2(-1, 1), SignScale.Snap(new Vec2(-0.01, 0)));
        Assert.AreEqual(new Vec2(1, -1), SignScale.Snap(new Vec2(2.5, -3)));
        Assert.AreEqual(1, SignScale.Sign(0));
        Assert.IsTrue(SignScale.IsSign(new Vec2(-1, 1)));
        Assert.IsFalse(SignScale.IsSign(new Vec2(-1, 0.5)));
    }

    [TestMethod]
    public void Constrain_OpacityClamped_ScaleSnappedOnlyInLegalMode()
    {
        var line = new JudgeLine();
        IAnimatedProperty opacity = line.Properties.Opacity, scale = line.Properties.Scale, pos = line.Properties.Position;
        Assert.AreEqual(0.0, PropertyRules.Constrain(opacity, false, -0.545));
        Assert.AreEqual(1.0, PropertyRules.Constrain(opacity, true, 1.7));
        Assert.AreEqual(0.25, PropertyRules.Constrain(opacity, false, 0.25));
        Assert.AreEqual(new Vec2(-1, 1), PropertyRules.Constrain(scale, false, new Vec2(-0.3, 0.7)));
        Assert.AreEqual(new Vec2(-0.3, 0.7), PropertyRules.Constrain(scale, true, new Vec2(-0.3, 0.7)));
        Assert.AreEqual(new Vec2(-5, 9), PropertyRules.Constrain(pos, false, new Vec2(-5, 9)));
        // note 缩放不受合法模式的 ±1 约束
        IAnimatedProperty noteScale = new Note().Properties.Scale;
        Assert.AreEqual(new Vec2(0.5, 2), PropertyRules.Constrain(noteScale, false, new Vec2(0.5, 2)));
    }

    [TestMethod]
    public void NewKeyframes_HoldForLegalScale()
    {
        var line = new JudgeLine();
        IAnimatedProperty scale = line.Properties.Scale, rot = line.Properties.Rotation;
        var k = PropertyRules.CreateKeyframe(scale, false, TimeRef.Beat(1), new Vec2(-0.5, 1), Easing.Linear);
        Assert.IsInstanceOfType<HoldEasing>(k.Easing);
        Assert.AreEqual(new Vec2(-1, 1), k.BoxedValue);
        Assert.IsInstanceOfType<LinearEasing>(PropertyRules.CreateKeyframe(scale, true, TimeRef.Beat(1), new Vec2(0.5, 1), Easing.Linear).Easing);
        Assert.IsInstanceOfType<LinearEasing>(PropertyRules.CreateKeyframe(rot, false, TimeRef.Beat(1), 5.0, Easing.Linear).Easing);
        Assert.IsFalse(PropertyRules.AllowsEasing(scale, false));
        Assert.IsTrue(PropertyRules.AllowsEasing(scale, true));
    }

    [TestMethod]
    public void IsSignOnly()
    {
        var p = new AnimatedProperty<Vec2>(Vec2.One);
        Assert.IsTrue(SignScale.IsSignOnly(p));
        p.InitialValue = new Vec2(0.5, 1);
        Assert.IsFalse(SignScale.IsSignOnly(p));
        p.SetAll([new Keyframe<Vec2>(TimeRef.Beat(0), Vec2.One, Easing.Hold), new Keyframe<Vec2>(TimeRef.Beat(1), new Vec2(-1, 1), Easing.Hold)]);
        Assert.IsTrue(SignScale.IsSignOnly(p), "定格的 ±1 关键帧");
        p.SetAll([new Keyframe<Vec2>(TimeRef.Beat(0), Vec2.One), new Keyframe<Vec2>(TimeRef.Beat(1), new Vec2(-1, 1))]);
        Assert.IsFalse(SignScale.IsSignOnly(p), "线性插值会经过 0");
    }
}
