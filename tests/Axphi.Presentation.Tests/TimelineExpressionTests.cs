using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.Model;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Input;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>时间线上的属性表达式: 添加/删除、启用开关、提交文本、撤销、错误提示、表达式行。</summary>
[TestClass]
public sealed class TimelineExpressionTests
{
    private static (DocumentSession S, TimelineViewModel T, JudgeLine Line) Create()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        t.SetViewport(1000, 2000);
        t.ScrollTo(ms: 0, y: 0);
        var line = s.Chart.Lines[0];
        t.ExpandLine(line);
        return (s, t, line);
    }

    private static PropertyRow Prop(TimelineViewModel t, string id) =>
        t.Rows.OfType<PropertyRow>().First(r => r.Id == id && r.Owner is not null && r.NoteOwner is null);

    private static double CenterY(TimelineViewModel t, TimelineRow row) => row.Top + row.Height / 2 - t.ScrollY;

    /// <summary>属性行的 "=" 按钮。</summary>
    private static double ExprX(TimelineViewModel t, TimelineRow row) => t.Layout.TwirlX(row.Depth) + 5;

    /// <summary>◆ (在当前时间添加/删除关键帧)。</summary>
    private static double KeyframeToggleX(TimelineViewModel t) => t.Layout.NavX + HeaderLayout.NavButtonWidth * 1.5;

    [TestMethod]
    public void AltClickKeyframeToggle_AddsExpressionPrefilledWithValue_ShowsRowAndRequestsEdit_UndoRemoves()
    {
        var (s, t, line) = Create();
        var rot = Prop(t, "rotation");
        ExpressionRow? requested = null;
        Fakes.HostOf(t).OnEditExpression += r => requested = r;
        int rowsBefore = t.Rows.Count;

        t.HeaderPointerPressed(KeyframeToggleX(t), CenterY(t, rot), InputModifiers.Alt, PointerButton.Left, 1);
        t.HeaderPointerReleased(KeyframeToggleX(t), CenterY(t, rot), InputModifiers.Alt);

        var p = line.Properties.Rotation;
        Assert.IsTrue(p.ExpressionEnabled);
        Assert.AreEqual(TimelineViewModel.DefaultExpression, p.ExpressionText);
        Assert.IsEmpty(p.Keyframes, "Alt+单击不应添加关键帧");
        Assert.HasCount(rowsBefore + 1, t.Rows);
        var er = t.ExpressionRowOf(p);
        Assert.IsNotNull(er);
        Assert.AreEqual(rot.Depth + 1, er.Depth);
        Assert.AreSame(p, t.Rows[t.Rows.ToList().IndexOf(er) - 1] is PropertyRow pr ? pr.Property : null, "表达式行紧跟在属性行之后");
        Assert.IsNotNull(requested);
        Assert.AreSame(p, requested.Property);
        Assert.AreEqual(ExpressionState.Active, t.ExpressionStateOf(Prop(t, "rotation")));
        Assert.AreEqual("添加表达式", s.History.UndoDescription);

        s.History.Undo();
        Assert.IsFalse(p.ExpressionEnabled);
        Assert.AreEqual("", p.ExpressionText);
        Assert.IsNull(t.ExpressionRowOf(p));
        Assert.HasCount(rowsBefore, t.Rows);
    }

    [TestMethod]
    public void AltClickAgain_RemovesExpression()
    {
        var (s, t, line) = Create();
        var p = line.Properties.Rotation;
        s.Execute(new SetExpressionCommand(p, true, "value + 1"));
        var rot = Prop(t, "rotation");

        t.HeaderPointerPressed(KeyframeToggleX(t), CenterY(t, rot), InputModifiers.Alt, PointerButton.Left, 1);
        t.HeaderPointerReleased(KeyframeToggleX(t), CenterY(t, rot), InputModifiers.Alt);

        Assert.IsFalse(p.ExpressionEnabled);
        Assert.AreEqual("", p.ExpressionText);
        Assert.AreEqual("删除表达式", s.History.UndoDescription);
        Assert.IsNull(t.ExpressionRowOf(p));
    }

    [TestMethod]
    public void ExpressionButton_AddsThenTogglesEnabled_KeepsTextAndRow()
    {
        var (s, t, line) = Create();
        var p = line.Properties.Opacity;
        var row = Prop(t, "opacity");
        Assert.AreEqual(HeaderZone.ExpressionToggle, t.HitTestHeader(ExprX(t, row), CenterY(t, row)).Zone);
        Assert.AreEqual(ExpressionState.None, t.ExpressionStateOf(row));

        void Click() => t.HeaderPointerPressed(ExprX(t, Prop(t, "opacity")), CenterY(t, Prop(t, "opacity")), InputModifiers.None, PointerButton.Left, 1);

        Click();
        Assert.IsTrue(p.ExpressionEnabled);
        Assert.AreEqual("value", p.ExpressionText);

        Click();
        Assert.IsFalse(p.ExpressionEnabled);
        Assert.AreEqual("value", p.ExpressionText, "停用保留文本");
        Assert.IsNotNull(t.ExpressionRowOf(p), "停用但有文本时仍显示表达式行");
        Assert.AreEqual(ExpressionState.Disabled, t.ExpressionStateOf(Prop(t, "opacity")));
        Assert.AreEqual("停用表达式", s.History.UndoDescription);

        // 表达式行上的开关
        var er = t.ExpressionRowOf(p)!;
        double ey = er.Top + TimelineViewModel.RowHeight / 2 - t.ScrollY;
        Assert.AreEqual(HeaderZone.ExpressionEnable, t.HitTestHeader(ExprX(t, er), ey).Zone);
        t.HeaderPointerPressed(ExprX(t, er), ey, InputModifiers.None, PointerButton.Left, 1);
        Assert.IsTrue(p.ExpressionEnabled);
        Assert.AreEqual("启用表达式", s.History.UndoDescription);
    }

    [TestMethod]
    public void CommitExpression_DrivesValue_IsUndoable_EmptyRemoves()
    {
        var (s, t, line) = Create();
        var p = line.Properties.Rotation;
        var row = Prop(t, "rotation");
        t.AddExpression(row);

        Assert.IsTrue(t.CommitExpression(row, "value + 45\r\n"));
        Assert.AreEqual("value + 45", p.ExpressionText);
        Assert.AreEqual(45.0, (double)t.CurrentValue(row), 1e-9);
        Assert.AreEqual("修改表达式", s.History.UndoDescription);

        Assert.IsFalse(t.CommitExpression(row, "value + 45"), "没有变化时不产生撤销记录");

        s.History.Undo();
        Assert.AreEqual("value", p.ExpressionText);
        Assert.AreEqual(0.0, (double)t.CurrentValue(row), 1e-9);

        s.History.Redo();
        Assert.IsTrue(t.CommitExpression(row, "   "));
        Assert.IsFalse(p.ExpressionEnabled);
        Assert.AreEqual("", p.ExpressionText);
        Assert.IsNull(t.ExpressionRowOf(p));
        Assert.AreEqual(0.0, (double)t.CurrentValue(row), 1e-9);
    }

    [TestMethod]
    public void CommitToDisabledExpression_KeepsItDisabled()
    {
        var (s, t, line) = Create();
        var p = line.Properties.Rotation;
        s.Execute(new SetExpressionCommand(p, false, "value + 1"));
        Assert.IsTrue(t.CommitExpression(Prop(t, "rotation"), "value + 2"));
        Assert.IsFalse(p.ExpressionEnabled);
        Assert.AreEqual("value + 2", p.ExpressionText);
        Assert.AreEqual(0.0, (double)t.CurrentValue(Prop(t, "rotation")), 1e-9);
    }

    [TestMethod]
    public void Errors_SurfaceAndRefreshAfterEdits()
    {
        var (s, t, line) = Create();
        var p = line.Properties.Rotation;
        var row = Prop(t, "rotation");
        t.AddExpression(row);
        Assert.IsNull(t.ExpressionErrorOf(row));

        // 语法错误: 绑定时就知道
        t.CommitExpression(row, "value +* 2");
        Assert.AreEqual(ExpressionState.Error, t.ExpressionStateOf(row));
        StringAssert.StartsWith(t.ExpressionErrorOf(row), "语法错误");
        Assert.AreEqual(t.ExpressionErrorOf(row), t.ExpressionTooltip(t.ExpressionRowOf(p)!));

        // 运行错误: 求值时才知道
        t.CommitExpression(row, "value + notDefinedAnywhere");
        Assert.AreEqual(ExpressionState.Error, t.ExpressionStateOf(row));
        Assert.IsNotNull(t.ExpressionErrorOf(row));

        // 类型错误
        t.CommitExpression(row, "vec(1, 2)");
        StringAssert.Contains(t.ExpressionErrorOf(row), "数字");

        // 修好后错误消失
        t.CommitExpression(row, "value * 2 + 3");
        Assert.IsNull(t.ExpressionErrorOf(row));
        Assert.AreEqual(ExpressionState.Active, t.ExpressionStateOf(row));
        Assert.AreEqual(TimelineViewModel.ExpressionHelp, t.ExpressionTooltip(t.ExpressionRowOf(p)!));

        // 撤销回到出错的版本, 错误又出现
        s.History.Undo();
        Assert.IsNotNull(t.ExpressionErrorOf(row));

        // 停用后不报错
        t.SetExpressionEnabled(row, false);
        Assert.IsNull(t.ExpressionErrorOf(row));
        Assert.AreEqual(ExpressionState.Disabled, t.ExpressionStateOf(row));
    }

    [TestMethod]
    public void CheckExpressionSyntax_ReportsOnlySyntaxErrors()
    {
        var (_, t, _) = Create();
        Assert.IsNull(t.CheckExpressionSyntax("value + 1"));
        Assert.IsNull(t.CheckExpressionSyntax("var a = value;\nreturn a * 2;"));
        Assert.IsNull(t.CheckExpressionSyntax(""));
        Assert.IsNotNull(t.CheckExpressionSyntax("value +* 2"));
    }

    [TestMethod]
    public void ExpressionRow_GrowsWithLines_AndCapsLongText()
    {
        var (s, t, line) = Create();
        var p = line.Properties.Rotation;
        s.Execute(new SetExpressionCommand(p, true, "var a = value;\nvar b = 2;\nreturn a * b;"));
        var er = t.ExpressionRowOf(p)!;
        Assert.HasCount(3, er.Lines);
        Assert.AreEqual(TimelineViewModel.RowHeight + 2 * TimelineViewModel.ExpressionLineHeight, er.Height, 1e-9);

        s.Execute(new SetExpressionCommand(p, true, string.Join("\n", Enumerable.Range(0, 20).Select(i => $"// {i}")) + "\nreturn value;"));
        er = t.ExpressionRowOf(p)!;
        Assert.HasCount(TimelineViewModel.MaxExpressionLines, er.Lines);
        StringAssert.Contains(er.Lines[^1], "21");

        // 后面的行按新高度排布
        int i = t.Rows.ToList().IndexOf(er);
        Assert.AreEqual(er.Bottom, t.Rows[i + 1].Top, 1e-9);
    }

    [TestMethod]
    public void NoteProperty_GetsExpressionRow()
    {
        var (s, t, line) = Create();
        var note = new Note(NoteKind.Tap, Core.Timing.TimeRef.Beat(1));
        s.Execute(new AddNotesCommand([(line, note)]));
        t.Notes.Set([note]);
        var row = t.Rows.OfType<PropertyRow>().First(r => ReferenceEquals(r.NoteOwner, note) && r.Id == "position");
        Assert.IsNotNull(row.ExpressionTarget);
        t.AddExpression(row);
        t.CommitExpression(row, "vec(1, 2)");
        var er = t.ExpressionRowOf(note.Properties.Position);
        Assert.IsNotNull(er);
        Assert.AreEqual(row.Depth + 1, er.Depth);
        Assert.AreEqual(new Core.Mathematics.Vec2(1, 2), t.CurrentValue(row));
    }

    [TestMethod]
    public void BpmRow_HasNoExpression()
    {
        var (_, t, _) = Create();
        t.ExpandAudio();
        var bpm = t.Rows.OfType<PropertyRow>().First(r => r.Id == TimelineViewModel.BpmRowId);
        Assert.IsNull(bpm.ExpressionTarget);
        Assert.AreNotEqual(HeaderZone.ExpressionToggle, t.HitTestHeader(ExprX(t, bpm), CenterY(t, bpm)).Zone);
        Assert.IsFalse(t.ContextActions(bpm).Any(a => a.Header.Contains("表达式")));
    }

    [TestMethod]
    public void ClickingExpressionRowInGraph_RequestsEdit_NoMarquee()
    {
        var (s, t, line) = Create();
        s.Execute(new SetExpressionCommand(line.Properties.Rotation, true, "value"));
        var er = t.ExpressionRowOf(line.Properties.Rotation)!;
        ExpressionRow? requested = null;
        Fakes.HostOf(t).OnEditExpression += r => requested = r;

        t.GraphPointerPressed(300, CenterY(t, er), InputModifiers.None, PointerButton.Left, 1);
        Assert.IsNull(t.Marquee);
        Assert.IsFalse(t.IsInteracting);
        t.GraphPointerReleased(300, CenterY(t, er), InputModifiers.None);
        Assert.AreSame(er, requested);

        // 轨道头双击名称也打开
        requested = null;
        double nx = t.Layout.NameX(er.Depth) + 10;
        t.HeaderPointerPressed(nx, CenterY(t, er), InputModifiers.None, PointerButton.Left, 2);
        Assert.IsNotNull(requested);
    }

    [TestMethod]
    public void ContextMenu_OffersAddEditToggleDelete()
    {
        var (s, t, line) = Create();
        var p = line.Properties.Rotation;
        var row = Prop(t, "rotation");
        var add = t.ContextActions(row).Single(a => a.Header == "添加表达式");
        add.Execute!();
        Assert.IsTrue(p.ExpressionEnabled);

        var er = t.ExpressionRowOf(p)!;
        var headers = t.ContextActions(er).Select(a => a.Header).ToList();
        CollectionAssert.IsSubsetOf(new[] { "编辑表达式", "停用表达式", "删除表达式" }, headers);

        t.ContextActions(er).Single(a => a.Header == "停用表达式").Execute!();
        Assert.IsFalse(p.ExpressionEnabled);
        Assert.IsTrue(t.ContextActions(Prop(t, "rotation")).Any(a => a.Header == "启用表达式"));

        t.ContextActions(Prop(t, "rotation")).Single(a => a.Header == "删除表达式").Execute!();
        Assert.IsFalse(TimelineViewModel.HasExpression(p));
        Assert.IsNull(t.ExpressionRowOf(p));
    }

    [TestMethod]
    public void ExpressionRows_BelongToTheirLine_ForParentingAndDrop()
    {
        var (s, t, line) = Create();
        var other = new JudgeLine { Name = "B" };
        s.Execute(new AddLineCommand(s.Chart, other));
        s.Execute(new SetExpressionCommand(line.Properties.Rotation, true, "value"));
        var er = t.ExpressionRowOf(line.Properties.Rotation)!;
        Assert.AreSame(line, t.LineAtY(CenterY(t, er)));

        // 拖动图层 B 经过表达式行不出错
        var bRow = t.Rows.OfType<LineRow>().First(r => ReferenceEquals(r.Line, other));
        t.HeaderPointerPressed(t.Layout.NameX(0) + 10, CenterY(t, bRow), InputModifiers.None, PointerButton.Left, 1);
        t.HeaderPointerMoved(t.Layout.NameX(0) + 10, CenterY(t, er), InputModifiers.None);
        Assert.IsNotNull(t.CurrentDrop);
        t.HeaderPointerReleased(t.Layout.NameX(0) + 10, CenterY(t, er), InputModifiers.None);
    }
}
