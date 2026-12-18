using System.Numerics;
using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Scene;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests;

[TestClass]
public sealed class SceneEvaluatorTests
{
    private const double Flow = SceneMetrics.FlowPerSecond;

    private static (Chart Chart, JudgeLine Line, SceneEvaluator Eval) Create()
    {
        var chart = new Chart(120);
        var line = new JudgeLine { Name = "L" };
        chart.AddLine(line);
        return (chart, line, new SceneEvaluator(chart));
    }

    private static Vector2 NoteWorldPos(SceneFrame f, int i) => Vector2.Transform(Vector2.Zero, f.NoteWorld(f.Notes[i]));

    private static void AssertNear(double x, double y, Vector2 p, double tol = 1e-3)
    {
        Assert.AreEqual(x, p.X, tol, $"x of {p}");
        Assert.AreEqual(y, p.Y, tol, $"y of {p}");
    }

    /// <summary>
    /// 删除前面的判定线、求值、撤销 (线插回前面, 线比上次准备时多) 再求值: 沿用上次准备结果时不能按下标越界 (以前在这里抛异常, 程序退出)。
    /// </summary>
    [TestMethod]
    public void UndoRemoveLine_InsertedBeforeUnchangedLines_EvaluatesAgain()
    {
        var chart = new Chart(120);
        var first = new JudgeLine { Name = "1" };
        var second = new JudgeLine { Name = "2" };
        chart.AddLine(first);
        chart.AddLine(second);
        first.AddNote(new Note(NoteKind.Tap, TimeRef.Ms(1000)));
        second.AddNote(new Note(NoteKind.Tap, TimeRef.Ms(1500)));
        var eval = new SceneEvaluator(chart);
        Assert.HasCount(2, eval.Evaluate(0).Notes);

        var stack = new UndoStack();
        stack.Execute(new RemoveLineCommand(chart, first));
        eval.Invalidate();
        Assert.HasCount(1, eval.Evaluate(0).Notes);

        stack.Undo();
        eval.Invalidate();
        var f = eval.Evaluate(0);
        Assert.HasCount(2, f.Lines);
        Assert.HasCount(2, f.Notes);
        CollectionAssert.AreEquivalent(new[] { 0, 1 }, f.Notes.Select(n => n.LineIndex).ToArray());
    }

    [TestMethod]
    public void RealtimeNote_FallsTowardLine_DisappearsAfterHit()
    {
        var (_, line, eval) = Create();
        line.AddNote(new Note(NoteKind.Tap, TimeRef.Ms(1000)));

        var f = eval.Evaluate(0);
        Assert.HasCount(1, f.Notes);
        AssertNear(0, Flow, NoteWorldPos(f, 0));

        f = eval.Evaluate(500);
        AssertNear(0, Flow / 2, NoteWorldPos(f, 0));

        Assert.IsEmpty(eval.Evaluate(1000).Notes);
    }

    [TestMethod]
    public void LineTransform_RotatesAroundAnchor_AndInheritsParent()
    {
        var (chart, line, eval) = Create();
        line.Properties.Position.InitialValue = new Vec2(2, 1);
        line.Properties.Rotation.InitialValue = 90; // 逆时针
        line.AddNote(new Note(NoteKind.Tap, TimeRef.Ms(500)));

        var child = new JudgeLine { Name = "child" };
        child.Properties.Position.InitialValue = new Vec2(1, 0);
        chart.AddLine(child);
        chart.SetParent(child, line.Id);
        eval.Invalidate();

        var f = eval.Evaluate(0);
        // note 在线的局部 (0, 2.7), 逆时针转 90° 得 (-2.7, 0), 再平移
        AssertNear(2 - Flow / 2, 1, NoteWorldPos(f, 0));
        // 子线原点: 局部 (1,0) 在父线里转 90° 得 (0,1), 加父线位置
        AssertNear(2, 2, Vector2.Transform(Vector2.Zero, f.Lines[1].World));
    }

    [TestMethod]
    public void LineAnchor_IsReportedInLocalSpace_AndMapsToWorld()
    {
        var (_, line, eval) = Create();
        line.Properties.Position.InitialValue = new Vec2(2, 1);
        line.Properties.Anchor.InitialValue = new Vec2(1, 0);
        line.Properties.Rotation.InitialValue = 90;

        var l = eval.Evaluate(0).Lines[0];
        Assert.AreEqual(new Vector2(1, 0), l.Anchor);
        // 绕锚点旋转, 锚点自身不动, 只被平移
        AssertNear(3, 1, Vector2.Transform(l.Anchor, l.World));
    }

    [TestMethod]
    public void IntegralMode_UsesSpeedIntegral()
    {
        var (_, line, eval) = Create();
        line.SpeedMode = SpeedMode.Integral;
        line.Properties.Speed.Add(new Keyframe<double>(TimeRef.Ms(0), 1, Easing.Hold));
        line.Properties.Speed.Add(new Keyframe<double>(TimeRef.Ms(1000), 2, Easing.Hold));
        line.AddNote(new Note(NoteKind.Tap, TimeRef.Ms(1500)));

        // 0→1000 速度 1, 1000→1500 速度 2: 共 2 秒·速度
        AssertNear(0, Flow * 2, NoteWorldPos(eval.Evaluate(0), 0));
    }

    [TestMethod]
    public void Hold_HeadStaysOnLineWhileHolding()
    {
        var (_, line, eval) = Create();
        line.AddNote(new Note(NoteKind.Hold, TimeRef.Ms(1000)) { HoldEnd = TimeRef.Ms(3000) });

        var f = eval.Evaluate(0);
        Assert.AreEqual(Flow * 2, f.Notes[0].HoldLength, 1e-3); // 头在 5.4, 尾在 16.2
        Assert.IsTrue(f.Notes[0].Flags.HasFlag(NoteVisualFlags.Hold));

        f = eval.Evaluate(2000);
        Assert.HasCount(1, f.Notes);
        Assert.IsTrue(f.Notes[0].Flags.HasFlag(NoteVisualFlags.Holding));
        AssertNear(0, 0, NoteWorldPos(f, 0));
        Assert.AreEqual(Flow, f.Notes[0].HoldLength, 1e-3);

        Assert.IsEmpty(eval.Evaluate(3000).Notes);
    }

    [TestMethod]
    public void NegativeSpeed_ComesFromBelow()
    {
        var (_, line, eval) = Create();
        var note = new Note(NoteKind.Tap, TimeRef.Ms(1000));
        note.Properties.Speed.InitialValue = -1;
        line.AddNote(note);

        var f = eval.Evaluate(0);
        Assert.IsTrue(f.Notes[0].Flags.HasFlag(NoteVisualFlags.Below));
        AssertNear(0, -Flow, NoteWorldPos(f, 0));
    }

    [TestMethod]
    public void AnchorModes_PivotForNoteRotation()
    {
        var (_, line, eval) = Create();
        var self = new Note(NoteKind.Tap, TimeRef.Ms(1000)) { AnchorMode = NoteAnchorMode.Self };
        var landing = new Note(NoteKind.Tap, TimeRef.Ms(1000)) { AnchorMode = NoteAnchorMode.LandingPoint };
        foreach (var n in new[] { self, landing })
        {
            n.Properties.Position.InitialValue = new Vec2(1, 0);
            n.Properties.Rotation.InitialValue = 90;
            line.AddNote(n);
        }

        var f = eval.Evaluate(0);
        var bySelf = f.Notes.Single(n => n.NoteIndex == 0);
        var byLanding = f.Notes.Single(n => n.NoteIndex == 1);
        // 绕自身转: 位置不变
        AssertNear(1, Flow, Vector2.Transform(Vector2.Zero, f.NoteWorld(bySelf)));
        // 绕落点 (1,0) 转 90°: (1, 5.4) → (1 - 5.4, 0)
        AssertNear(1 - Flow, 0, Vector2.Transform(Vector2.Zero, f.NoteWorld(byLanding)));
    }

    [TestMethod]
    public void NoteVisual_Anchor_FollowsAnchorMode()
    {
        var (_, line, eval) = Create();
        line.Properties.Position.InitialValue = new Vec2(3, -1);
        var modes = new[] { NoteAnchorMode.Self, NoteAnchorMode.LandingPoint, NoteAnchorMode.LineCenter };
        foreach (var m in modes)
        {
            var n = new Note(NoteKind.Tap, TimeRef.Ms(1000)) { AnchorMode = m };
            n.Properties.Position.InitialValue = new Vec2(1, 0.5);
            n.Properties.Anchor.InitialValue = new Vec2(0.25, 0);
            line.AddNote(n);
        }

        var f = eval.Evaluate(0);
        Vector2 World(int i)
        {
            var v = f.Notes.Single(n => n.NoteIndex == i);
            return Vector2.Transform(v.Anchor, f.Lines[v.LineIndex].World);
        }
        // 自身: 自然位置 (1, 0.5 + 下落 5.4) + 锚点偏移; 落点: (1, 0) + 偏移; 判定线中心: 偏移; 都在判定线 (3, -1) 的局部坐标里
        AssertNear(3 + 1.25, -1 + 0.5 + Flow, World(0));
        AssertNear(3 + 1.25, -1, World(1));
        AssertNear(3 + 0.25, -1, World(2));
        // 没有缩放旋转时, 自身模式的锚点就在中心 + 偏移
        AssertNear(0.25, 0, World(0) - NoteWorldPos(f, f.Notes.ToList().FindIndex(n => n.NoteIndex == 0)));
    }

    [TestMethod]
    public void MultiHit_FakeNotes_AndHitEffects()
    {
        var (chart, line, eval) = Create();
        var other = new JudgeLine { Name = "L2" };
        other.Properties.Position.InitialValue = new Vec2(3, 0);
        chart.AddLine(other);
        line.AddNote(new Note(NoteKind.Tap, TimeRef.Ms(1000)));
        other.AddNote(new Note(NoteKind.Drag, TimeRef.Ms(1000)));
        var fake = new Note(NoteKind.Tap, TimeRef.Ms(1000));
        fake.Properties.IsFake.InitialValue = true;
        line.AddNote(fake);
        eval.Invalidate();

        var f = eval.Evaluate(0);
        Assert.HasCount(3, f.Notes);
        Assert.AreEqual(2, f.Notes.Count(n => n.Flags.HasFlag(NoteVisualFlags.MultiHit)));
        Assert.AreEqual(1, f.Notes.Count(n => n.Flags.HasFlag(NoteVisualFlags.Fake)));

        // 打击后 100ms: 两个真 note 的特效, 假 note 没有
        f = eval.Evaluate(1100);
        Assert.HasCount(2, f.Effects);
        Assert.AreEqual(0.2f, f.Effects[0].Progress, 1e-4f);
        Assert.IsTrue(f.Effects.Any(e => Math.Abs(e.X - 3) < 1e-4));
        Assert.IsEmpty(eval.Evaluate(1600).Effects);
    }

    [TestMethod]
    public void IllegalProperties_IgnoredUnlessIllegalMode()
    {
        var (chart, line, eval) = Create();
        line.Properties.Scale.InitialValue = new Vec2(2, 2);
        line.AddNote(new Note(NoteKind.Tap, TimeRef.Ms(1000)));

        AssertNear(0, Flow, NoteWorldPos(eval.Evaluate(0), 0));
        chart.IsIllegalMode = true;
        AssertNear(0, Flow * 2, NoteWorldPos(eval.Evaluate(0), 0));
    }

    [TestMethod]
    public void LegalFlips_RenderLikeIllegalModeScale()
    {
        // 合法模式下的 ±1 缩放与非法模式下同样的缩放画出来完全一样: X 翻转镜像横向位置, Y 翻转让 note 从另一侧来
        foreach (var flip in new[] { new Vec2(-1, 1), new Vec2(1, -1), new Vec2(-1, -1) })
        {
            var (chart, line, eval) = Create();
            line.Properties.Rotation.InitialValue = 30;
            line.Properties.Anchor.InitialValue = new Vec2(0.5, 0);
            line.Properties.Scale.InitialValue = flip;
            var tap = new Note(NoteKind.Tap, TimeRef.Ms(1000));
            tap.Properties.Position.InitialValue = new Vec2(2, 0);
            line.AddNote(tap);
            line.AddNote(new Note(NoteKind.Hold, TimeRef.Ms(1500)) { HoldEnd = TimeRef.Ms(2000) });

            var legal = eval.Evaluate(200);
            chart.IsIllegalMode = true;
            var illegal = eval.Evaluate(200);
            Assert.AreEqual(illegal.Lines[0].World, legal.Lines[0].World, $"{flip}");
            for (int i = 0; i < legal.Notes.Length; i++)
                Assert.AreEqual(illegal.NoteWorld(illegal.Notes[i]), legal.NoteWorld(legal.Notes[i]), $"{flip} note {i}");
        }
    }

    [TestMethod]
    public void LegalFlips_MirrorPositionAndSide()
    {
        var (_, line, eval) = Create();
        var tap = new Note(NoteKind.Tap, TimeRef.Ms(1000));
        tap.Properties.Position.InitialValue = new Vec2(2, 0);
        line.AddNote(tap);

        line.Properties.Scale.InitialValue = new Vec2(-1, 1);
        AssertNear(-2, Flow, NoteWorldPos(eval.Evaluate(0), 0));
        line.Properties.Scale.InitialValue = new Vec2(1, -1);
        AssertNear(2, -Flow, NoteWorldPos(eval.Evaluate(0), 0));
        line.Properties.Scale.InitialValue = new Vec2(-1, -1);
        AssertNear(-2, -Flow, NoteWorldPos(eval.Evaluate(0), 0));
    }

    [TestMethod]
    public void LegalMode_ScaleSnapsToSign_IncludingExpressionsAndInterpolation()
    {
        var (chart, line, eval) = Create();
        line.AddNote(new Note(NoteKind.Tap, TimeRef.Ms(1000)));
        line.Properties.Scale.InitialValue = new Vec2(0.25, -0.5); // 非法模式下留下的数据: 按正负号取 (1, -1)
        AssertNear(0, -Flow, NoteWorldPos(eval.Evaluate(0), 0));
        chart.IsIllegalMode = true;
        AssertNear(0, -0.5 * Flow, NoteWorldPos(eval.Evaluate(0), 0));
        chart.IsIllegalMode = false;

        // 线性插值从 1 到 -1: 合法模式下在穿过 0 的时刻 (中点) 瞬间翻转
        line.Properties.Scale.SetAll([new Keyframe<Vec2>(TimeRef.Ms(0), Vec2.One), new Keyframe<Vec2>(TimeRef.Ms(1000), new Vec2(1, -1))]);
        AssertNear(0, Flow * 0.6, NoteWorldPos(eval.Evaluate(400), 0));
        AssertNear(0, -Flow * 0.4, NoteWorldPos(eval.Evaluate(600), 0));
    }

    [TestMethod]
    public void ParentFlip_AppliesToChild()
    {
        var (chart, parent, eval) = Create();
        parent.Properties.Scale.InitialValue = new Vec2(-1, 1);
        var child = new JudgeLine { Name = "c" };
        child.Properties.Position.InitialValue = new Vec2(3, 0);
        chart.AddLine(child);
        chart.SetParent(child, parent.Id);
        eval.Invalidate();
        var w = eval.Evaluate(0).Lines[1].World;
        AssertNear(-3, 0, Vector2.Transform(Vector2.Zero, w));
    }

    [TestMethod]
    public void InactiveLine_HidesItsNotes()
    {
        var (_, line, eval) = Create();
        line.Start = TimeRef.Ms(500);
        line.AddNote(new Note(NoteKind.Tap, TimeRef.Ms(1000)));
        var f = eval.Evaluate(0);
        Assert.IsFalse(f.Lines[0].IsActive);
        Assert.IsEmpty(f.Notes);
        Assert.HasCount(1, eval.Evaluate(600).Notes);
    }

    [TestMethod]
    public void CullScale_NotesOutsideMultipleOfScreenSkipped_Clamped()
    {
        var (_, line, eval) = Create();
        var note = new Note(NoteKind.Tap, TimeRef.Ms(1000));
        note.Properties.Position.InitialValue = new Vec2(20, 0); // 画面半宽 8: 默认 3 倍时半宽 24, 2 倍时 16
        line.AddNote(note);

        Assert.AreEqual(SceneMetrics.DefaultCullScale, eval.CullScale);
        Assert.HasCount(1, eval.Evaluate(0).Notes, "默认 3 倍画面: x = 20 在范围里");
        eval.CullScale = 2;
        Assert.IsEmpty(eval.Evaluate(0).Notes, "2 倍画面: x = 20 在范围外, 不计算");
        eval.CullScale = 0;
        Assert.AreEqual(SceneMetrics.MinCullScale, eval.CullScale, "夹到最小值");
        eval.CullScale = double.NaN;
        Assert.AreEqual(SceneMetrics.DefaultCullScale, eval.CullScale, "不是有限数: 默认值");
        eval.CullScale = 1e9;
        Assert.AreEqual(SceneMetrics.MaxCullScale, eval.CullScale);
    }
}
