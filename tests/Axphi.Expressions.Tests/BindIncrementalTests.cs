using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Expressions.Tests;

/// <summary>
/// 重新挂接 (<see cref="ExpressionRuntime.Bind"/>) 跳过没变的判定线之后, 结果仍与逐个属性检查相同:
/// 加 / 删表达式、加 / 删带表达式的 note、note 和判定线换位置、换父线都要重新挂上, 而且指向正确的对象。
/// <para>不和别的测试并行: <see cref="ExpressionEpoch"/> 是全局的, 别的测试改表达式会让这里退回逐个检查, 测不到跳过的路径。</para>
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class BindIncrementalTests
{
    private static (Chart Chart, JudgeLine A, JudgeLine B, ExpressionRuntime Rt) Create()
    {
        var chart = new Chart(120);
        var a = new JudgeLine { Name = "A" };
        var b = new JudgeLine { Name = "B" };
        chart.AddLine(a);
        chart.AddLine(b);
        for (int i = 0; i < 5; i++)
        {
            a.AddNote(new Note(NoteKind.Tap, TimeRef.Ms(1000 + i * 100)));
            b.AddNote(new Note(NoteKind.Tap, TimeRef.Ms(1000 + i * 100)));
        }
        return (chart, a, b, new ExpressionRuntime());
    }

    private static void SetExpr<T>(AnimatedProperty<T> p, string code) where T : struct
    {
        p.ExpressionText = code;
        p.ExpressionEnabled = true;
    }

    [TestMethod]
    public void ExpressionAddedAfterBind_IsBound_AndRemovedIsDetached()
    {
        var (chart, a, _, rt) = Create();
        rt.Bind(chart);
        rt.Bind(chart);
        Assert.AreEqual(0, rt.BoundCount);

        var pos = a.Notes[3].Properties.Position;
        SetExpr(pos, "vec(7, 0)");
        rt.Bind(chart);
        Assert.AreEqual(1, rt.BoundCount);
        Assert.AreEqual(new Vec2(7, 0), pos.Evaluate(0, chart.Rulers));

        // 再挂接一次 (什么都没变) 仍然挂着
        rt.Bind(chart);
        Assert.AreEqual(1, rt.BoundCount);
        Assert.IsNotNull(pos.ExpressionBinding);

        pos.ExpressionEnabled = false;
        rt.Bind(chart);
        Assert.AreEqual(0, rt.BoundCount);
        Assert.IsNull(pos.ExpressionBinding);
        Assert.AreEqual(Vec2.Zero, pos.Evaluate(0, chart.Rulers));
    }

    [TestMethod]
    public void NoteThatAlreadyHasExpression_IsBoundWhenAdded_AndDetachedWhenRemoved()
    {
        var (chart, a, _, rt) = Create();
        var note = new Note(NoteKind.Tap, TimeRef.Ms(500));
        SetExpr(note.Properties.Position, "vec(3, 0)");
        // 表达式在 note 加入谱面之前就有了 (例如粘贴、撤销删除): 之后挂接时谱面里的表达式没有变化
        rt.Bind(chart);
        rt.Bind(chart);
        Assert.AreEqual(0, rt.BoundCount);

        a.AddNote(note);
        rt.Bind(chart);
        Assert.AreEqual(1, rt.BoundCount);
        Assert.AreEqual(new Vec2(3, 0), note.Properties.Position.Evaluate(0, chart.Rulers));

        a.RemoveNote(note);
        rt.Bind(chart);
        Assert.AreEqual(0, rt.BoundCount);

        a.InsertNote(0, note);
        rt.Bind(chart);
        Assert.AreEqual(1, rt.BoundCount);
    }

    [TestMethod]
    public void NoteInsertedBefore_ExpressionStillReadsItsOwnNote()
    {
        var (chart, a, _, rt) = Create();
        a.Notes[0].Properties.Speed.InitialValue = 2;
        var note = a.Notes[1];
        note.Properties.Speed.InitialValue = 3;
        SetExpr(note.Properties.Position, "vec(self.speed, 0)");
        rt.Bind(chart);
        Assert.AreEqual(new Vec2(3, 0), note.Properties.Position.Evaluate(0, chart.Rulers));

        var inserted = new Note(NoteKind.Tap, TimeRef.Ms(10));
        inserted.Properties.Speed.InitialValue = 7;
        a.InsertNote(0, inserted);
        rt.Bind(chart);
        Assert.AreEqual(new Vec2(3, 0), note.Properties.Position.Evaluate(0, chart.Rulers));
    }

    [TestMethod]
    public void LineMoved_ExpressionStillReadsItsOwnLine()
    {
        var (chart, a, b, rt) = Create();
        a.Properties.Rotation.InitialValue = 9;
        b.Properties.Rotation.InitialValue = 5;
        SetExpr(b.Properties.Position, "vec(self.rotation, thisLine.rotation)");
        SetExpr(b.Notes[2].Properties.Position, "vec(thisLine.rotation, 0)");
        rt.Bind(chart);
        Assert.AreEqual(new Vec2(5, 5), b.Properties.Position.Evaluate(0, chart.Rulers));

        // B 挪到最前面 (下标变了, 线和 note 列表都没变)
        chart.RemoveLine(b.Id);
        chart.AddLine(b, lineIndex: 0);
        rt.Bind(chart);
        Assert.AreEqual(new Vec2(5, 5), b.Properties.Position.Evaluate(0, chart.Rulers));
        Assert.AreEqual(new Vec2(5, 0), b.Notes[2].Properties.Position.Evaluate(0, chart.Rulers));
        Assert.AreEqual(2, rt.BoundCount);
    }

    [TestMethod]
    public void ParentChanged_ExpressionSeesNewParent()
    {
        var (chart, a, b, rt) = Create();
        a.Properties.Rotation.InitialValue = 9;
        SetExpr(b.Properties.Rotation, "parent ? parent.rotation : -1");
        SetExpr(b.Notes[0].Properties.Rotation, "parent ? parent.rotation : -1");
        rt.Bind(chart);
        Assert.AreEqual(-1, b.Properties.Rotation.Evaluate(0, chart.Rulers));

        chart.SetParent(b, a.Id);
        rt.Bind(chart);
        Assert.AreEqual(9, b.Properties.Rotation.Evaluate(0, chart.Rulers));
        Assert.AreEqual(9, b.Notes[0].Properties.Rotation.Evaluate(0, chart.Rulers));
    }

    [TestMethod]
    public void KeyframeExpressionAddedByReplace_IsBound()
    {
        var (chart, a, _, rt) = Create();
        var opacity = a.Notes[4].Properties.Opacity;
        opacity.Add(new Keyframe<double>(TimeRef.Ms(0), 0.25));
        rt.Bind(chart);
        Assert.AreEqual(0, rt.KeyframeExpressionCount);

        opacity.Replace(0, opacity.Keyframes[0] with { ValueExpression = "0.75" });
        rt.Bind(chart);
        Assert.AreEqual(1, rt.KeyframeExpressionCount);
        Assert.AreEqual(0.75, opacity.Evaluate(0, chart.Rulers), 1e-12);

        opacity.Replace(0, opacity.Keyframes[0] with { ValueExpression = null });
        rt.Bind(chart);
        Assert.AreEqual(0, rt.KeyframeExpressionCount);
        Assert.IsNull(opacity.KeyframeExpressionBinding);
    }

    [TestMethod]
    public void CompileError_ReportedOnEveryBind_WithOwnerName()
    {
        var (chart, a, _, rt) = Create();
        var pos = a.Notes[1].Properties.Position;
        SetExpr(pos, "vec(1, ");
        for (int i = 0; i < 3; i++)
        {
            rt.Bind(chart);
            Assert.HasCount(1, rt.Errors);
            Assert.AreEqual("A 的 note #2", rt.Errors[0].Owner);
            Assert.IsNotNull(rt.ErrorOf(pos));
        }
    }

    [TestMethod]
    public void OtherChart_IsScannedFromScratch()
    {
        var (chart1, _, _, rt) = Create();
        var (chart2, a2, _, _) = Create();
        SetExpr(a2.Notes[0].Properties.Position, "vec(4, 0)");
        rt.Bind(chart1);
        rt.Bind(chart2);
        Assert.AreEqual(1, rt.BoundCount);
        rt.Unbind(chart2);
        Assert.IsNull(a2.Notes[0].Properties.Position.ExpressionBinding);
        rt.Bind(chart2);
        Assert.AreEqual(1, rt.BoundCount);
        Assert.IsNotNull(a2.Notes[0].Properties.Position.ExpressionBinding);
    }
}
