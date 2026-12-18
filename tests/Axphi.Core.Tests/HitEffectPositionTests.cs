using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Scene;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests;

/// <summary>打击特效的位置 = 打击 (或按住判定) 时 note 头在画面上的位置, 不管锚点模式、角度、缩放、判定线变换。</summary>
[TestClass]
public sealed class HitEffectPositionTests
{
    private const double Eps = 1e-6;

    private static Keyframe<double> Kf(double ms, double value) => new(TimeRef.Ms(ms), value, Easing.Linear);

    /// <summary>父线 (平移、旋转) 下的子线 (平移、旋转、锚点、翻转), 子线上一个 note。</summary>
    private static (Chart Chart, JudgeLine Line, SceneEvaluator Eval) Create(bool illegal)
    {
        var chart = new Chart(120) { IsIllegalMode = illegal };
        var parent = new JudgeLine { Name = "P" };
        parent.Properties.Position.InitialValue = new Vec2(-1.2, 0.8);
        parent.Properties.Rotation.InitialValue = 20;
        chart.AddLine(parent);
        var line = new JudgeLine { Name = "L" };
        line.Properties.Position.InitialValue = new Vec2(2, -0.5);
        line.Properties.Anchor.InitialValue = new Vec2(0.4, 0.3);
        line.Properties.Rotation.SetAll([Kf(0, -30), Kf(4000, 50)]);
        line.Properties.Scale.InitialValue = illegal ? new Vec2(1.5, -0.8) : new Vec2(-1, 1);
        chart.AddLine(line);
        chart.SetParent(line, parent.Id);
        return (chart, line, new SceneEvaluator(chart));
    }

    private static Note AddNote(JudgeLine line, NoteKind kind, NoteAnchorMode mode, double rotation, double hitMs, double? endMs = null)
    {
        var note = new Note(kind, TimeRef.Ms(hitMs)) { AnchorMode = mode };
        if (endMs is { } e) note.HoldEnd = TimeRef.Ms(e);
        var p = note.Properties;
        p.Position.InitialValue = new Vec2(1.5, 0.7);
        p.Anchor.InitialValue = new Vec2(0.3, -0.2);
        p.Rotation.InitialValue = rotation;
        p.Scale.InitialValue = new Vec2(1.3, 0.6); // 只在非法模式里起作用
        p.Speed.InitialValue = 1.7;
        line.AddNote(note);
        return note;
    }

    /// <summary>note 头 (局部原点) 在 <paramref name="ms"/> 时的世界坐标。</summary>
    private static Vec2 HeadWorld(SceneEvaluator eval, double ms)
    {
        Assert.IsTrue(eval.TryEvaluateNote(1, 0, ms, out var st), $"note 在 {ms}ms 时应该还在");
        return st.World.Transform(Vec2.Zero);
    }

    /// <summary>本帧中进度为 0 (刚在这一刻触发) 的那个特效。</summary>
    private static Vec2 EffectAt(SceneEvaluator eval, double ms)
    {
        var e = eval.Evaluate(ms).Effects.Single(e => e.Progress == 0);
        return new Vec2(e.X, e.Y);
    }

    private static void AssertNear(Vec2 expected, Vec2 actual, string what)
    {
        Assert.AreEqual(expected.X, actual.X, 1e-4, $"{what}: x, 期望 {expected}, 实际 {actual}");
        Assert.AreEqual(expected.Y, actual.Y, 1e-4, $"{what}: y, 期望 {expected}, 实际 {actual}");
    }

    public static IEnumerable<object[]> Cases()
    {
        foreach (var mode in new[] { NoteAnchorMode.Self, NoteAnchorMode.LandingPoint, NoteAnchorMode.LineCenter })
            foreach (double rot in new[] { 0.0, 45, -120 })
                foreach (bool illegal in new[] { false, true })
                    yield return [mode, rot, illegal];
    }

    [TestMethod]
    [DynamicData(nameof(Cases))]
    public void Tap_EffectAtHeadWhenHit(NoteAnchorMode mode, double rotation, bool illegal)
    {
        var (_, line, eval) = Create(illegal);
        AddNote(line, NoteKind.Tap, mode, rotation, 1000);
        // 打击前一瞬间 note 的头 (下落距离趋于 0) 就是打击特效的位置
        AssertNear(HeadWorld(eval, 1000 - Eps), EffectAt(eval, 1000), $"{mode} {rotation}°");
    }

    [TestMethod]
    [DynamicData(nameof(Cases))]
    public void Hold_EffectsFollowHeadWhileHolding(NoteAnchorMode mode, double rotation, bool illegal)
    {
        var (_, line, eval) = Create(illegal);
        var note = AddNote(line, NoteKind.Hold, mode, rotation, 1000, 3000);
        // 按住期间位置、角度、锚点还在动: 每半拍的特效跟着头走
        note.Properties.Rotation.SetAll([Kf(1000, rotation), Kf(3000, rotation + 90)]);
        note.Properties.Position.SetAll([new(TimeRef.Ms(1000), new Vec2(1.5, 0.7), Easing.Linear), new(TimeRef.Ms(3000), new Vec2(-2, 0.1), Easing.Linear)]);
        eval.Invalidate();

        AssertNear(HeadWorld(eval, 1000 - Eps), EffectAt(eval, 1000), $"{mode} {rotation}° 打击");
        foreach (double t in new[] { 1250.0, 1500, 2250, 2750 })
            AssertNear(HeadWorld(eval, t), EffectAt(eval, t), $"{mode} {rotation}° {t}ms");
    }

    [TestMethod]
    public void LineCenterAnchor_RotatedNote_EffectAtRotatedPosition()
    {
        // 判定线在原点不动; note 在 (2, 0), 绕判定线中心转 90° → 打在 (0, 2), 而不是 (2, 0)
        var chart = new Chart(120);
        var line = new JudgeLine { Name = "L" };
        chart.AddLine(line);
        var note = new Note(NoteKind.Tap, TimeRef.Ms(1000)) { AnchorMode = NoteAnchorMode.LineCenter };
        note.Properties.Position.InitialValue = new Vec2(2, 0);
        note.Properties.Rotation.InitialValue = 90;
        line.AddNote(note);
        var eval = new SceneEvaluator(chart);

        AssertNear(new Vec2(0, 2), EffectAt(eval, 1000), "线中心 90°");
    }
}
