using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Input;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>图层条 (移动、修剪)、note 属性行、工作区、吸附目标、父级、流速模式、自动滚动。</summary>
[TestClass]
public sealed class TimelineLayerTests
{
    // 120 BPM: 1 拍 = 500ms; 默认缩放 0.1 px/ms => 1 拍 = 50px
    private static (DocumentSession S, TimelineViewModel T, JudgeLine Line) Create()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        t.SetViewport(1000, 400);
        t.ScrollTo(ms: 0, y: 0);
        return (s, t, s.Chart.Lines[0]);
    }

    private static LineRow RowOf(TimelineViewModel t, JudgeLine line) => t.Rows.OfType<LineRow>().First(r => ReferenceEquals(r.Line, line));

    private static double CenterY(TimelineViewModel t, TimelineRow row) => row.Top + row.Height / 2 - t.ScrollY;

    // ================= 图层条 =================

    [TestMethod]
    public void TrimToPlayhead_SetsInAndOut_SkipsLinesThePlayheadWouldCross_OneUndo()
    {
        var (s, t, line) = Create();
        line.Start = TimeRef.Beat(2);
        line.End = TimeRef.Beat(6);
        var other = new JudgeLine { Name = "x", Start = TimeRef.Beat(5) }; // 出点无限
        s.Chart.AddLine(other);
        t.Selection.SelectLine(line, toggle: false);
        t.Selection.SelectLine(other, toggle: true);

        t.Playhead.Ms = 1500; // 拍 3
        t.TrimInToPlayheadCommand.Execute(null);
        Assert.AreEqual(TimeRef.Beat(3), line.Start);
        Assert.AreEqual(TimeRef.Beat(3), other.Start, "游标在入点之前也可以: 入点往前延长到游标处 (同 AE)");
        Assert.AreEqual("修剪入点", s.History.UndoDescription);

        t.Playhead.Ms = 3500; // 拍 7: 出点往后延长; 只要求在入点之后
        t.TrimOutToPlayheadCommand.Execute(null);
        Assert.AreEqual(TimeRef.Beat(7), line.End);
        Assert.AreEqual(TimeRef.Beat(7), other.End);
        s.History.Undo();
        Assert.AreEqual(TimeRef.Beat(6), line.End);
        Assert.IsNull(other.End);

        t.Playhead.Ms = 4000; // 拍 8: 在 line 的出点之后, 不能修剪入点
        t.TrimInToPlayheadCommand.Execute(null);
        Assert.AreEqual(TimeRef.Beat(3), line.Start);
    }

    [TestMethod]
    public void TrimInToPlayhead_SkipsLineWhenPlayheadAtOrAfterOut()
    {
        var (s, t, line) = Create();
        line.Start = TimeRef.Beat(2);
        line.End = TimeRef.Beat(4);
        t.Selection.SelectLine(line, toggle: false);
        t.Playhead.Ms = 2000; // 拍 4 = 出点
        t.TrimInToPlayheadCommand.Execute(null);
        Assert.AreEqual(TimeRef.Beat(2), line.Start);
        t.Playhead.Ms = 500; // 拍 1 <= 入点 2: 修剪出点跳过
        t.TrimOutToPlayheadCommand.Execute(null);
        Assert.AreEqual(TimeRef.Beat(4), line.End);
    }

    [TestMethod]
    public void MoveInOutToPlayhead_ShiftsSpanKeyframesAndNotes_OneUndo()
    {
        var (s, t, line) = Create();
        line.Start = TimeRef.Beat(2);
        line.End = TimeRef.Beat(6);
        line.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Beat(3), 90));
        var note = new Note(NoteKind.Hold, TimeRef.Beat(4)) { HoldEnd = TimeRef.Beat(5) };
        note.Properties.Position.Add(new Keyframe<Core.Mathematics.Vec2>(TimeRef.Beat(4), default));
        line.AddNote(note);
        t.Selection.SelectLine(line, toggle: false);

        t.Playhead.Ms = 2500; // 拍 5: 入点到这里 => +3 拍
        t.MoveInToPlayheadCommand.Execute(null);
        Assert.AreEqual(TimeRef.Beat(5), line.Start);
        Assert.AreEqual(TimeRef.Beat(9), line.End);
        Assert.AreEqual(TimeRef.Beat(6), line.Properties.Rotation.Keyframes[0].Time);
        Assert.AreEqual(TimeRef.Beat(7), note.HitTime);
        Assert.AreEqual(TimeRef.Beat(8), note.HoldEnd);
        Assert.AreEqual(TimeRef.Beat(7), note.Properties.Position.Keyframes[0].Time);
        Assert.AreEqual("移动图层", s.History.UndoDescription);

        t.Playhead.Ms = 3000; // 拍 6: 出点到这里 => -3 拍
        t.MoveOutToPlayheadCommand.Execute(null);
        Assert.AreEqual(TimeRef.Beat(2), line.Start);
        Assert.AreEqual(TimeRef.Beat(6), line.End);
        Assert.AreEqual(TimeRef.Beat(4), note.HitTime);

        s.History.Undo();
        Assert.AreEqual(TimeRef.Beat(5), line.Start);
        Assert.AreEqual(TimeRef.Beat(7), note.HitTime);
    }

    [TestMethod]
    public void MoveInToPlayhead_InfiniteIn_TreatedAsZero_BecomesPlayhead_OutStaysInfinite()
    {
        var (s, t, line) = Create();
        line.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Beat(1), 90));
        t.Selection.SelectLine(line, toggle: false);
        t.Playhead.Ms = 1000; // 拍 2
        t.MoveInToPlayheadCommand.Execute(null);
        Assert.AreEqual(TimeRef.Beat(2), line.Start);
        Assert.IsNull(line.End);
        Assert.AreEqual(TimeRef.Beat(3), line.Properties.Rotation.Keyframes[0].Time);
    }

    [TestMethod]
    public void NewLine_NamedWithNextNumber()
    {
        var (s, t, line) = Create();
        Assert.AreEqual("1", line.Name);
        t.NewLineCommand.Execute(null);
        Assert.AreEqual("2", s.Chart.Lines[^1].Name);
        line.Name = "10";
        t.NewLineCommand.Execute(null);
        Assert.AreEqual("11", s.Chart.Lines[^1].Name, "取现有纯数字名字的最大值 + 1");
        foreach (var l in s.Chart.Lines) l.Name = "abc";
        t.NewLineCommand.Execute(null);
        Assert.AreEqual("4", s.Chart.Lines[^1].Name, "没有纯数字名字时为线数 + 1");
    }


    [TestMethod]
    public void DragLayerBar_MovesSpanKeyframesAndNotes_Snapped_OneUndo()
    {
        var (s, t, line) = Create();
        line.Start = TimeRef.Beat(2);   // x = 100
        line.End = TimeRef.Beat(6);     // x = 300
        line.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Beat(3), 90));
        var note = new Note(NoteKind.Hold, TimeRef.Beat(4)) { HoldEnd = TimeRef.Beat(5) };
        note.Properties.Position.Add(new Keyframe<Core.Mathematics.Vec2>(TimeRef.Beat(4), default));
        line.AddNote(note);
        s.MarkDirty();
        double y = CenterY(t, RowOf(t, line));
        Assert.AreEqual(LayerBarZone.Body, t.HitTestLayerBar(RowOf(t, line), 200));

        t.GraphPointerPressed(200, y, InputModifiers.None, PointerButton.Left, 1);
        for (double x = 205; x <= 252; x += 3) t.GraphPointerMoved(x, y, InputModifiers.None);
        t.GraphPointerMoved(252, y, InputModifiers.None);
        t.GraphPointerReleased(252, y, InputModifiers.None);

        // 入点 1520ms 吸附到拍 3 => 整体 +1 拍
        Assert.AreEqual(TimeRef.Beat(3), line.Start);
        Assert.AreEqual(TimeRef.Beat(7), line.End);
        Assert.AreEqual(TimeRef.Beat(4), line.Properties.Rotation.Keyframes.Single().Time);
        Assert.AreEqual(TimeRef.Beat(5), note.HitTime);
        Assert.AreEqual(TimeRef.Beat(6), note.HoldEnd);
        Assert.AreEqual(TimeRef.Beat(5), note.Properties.Position.Keyframes.Single().Time);
        Assert.AreEqual("移动图层", s.History.UndoDescription);

        s.History.Undo();
        Assert.AreEqual(TimeRef.Beat(2), line.Start);
        Assert.AreEqual(TimeRef.Beat(6), line.End);
        Assert.AreEqual(TimeRef.Beat(3), line.Properties.Rotation.Keyframes.Single().Time);
        Assert.AreEqual(TimeRef.Beat(4), note.HitTime);
        Assert.AreEqual(TimeRef.Beat(4), note.Properties.Position.Keyframes.Single().Time);
        Assert.IsFalse(s.History.CanUndo);
    }

    [TestMethod]
    public void DragLayerBar_AltIsFree_EscRollsBack()
    {
        var (s, t, line) = Create();
        line.Start = TimeRef.Beat(2);
        s.MarkDirty();
        double y = CenterY(t, RowOf(t, line));

        t.GraphPointerPressed(200, y, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(223, y, InputModifiers.Shift);
        Assert.AreEqual(1234.375, s.Chart.Rulers.ToMs(line.Start!.Value), 1e-6);
        Assert.IsNull(line.End);
        t.CancelInteraction();
        Assert.AreEqual(TimeRef.Beat(2), line.Start);
        Assert.IsFalse(s.History.CanUndo);
    }

    [TestMethod]
    public void TrimEdges_InfiniteBecomesFinite_DoubleClickResets()
    {
        var (s, t, line) = Create();
        double y = CenterY(t, RowOf(t, line));

        // 无限入点的把手在 0ms (x = 0)
        Assert.AreEqual(LayerBarZone.StartEdge, t.HitTestLayerBar(RowOf(t, line), 2));
        t.GraphPointerPressed(0, y, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(50, y, InputModifiers.None);
        t.GraphPointerMoved(103, y, InputModifiers.None);
        t.GraphPointerReleased(103, y, InputModifiers.None);
        Assert.AreEqual(TimeRef.Beat(2), line.Start);
        Assert.AreEqual("修改入点", s.History.UndoDescription);

        // 双击入点 => 恢复无限
        t.GraphPointerPressed(100, y, InputModifiers.None, PointerButton.Left, 2);
        t.GraphPointerReleased(100, y, InputModifiers.None);
        Assert.IsNull(line.Start);
        s.History.Undo();
        Assert.AreEqual(TimeRef.Beat(2), line.Start);

        // 无限出点的把手在合成结尾
        double endMs = t.DurationMs;
        t.ScrollTo(ms: endMs - 5000);
        double ex = t.MsToX(endMs);
        Assert.AreEqual(LayerBarZone.EndEdge, t.HitTestLayerBar(RowOf(t, line), ex));
        t.GraphPointerPressed(ex, y, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(ex - 40, y, InputModifiers.None);
        t.GraphPointerMoved(ex - 50, y, InputModifiers.None);
        t.GraphPointerReleased(ex - 50, y, InputModifiers.None);
        Assert.AreEqual(endMs - 500, s.Chart.Rulers.ToMs(line.End!.Value), 1e-6);

        // 出点不能拖到入点之前
        t.ScrollTo(ms: 0);
        line.End = TimeRef.Beat(6);
        s.MarkDirty();
        t.GraphPointerPressed(300, y, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(10, y, InputModifiers.Shift);
        t.GraphPointerReleased(10, y, InputModifiers.Shift);
        Assert.IsGreaterThan(s.Chart.Rulers.ToMs(line.Start!.Value), s.Chart.Rulers.ToMs(line.End!.Value));
    }

    [TestMethod]
    public void ContextActions_ResetEdges()
    {
        var (s, t, line) = Create();
        line.End = TimeRef.Beat(8);
        s.MarkDirty();
        var action = t.ContextActions(RowOf(t, line)).Single(a => a.Header.StartsWith("出点"));
        Assert.IsTrue(action.IsEnabled);
        action.Execute!();
        Assert.IsNull(line.End);
        Assert.IsFalse(t.ContextActions(RowOf(t, line)).Single(a => a.Header.StartsWith("入点")).IsEnabled);
    }

    [TestMethod]
    public void LineBar_UnsetEdgesFollowProjectLength_EvaluationStillUnbounded()
    {
        var (s, t, line) = Create();
        s.Chart.Duration = TimeRef.Ms(8000);
        s.MarkDirty();
        var row = RowOf(t, line);
        double y = CenterY(t, row);

        // 没设置的入点 / 出点: 0 / 工程结尾, 工程长度变了跟着变
        Assert.IsNull(line.Start);
        Assert.IsNull(line.End);
        Assert.AreEqual((0.0, 8000.0), t.EdgesOf(line));
        s.Chart.Duration = TimeRef.Ms(9000);
        s.MarkDirty();
        Assert.AreEqual((0.0, 9000.0), t.EdgesOf(line));

        // 图层条只在 [0, 工程结尾] 里: 结尾右边不是图层条 (单击是空白处)
        Assert.AreEqual(LayerBarZone.Body, t.HitTestLayerBar(row, t.MsToX(4000)));
        Assert.AreEqual(LayerBarZone.EndEdge, t.HitTestLayerBar(row, t.MsToX(9000)));
        Assert.AreEqual(LayerBarZone.None, t.HitTestLayerBar(row, t.MsToX(9000) + 30));

        // 修剪入点: 出点跟随工程时也不能越过工程结尾
        t.GraphPointerPressed(0, y, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(50, y, InputModifiers.None);
        t.GraphPointerMoved(990, y, InputModifiers.None);
        t.GraphPointerReleased(990, y, InputModifiers.None);
        Assert.IsLessThan(9000.0, s.Chart.Rulers.ToMs(line.Start!.Value));
        Assert.IsNull(line.End);
        s.History.Undo();
        Assert.IsNull(line.Start);

        // 整体拖动两端都跟随工程的线: 内容平移, 两端仍然跟随工程
        line.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Beat(4), 90));
        s.MarkDirty();
        t.GraphPointerPressed(300, y, InputModifiers.None, PointerButton.Left, 1);
        for (double x = 305; x <= 350; x += 5) t.GraphPointerMoved(x, y, InputModifiers.None);
        t.GraphPointerReleased(350, y, InputModifiers.None);
        Assert.AreEqual(TimeRef.Beat(5), line.Properties.Rotation.Keyframes.Single().Time);
        Assert.IsNull(line.Start);
        Assert.IsNull(line.End);
        Assert.AreEqual((0.0, 9000.0), t.EdgesOf(line));

        // 求值不变: 没设置的一端不限 (工程结尾之后、0 之前也在)
        Assert.IsTrue(line.IsActiveAt(20000, s.Chart.Rulers));
        Assert.IsTrue(line.IsActiveAt(-1000, s.Chart.Rulers));

        // 右键菜单: 设了的一端可以恢复为跟随工程
        line.End = TimeRef.Ms(5000);
        s.MarkDirty();
        Assert.AreEqual((0.0, 5000.0), t.EdgesOf(line));
        var follow = t.ContextActions(RowOf(t, line)).Single(a => a.Header == "出点跟随工程长度");
        Assert.IsTrue(follow.IsEnabled);
        follow.Execute!();
        Assert.IsNull(line.End);
        Assert.IsFalse(t.ContextActions(RowOf(t, line)).Single(a => a.Header == "入点跟随工程开头").IsEnabled);
    }

    // ================= note 属性行 =================

    [TestMethod]
    public void SingleSelectedNote_ShowsNotePropertyRows_EditableKeyframes()
    {
        var (s, t, line) = Create();
        var a = new Note(NoteKind.Tap, TimeRef.Beat(1));
        var b = new Note(NoteKind.Tap, TimeRef.Beat(2));
        s.Execute(new AddNotesCommand([(line, a), (line, b)]));
        Assert.IsFalse(t.Rows.OfType<NoteRow>().Any());

        t.Notes.Set([a]);
        var noteRow = t.Rows.OfType<NoteRow>().Single();
        Assert.AreSame(a, noteRow.Note);
        var props = t.Rows.OfType<PropertyRow>().Where(r => r.NoteOwner is not null).ToList();
        // 合法模式: 没有缩放和不透明度
        CollectionAssert.AreEqual(new[] { "kind", "fake", "anchor", "position", "rotation", "speed" }, props.Select(r => r.Id).ToArray());
        Assert.IsTrue(props.All(r => ReferenceEquals(r.NoteOwner, a) && ReferenceEquals(r.Owner, line)));
        // 判定线没展开: note 组紧跟在判定线行之后
        Assert.AreEqual(t.Rows.ToList().IndexOf(RowOf(t, line)) + 1, t.Rows.ToList().IndexOf(noteRow));

        var rot = props.Single(r => r.Id == "rotation");
        t.Playhead.Ms = 1000;
        t.ToggleKeyframeAtPlayhead(rot);
        Assert.AreEqual(TimeRef.Beat(2), a.Properties.Rotation.Keyframes.Single().Time);
        Assert.IsTrue(t.TrySetValueFromText(rot, "45"));
        Assert.AreEqual(45.0, a.Properties.Rotation.Keyframes.Single().Value);

        // 折叠 note 组
        t.ToggleExpand(noteRow);
        Assert.IsFalse(t.Rows.OfType<PropertyRow>().Any(r => r.NoteOwner is not null));
        t.ToggleExpand(t.Rows.OfType<NoteRow>().Single());

        // 选中两个 note: 仍有 note 行 (列出所有 note), 但不显示某个 note 的属性
        t.Notes.Set([a, b]);
        var multi = t.Rows.OfType<NoteRow>().Single();
        Assert.IsNull(multi.Note);
        Assert.IsFalse(multi.CanExpand);
        Assert.IsFalse(t.Rows.OfType<PropertyRow>().Any(r => r.NoteOwner is not null));

        // 非法模式显示缩放
        t.Notes.Set([b]);
        s.Chart.IsIllegalMode = true;
        s.MarkDirty();
        Assert.IsTrue(t.Rows.OfType<PropertyRow>().Any(r => r.NoteOwner is not null && r.Id == "scale"));

        // note 被删掉后自动消失
        s.Execute(new RemoveNotesCommand([(line, b)]));
        Assert.IsFalse(t.Rows.OfType<NoteRow>().Any());
    }

    /// <summary>在轨道头上单击 (按下 + 松开) 一行的第一个数值的文字。</summary>
    private static void ClickValue(TimelineViewModel t, PropertyRow row, InputModifiers mods = InputModifiers.None, int clickCount = 1)
    {
        var slot = t.ValueSlots(row).Single();
        double x = slot.X + 2, y = CenterY(t, row);
        Assert.AreEqual(HeaderZone.Value0, t.HitTestHeader(x, y).Zone);
        t.HeaderPointerPressed(x, y, mods, PointerButton.Left, clickCount);
        t.HeaderPointerReleased(x, y, mods);
    }

    private static PropertyRow NoteProp(TimelineViewModel t, string id) =>
        t.Rows.OfType<PropertyRow>().Single(r => r.NoteOwner is not null && r.Id == id);

    [TestMethod]
    public void FakeNoteRow_ClickTogglesWord_OneUndoPerClick_KeyframesWhenAnimated()
    {
        var (s, t, line) = Create();
        var a = new Note(NoteKind.Tap, TimeRef.Beat(1));
        s.Execute(new AddNotesCommand([(line, a)]));
        t.Notes.Set([a]);
        var fake = NoteProp(t, "fake");

        // 只有 开 / 关 两个字, 位置、字号同别的数值 (没有勾选框), 单击切换
        var slot = t.ValueSlots(fake).Single();
        var rotation = t.ValueSlots(NoteProp(t, "rotation")).Single();
        Assert.IsTrue(slot.IsChoice);
        Assert.IsFalse(rotation.IsChoice);
        Assert.AreEqual("关", slot.Number);
        Assert.AreEqual(rotation.X, slot.X);
        Assert.AreEqual(rotation.FontSize, slot.FontSize);
        var host = Fakes.HostOf(t);
        int undo = s.History.UndoCount;
        ClickValue(t, fake);
        Assert.IsTrue(a.Properties.IsFake.InitialValue, "单击切换");
        Assert.AreEqual(undo + 1, s.History.UndoCount, "一次一步撤销");
        Assert.AreEqual("开", t.ValueSlots(fake).Single().Number);
        ClickValue(t, fake, InputModifiers.Shift);
        Assert.IsFalse(a.Properties.IsFake.InitialValue, "Shift+单击也是切换 (只有两个值)");
        Assert.AreEqual(undo + 2, s.History.UndoCount);
        s.History.Undo();
        Assert.IsTrue(a.Properties.IsFake.InitialValue);
        s.History.Undo();
        Assert.IsFalse(a.Properties.IsFake.InitialValue);

        // 有关键帧时: 在游标处写 / 改关键帧 (同别的属性)
        t.Playhead.Ms = 0;
        t.ToggleKeyframeAtPlayhead(fake);
        Assert.HasCount(1, a.Properties.IsFake.Keyframes);
        t.Playhead.Ms = 2000;
        ClickValue(t, fake);
        Assert.HasCount(2, a.Properties.IsFake.Keyframes, "游标处新建关键帧");
        Assert.IsTrue(a.Properties.IsFake.Keyframes[1].Value);
        Assert.IsFalse(a.Properties.IsFake.Keyframes[0].Value);
        ClickValue(t, fake);
        Assert.HasCount(2, a.Properties.IsFake.Keyframes, "游标处已有关键帧: 改它");
        Assert.IsFalse(a.Properties.IsFake.Keyframes[1].Value);
        CollectionAssert.DoesNotContain(host.Calls, nameof(FakeTimelineHost.EditValue), "没有弹出输入框");
    }

    [TestMethod]
    public void KindRow_ClickCyclesTapDragHoldFlick_ShiftBackwards_HoldGetsEnd_OneUndo()
    {
        var (s, t, line) = Create();
        var a = new Note(NoteKind.Tap, TimeRef.Beat(1));
        s.Execute(new AddNotesCommand([(line, a)]));
        t.Notes.Set([a]);
        PropertyRow Kind() => NoteProp(t, "kind");
        Assert.IsTrue(t.ValueSlots(Kind()).Single().IsChoice);
        Assert.AreEqual("Tap", t.ValueSlots(Kind()).Single().Number);
        var host = Fakes.HostOf(t);

        int undo = s.History.UndoCount;
        ClickValue(t, Kind());
        Assert.AreEqual(NoteKind.Drag, a.Properties.Kind.InitialValue);
        Assert.AreEqual(undo + 1, s.History.UndoCount);
        Assert.IsNull(a.HoldEnd);

        // 改成 Hold: 同属性面板, 没有结束时间的补一个 (打击后 1 拍), 和种类一起是一步撤销
        ClickValue(t, Kind());
        Assert.AreEqual(NoteKind.Hold, a.Properties.Kind.InitialValue);
        Assert.AreEqual(TimeRef.Beat(2), a.HoldEnd);
        Assert.AreEqual(undo + 2, s.History.UndoCount, "种类和结束时间一步撤销");
        Assert.AreEqual("Hold", t.ValueSlots(Kind()).Single().Number);
        s.History.Undo();
        Assert.AreEqual(NoteKind.Drag, a.Properties.Kind.InitialValue);
        Assert.IsNull(a.HoldEnd);
        s.History.Redo();
        Assert.AreEqual(TimeRef.Beat(2), a.HoldEnd);

        ClickValue(t, Kind());
        Assert.AreEqual(NoteKind.Flick, a.Properties.Kind.InitialValue);
        ClickValue(t, Kind());
        Assert.AreEqual(NoteKind.Tap, a.Properties.Kind.InitialValue, "Flick 之后回到 Tap");

        // Shift+单击往回
        ClickValue(t, Kind(), InputModifiers.Shift);
        Assert.AreEqual(NoteKind.Flick, a.Properties.Kind.InitialValue);
        ClickValue(t, Kind(), InputModifiers.Shift);
        Assert.AreEqual(NoteKind.Hold, a.Properties.Kind.InitialValue);

        // 有关键帧时: 改 / 新建游标处的关键帧
        t.Playhead.Ms = 0;
        t.ToggleKeyframeAtPlayhead(Kind());
        t.Playhead.Ms = 1500;
        ClickValue(t, Kind());
        var kfs = a.Properties.Kind.Keyframes;
        Assert.HasCount(2, kfs);
        Assert.AreEqual(NoteKind.Hold, kfs[0].Value);
        Assert.AreEqual(NoteKind.Flick, kfs[1].Value);
        Assert.AreEqual(Easing.Hold, kfs[1].Easing, "离散属性的关键帧是定格");
        ClickValue(t, Kind());
        Assert.HasCount(2, a.Properties.Kind.Keyframes);
        Assert.AreEqual(NoteKind.Tap, a.Properties.Kind.Keyframes[1].Value);
        CollectionAssert.DoesNotContain(host.Calls, nameof(FakeTimelineHost.EditValue), "没有弹出输入框");
    }

    [TestMethod]
    public void ChoiceValue_NoScrub_DoubleClickIsTwoClicks_NoInputBox()
    {
        var (s, t, line) = Create();
        var a = new Note(NoteKind.Tap, TimeRef.Beat(1));
        s.Execute(new AddNotesCommand([(line, a)]));
        t.Notes.Set([a]);
        var host = Fakes.HostOf(t);
        var kind = NoteProp(t, "kind");
        var slot = t.ValueSlots(kind).Single();
        double x = slot.X + 2, y = CenterY(t, kind);

        // 按下切换一次; 之后拖动不会改值, 也不算拖动数值
        int undo = s.History.UndoCount;
        t.HeaderPointerPressed(x, y, InputModifiers.None, PointerButton.Left, 1);
        Assert.AreEqual(NoteKind.Drag, a.Properties.Kind.InitialValue);
        t.HeaderPointerMoved(x + 80, y, InputModifiers.None);
        Assert.IsFalse(t.IsHeaderScrubbing);
        Assert.IsFalse(t.IsInteracting);
        t.HeaderPointerMoved(x + 200, y, InputModifiers.Shift);
        t.HeaderPointerReleased(x + 200, y, InputModifiers.None);
        Assert.AreEqual(NoteKind.Drag, a.Properties.Kind.InitialValue);
        Assert.AreEqual(undo + 1, s.History.UndoCount);

        // 双击 = 两次单击 (各一步撤销), 不弹出输入框
        var fake = NoteProp(t, "fake");
        ClickValue(t, fake, clickCount: 1);
        ClickValue(t, fake, clickCount: 2);
        Assert.IsFalse(a.Properties.IsFake.InitialValue);
        Assert.AreEqual(undo + 3, s.History.UndoCount);
        Assert.IsEmpty(host.Calls.Where(c => c is nameof(FakeTimelineHost.EditValue) or nameof(FakeTimelineHost.EditInValue)).ToList());
    }

    [TestMethod]
    public void NoteRow_ListsAllNotes_ClickDragTailMarquee_LikeOldVersion()
    {
        var (s, t, line) = Create();
        var a = new Note(NoteKind.Tap, TimeRef.Beat(2));                                // x = 100
        var h = new Note(NoteKind.Hold, TimeRef.Beat(4)) { HoldEnd = TimeRef.Beat(6) };  // x = 200 .. 300
        s.Execute(new AddNotesCommand([(line, a), (line, h)]));
        Assert.IsFalse(t.Rows.OfType<NoteRow>().Any(), "判定线没展开、没选中 note 时没有 note 行");

        // 展开判定线: 属性下面是 note 行, 列出所有 note
        t.ExpandLine(line);
        var nr = t.Rows.OfType<NoteRow>().Single();
        Assert.IsNull(nr.Note);
        Assert.IsGreaterThan(t.Rows.ToList().IndexOf(t.Rows.OfType<PropertyRow>().Last(r => ReferenceEquals(r.Owner, line))), t.Rows.ToList().IndexOf(nr));
        var spans = t.NoteSpansOf(line);
        Assert.HasCount(2, spans);
        Assert.IsFalse(spans[0].IsHold);
        Assert.IsTrue(spans[1].IsHold);
        Assert.AreEqual(3000, spans[1].EndMs, 1e-9);
        double y = CenterY(t, nr);
        Assert.AreEqual(new NoteHit(line, a, false), t.HitTestNote(103, y));
        Assert.AreEqual(new NoteHit(line, h, false), t.HitTestNote(198, y));
        Assert.AreEqual(new NoteHit(line, h, true), t.HitTestNote(299, y));
        Assert.IsNull(t.HitTestNote(150, y));

        void Drag(double x0, double x1, InputModifiers mods = InputModifiers.None)
        {
            t.GraphPointerPressed(x0, y, mods, PointerButton.Left, 1);
            for (double x = x0; Math.Abs(x - x1) > 3; x += Math.Sign(x1 - x0) * 3) t.GraphPointerMoved(x, y, mods);
            t.GraphPointerMoved(x1, y, mods);
            t.GraphPointerReleased(x1, y, mods);
        }

        // 单击选中
        Drag(100, 100);
        CollectionAssert.AreEquivalent(new[] { a }, t.Notes.Items.ToArray());
        y = CenterY(t, t.Rows.OfType<NoteRow>().Single());

        // 拖动: 吸附到拍 3, 一步撤销
        Drag(100, 152);
        Assert.AreEqual(TimeRef.Beat(3), a.HitTime);
        Assert.AreEqual("移动 note", s.History.UndoDescription);
        s.History.Undo();
        Assert.AreEqual(TimeRef.Beat(2), a.HitTime);

        // 一直吸附时按住 Shift: 不吸附
        Drag(100, 152, InputModifiers.Shift);
        Assert.AreEqual(1515.625, s.Chart.Rulers.ToMs(a.HitTime), 1e-6);
        s.History.Undo();

        // Shift 加选, 一起拖动 (Hold 结尾跟着走)
        Drag(200, 200, InputModifiers.Shift);
        CollectionAssert.AreEquivalent(new[] { a, h }, t.Notes.Items.ToArray());
        y = CenterY(t, t.Rows.OfType<NoteRow>().Single());
        Drag(200, 250);
        Assert.AreEqual(TimeRef.Beat(3), a.HitTime);
        Assert.AreEqual(TimeRef.Beat(5), h.HitTime);
        Assert.AreEqual(TimeRef.Beat(7), h.HoldEnd);
        s.History.Undo();
        Assert.AreEqual(TimeRef.Beat(2), a.HitTime);
        Assert.AreEqual(TimeRef.Beat(6), h.HoldEnd);

        // 单击 (不拖) 已选中的: 只选它
        Drag(200, 200);
        CollectionAssert.AreEquivalent(new[] { h }, t.Notes.Items.ToArray());
        y = CenterY(t, t.Rows.OfType<NoteRow>().Single());

        // 拖 Hold 尾巴改长度 (吸附); 拖到打击时刻之前 => 最短一个细分
        Drag(300, 352);
        Assert.AreEqual(TimeRef.Beat(4), h.HitTime);
        Assert.AreEqual(TimeRef.Beat(7), h.HoldEnd);
        Assert.AreEqual("修改 Hold 长度", s.History.UndoDescription);
        Drag(350, 150);
        Assert.AreEqual(TimeRef.Beat(4.25), h.HoldEnd);
        s.History.Undo();
        s.History.Undo();
        Assert.AreEqual(TimeRef.Beat(6), h.HoldEnd);

        // 框选 (在 note 行空白处按下: 先取消选中)
        Drag(50, 260);
        CollectionAssert.AreEquivalent(new[] { a, h }, t.Notes.Items.ToArray());
        // Ctrl+单击切换
        Drag(100, 100, InputModifiers.Ctrl);
        CollectionAssert.AreEquivalent(new[] { h }, t.Notes.Items.ToArray());
        // 单击空白处: 取消选中
        Drag(50, 50);
        Assert.AreEqual(0, t.Notes.Count);

        // 折叠判定线后没有 note 行; 选中 note 时出现
        t.ToggleExpand(RowOf(t, line));
        Assert.IsFalse(t.Rows.OfType<NoteRow>().Any());
        t.Notes.Set([a]);
        Assert.AreSame(a, t.Rows.OfType<NoteRow>().Single().Note);
    }

    // ================= 吸附目标 =================

    [TestMethod]
    public void DragKeyframe_SnapsToOtherKeyframeAndNote()
    {
        var (s, t, line) = Create();
        t.ToggleExpand(RowOf(t, line));
        var rot = t.Rows.OfType<PropertyRow>().Single(r => r.Id == "rotation");
        line.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Beat(1), 0));            // x = 50
        line.Properties.Position.Add(new Keyframe<Core.Mathematics.Vec2>(TimeRef.Ms(1230), default)); // 不在网格上
        line.AddNote(new Note(NoteKind.Tap, TimeRef.Ms(2370)));
        s.MarkDirty();
        double y = CenterY(t, rot);

        // 1220ms: 网格 1250 (3px) 比关键帧 1230 (1px) 远
        t.GraphPointerPressed(50, y, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(80, y, InputModifiers.None);
        t.GraphPointerMoved(122, y, InputModifiers.None);
        Assert.AreEqual(TimeRef.Ms(1230), line.Properties.Rotation.Keyframes.Single().Time);
        // 2360ms: note 2370 (1px) 比网格 2375 (1.5px) 近
        t.GraphPointerMoved(236, y, InputModifiers.None);
        Assert.AreEqual(TimeRef.Ms(2370), line.Properties.Rotation.Keyframes.Single().Time);
        t.GraphPointerReleased(236, y, InputModifiers.None);
    }

    [TestMethod]
    public void Snapper_TargetsAndTies()
    {
        var s = new DocumentSession();
        var rulers = s.Chart.Rulers;
        var snapper = new Snapper();
        // 1240ms: 网格 1250 (1px) 与目标 1230 (1px) 一样近 => 网格优先
        Assert.IsTrue(snapper.TrySnap(1240, rulers, 0.1, out var r, out double d, targets: [TimeRef.Ms(1230)]));
        Assert.AreEqual(TimeRef.Beat(2.5), r);
        Assert.AreEqual(10, d, 1e-9);
        // 目标更近
        Assert.AreEqual(TimeRef.Ms(1235), snapper.Snap(1236, rulers, 0.1, targets: [TimeRef.Ms(1235)]));
        // 超出阈值: 不吸附, 落在最小单位 (1/32 拍) 上
        Assert.IsFalse(snapper.TrySnap(1100, rulers, 1, out var free, out _, targets: [TimeRef.Ms(1300)]));
        Assert.AreEqual(TimeRef.Beat(2.1875), free);
        Assert.AreEqual(TimeRef.Beat(2.21875), snapper.Place(1105, rulers, +1));
        Assert.AreEqual(TimeRef.Beat(2.1875), snapper.Place(1105, rulers, -1));
        Assert.AreEqual(TimeRef.Beat(2.1875), snapper.Place(1093.75, rulers, +1)); // 恰好在单位上不跳格
        Assert.AreEqual(1100, snapper.PlaceMs(1100, rulers, free: true)); // 自由游标
        // 游标严格更近时选游标
        Assert.AreEqual(snapper.Place(1239, rulers), snapper.Snap(1240, rulers, 0.1, playheadMs: 1239, targets: [TimeRef.Ms(1230)]));
        // 是否吸附: "吸附"开关与 Shift 异或 (默认关闭, 同旧版: 按住 Shift 才吸附); Alt 不再影响
        Assert.IsFalse(snapper.Enabled);
        Assert.IsFalse(snapper.ShouldSnap(InputModifiers.None));
        Assert.IsTrue(snapper.ShouldSnap(InputModifiers.Shift));
        Assert.IsFalse(snapper.ShouldSnap(InputModifiers.Alt));
        snapper.Enabled = true;
        Assert.IsTrue(snapper.ShouldSnap(InputModifiers.None));
        Assert.IsFalse(snapper.ShouldSnap(InputModifiers.Shift));
    }

    // ================= 工作区 =================

    [TestMethod]
    public void WorkArea_DragHandles_Snap_EscAndReset()
    {
        var (s, t, _) = Create();
        Assert.AreEqual((0.0, t.DurationMs), t.WorkAreaMs);
        Assert.AreEqual(WorkAreaZone.Start, t.HitTestWorkArea(3));

        int modelChanges = 0;
        s.ModelChanged += (_, _) => modelChanges++;
        t.RulerPointerPressed(0, InputModifiers.None, onWorkAreaBar: true);
        t.RulerPointerMoved(148, InputModifiers.None);
        t.RulerPointerReleased();
        Assert.AreEqual(TimeRef.Beat(3), s.Metadata.WorkAreaStart);
        Assert.AreEqual(0, t.Playhead.Ms, 1e-9); // 拖手柄不动游标

        // 工作区修改可撤销 (一次拖动一条记录), 但不算谱面修改 (不让帧缓存失效)
        Assert.AreEqual(1, s.History.UndoCount);
        Assert.IsTrue(s.History.Undo());
        Assert.IsNull(s.Metadata.WorkAreaStart);
        Assert.IsTrue(s.History.Redo());
        Assert.AreEqual(TimeRef.Beat(3), s.Metadata.WorkAreaStart);
        Assert.AreEqual(0, modelChanges);
        Assert.IsTrue(s.IsDirty);

        // 整体移动 (按住中间; 终点不在合成结尾, 否则右移会被合成结尾挡住)
        t.Playhead.Ms = 5000;
        t.SetWorkAreaEndCommand.Execute(null);
        Assert.AreEqual(WorkAreaZone.Body, t.HitTestWorkArea(300));
        t.RulerPointerPressed(300, InputModifiers.None, onWorkAreaBar: true);
        t.RulerPointerMoved(351, InputModifiers.None);
        t.RulerPointerReleased();
        Assert.AreEqual(2000, t.WorkAreaMs.Start, 1e-6);

        // Esc 恢复
        t.RulerPointerPressed(200, InputModifiers.None, onWorkAreaBar: true);
        t.RulerPointerMoved(400, InputModifiers.None);
        t.CancelInteraction();
        Assert.AreEqual(2000, t.WorkAreaMs.Start, 1e-6);

        // 起点不能越过终点
        t.Playhead.Ms = 3000;
        t.SetWorkAreaEndCommand.Execute(null);
        t.RulerPointerPressed(200, InputModifiers.None, onWorkAreaBar: true);
        t.RulerPointerMoved(900, InputModifiers.Shift);
        t.RulerPointerReleased();
        Assert.IsLessThan(3000, t.WorkAreaMs.Start);

        // 双击恢复为整个合成
        t.RulerPointerPressed(250, InputModifiers.None, onWorkAreaBar: true, clickCount: 2);
        t.RulerPointerReleased();
        Assert.IsNull(s.Metadata.WorkAreaStart);
        Assert.IsNull(s.Metadata.WorkAreaEnd);
        s.History.Undo();
        Assert.IsNotNull(s.Metadata.WorkAreaEnd);
    }

    // ================= 空白处单击取消选择 =================

    [TestMethod]
    public void ClickOnEmptyGraph_DeselectsLayers_DragStillMarquees_ModifiersKeep()
    {
        var (s, t, line) = Create();
        var row = RowOf(t, line);
        double below = t.Rows.Last().Bottom - t.ScrollY + 30;
        Assert.IsLessThan(400.0, below, "视口里有空白");

        void SelectLine()
        {
            t.Selection.SelectLine(line, toggle: false);
            Assert.IsTrue(t.Selection.IsLineSelected(line));
        }

        // 单击图层下面的空白处: 取消选中图层
        SelectLine();
        t.GraphPointerPressed(300, below, InputModifiers.None, PointerButton.Left, 1);
        Assert.IsTrue(t.Selection.IsLineSelected(line), "按下时还没取消 (可能是框选)");
        t.GraphPointerReleased(301, below + 1, InputModifiers.None);
        Assert.IsFalse(t.Selection.IsLineSelected(line));
        Assert.IsEmpty(t.Selection.Nodes);

        // 拖动: 框选 (没框到东西时图层选择不变)
        SelectLine();
        t.GraphPointerPressed(300, below, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(400, below + 20, InputModifiers.None);
        Assert.IsNotNull(t.Marquee);
        t.GraphPointerReleased(400, below + 20, InputModifiers.None);
        Assert.IsTrue(t.Selection.IsLineSelected(line), "框选没有框到东西: 保持");

        // Ctrl / Shift + 单击空白处: 不取消
        foreach (var mods in new[] { InputModifiers.Ctrl, InputModifiers.Shift })
        {
            t.GraphPointerPressed(300, below, mods, PointerButton.Left, 1);
            t.GraphPointerReleased(300, below, mods);
            Assert.IsTrue(t.Selection.IsLineSelected(line), $"{mods}");
        }

        // 判定线行里图层条以外的空白处 (入点之前): 同样取消
        s.Execute(new Axphi.Core.History.SetValueCommand<TimeRef?>("入点", line, "start", v => line.Start = v, line.Start, TimeRef.Beat(4)));
        double ry = CenterY(t, row);
        Assert.AreEqual(LayerBarZone.None, t.HitTestLayerBar(row, t.MsToX(500)));
        SelectLine();
        t.GraphPointerPressed(t.MsToX(500), ry, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerReleased(t.MsToX(500), ry, InputModifiers.None);
        Assert.IsFalse(t.Selection.IsLineSelected(line));
        // 图层条上单击照常选中
        t.GraphPointerPressed(t.MsToX(3000), ry, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerReleased(t.MsToX(3000), ry, InputModifiers.None);
        Assert.IsTrue(t.Selection.IsLineSelected(line));
    }

    [TestMethod]
    public void ClickOnEmptyHeader_DeselectsEverything_ShiftCtrlKeep()
    {
        var (s, t, line) = Create();
        var rot = line.Properties.Rotation;
        rot.Add(new Keyframe<double>(TimeRef.Beat(2), 5));
        s.MarkDirty();
        double below = t.Rows.Last().Bottom - t.ScrollY + 30;
        t.Selection.SelectLine(line, toggle: false);
        t.Selection.SelectKeyframes([new KeyframeRef(rot, rot.Keyframes[0])]);
        foreach (var mods in new[] { InputModifiers.Ctrl, InputModifiers.Shift })
        {
            t.HeaderPointerPressed(20, below, mods, PointerButton.Left, 1);
            Assert.IsTrue(t.Selection.IsLineSelected(line), $"{mods}");
        }
        t.HeaderPointerPressed(20, below, InputModifiers.None, PointerButton.Left, 1);
        t.HeaderPointerReleased(20, below, InputModifiers.None);
        Assert.IsEmpty(t.Selection.Nodes);
        Assert.IsEmpty(t.Selection.Keyframes);
    }

    [TestMethod]
    public void WorkArea_DragBody_StaysInsideComposition_KeepsLength()
    {
        var (s, t, _) = Create();
        t.Playhead.Ms = 1000;
        t.SetWorkAreaStartCommand.Execute(null);
        t.Playhead.Ms = 3000;
        t.SetWorkAreaEndCommand.Execute(null);
        Assert.AreEqual((1000.0, 3000.0), t.WorkAreaMs);

        // 往左拖过头: 起点停在 0, 长度不变 (以前会变成负的)
        double mid = t.MsToX(2000);
        Assert.AreEqual(WorkAreaZone.Body, t.HitTestWorkArea(mid));
        t.RulerPointerPressed(mid, InputModifiers.None, onWorkAreaBar: true);
        t.RulerPointerMoved(mid - 5000, InputModifiers.None);
        Assert.AreEqual(0, t.WorkAreaMs.Start, 1e-6);
        Assert.AreEqual(2000, t.WorkAreaMs.End, 1e-6);
        t.RulerPointerReleased();
        Assert.AreEqual(0, t.WorkAreaMs.Start, 1e-6);
        Assert.AreEqual(2000, t.WorkAreaMs.End - t.WorkAreaMs.Start, 1e-6);

        // 往右拖过头: 终点停在合成结尾, 长度不变
        mid = t.MsToX(1000);
        t.RulerPointerPressed(mid, InputModifiers.None, onWorkAreaBar: true);
        t.RulerPointerMoved(mid + t.DurationMs * t.PxPerMs * 3, InputModifiers.None);
        t.RulerPointerReleased();
        Assert.AreEqual(t.DurationMs, t.WorkAreaMs.End, 1e-6);
        Assert.AreEqual(2000, t.WorkAreaMs.End - t.WorkAreaMs.Start, 1e-6);

        // 起点手柄往左拖过头: 停在 0
        double sx = t.MsToX(t.WorkAreaMs.Start);
        t.RulerPointerPressed(sx, InputModifiers.None, onWorkAreaBar: true);
        t.RulerPointerMoved(sx - t.DurationMs * t.PxPerMs * 3, InputModifiers.None);
        t.RulerPointerReleased();
        Assert.AreEqual(0, t.WorkAreaMs.Start, 1e-6);
        Assert.IsTrue(s.Metadata.WorkAreaStart is { } ws && s.Chart.Rulers.ToMs(ws) >= 0);
    }

    [TestMethod]
    public void Playhead_RulerDrag_ClampedToComposition()
    {
        var (_, t, _) = Create();
        t.RulerPointerPressed(10, InputModifiers.None);
        t.RulerPointerMoved(-500, InputModifiers.None);
        Assert.AreEqual(0, t.Playhead.Ms, 1e-9);
        t.RulerPointerMoved(1e7, InputModifiers.None);
        Assert.AreEqual(t.DurationMs, t.Playhead.Ms, 1e-9);
        t.RulerPointerReleased();
    }

    [TestMethod]
    public void WorkArea_KeyboardSetsFromPlayhead()
    {
        var (s, t, _) = Create();
        t.Playhead.Ms = 2000;
        t.SetWorkAreaEndCommand.Execute(null);
        Assert.AreEqual(TimeRef.Beat(4), s.Metadata.WorkAreaEnd);
        t.Playhead.Ms = 500;
        t.SetWorkAreaStartCommand.Execute(null);
        Assert.AreEqual((500.0, 2000.0), t.WorkAreaMs);

        // 起点设到终点之后: 终点恢复为结尾
        t.Playhead.Ms = 5000;
        t.SetWorkAreaStartCommand.Execute(null);
        Assert.AreEqual((5000.0, t.DurationMs), t.WorkAreaMs);
    }

    // ================= 边缘自动滚动 =================

    [TestMethod]
    public void AutoScroll_WhileDraggingPlayheadNearEdge()
    {
        var (_, t, _) = Create();
        Assert.IsFalse(t.AutoScrollTick()); // 没在拖
        t.RulerPointerPressed(500, InputModifiers.None);
        Assert.IsFalse(t.AutoScrollTick()); // 不在边缘
        t.RulerPointerMoved(995, InputModifiers.None);
        double before = t.ScrollMs;
        Assert.IsTrue(t.AutoScrollTick());
        Assert.IsGreaterThan(before, t.ScrollMs);
        Assert.AreEqual(t.Grid.QuantizeTime(t.XToMs(995)), t.Playhead.Ms, 1e-6);
        t.RulerPointerReleased();
        Assert.IsFalse(t.AutoScrollTick());
    }

    [TestMethod]
    public void AutoScroll_KeyframeDragFollowsPointer()
    {
        var (s, t, line) = Create();
        t.ToggleExpand(RowOf(t, line));
        var rot = t.Rows.OfType<PropertyRow>().Single(r => r.Id == "rotation");
        line.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Beat(1), 0));
        s.MarkDirty();
        double y = CenterY(t, rot);
        t.GraphPointerPressed(50, y, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(990, y, InputModifiers.Shift);
        for (int i = 0; i < 5; i++) t.AutoScrollTick();
        Assert.AreEqual(t.XToMs(990), s.Chart.Rulers.ToMs(line.Properties.Rotation.Keyframes.Single().Time), 1e-6);
        t.GraphPointerReleased(990, y, InputModifiers.Shift);
    }

    // ================= 父级 =================

    [TestMethod]
    public void PickWhip_SetsParent_RejectsCycles_Undoable()
    {
        var (s, t, line1) = Create();
        t.NewLineCommand.Execute(null);
        var line2 = s.Chart.Lines[1];
        var row1 = RowOf(t, line1);
        var row2 = RowOf(t, line2);
        double wx = t.Layout.ParentWhipX + 5;
        Assert.AreEqual(HeaderZone.ParentWhip, t.HitTestHeader(wx, CenterY(t, row2)).Zone);

        t.HeaderPointerPressed(wx, CenterY(t, row2), InputModifiers.None, PointerButton.Left, 1);
        t.HeaderPointerMoved(100, CenterY(t, row1), InputModifiers.None);
        Assert.IsNotNull(t.PickWhip);
        t.HeaderPointerReleased(100, CenterY(t, row1), InputModifiers.None);
        Assert.AreEqual(line1.Id, line2.ParentId);
        Assert.AreEqual("1", t.ParentName(line2));
        Assert.AreEqual("设置父级", s.History.UndoDescription);

        // 成环: 拒绝
        Assert.IsFalse(t.CanSetParent(line1, line2));
        Assert.IsFalse(t.SetParent(line1, line2));
        Assert.IsNull(line1.ParentId);
        var choices = t.ParentChoices(line1);
        Assert.IsTrue(choices[0].IsChecked);
        Assert.IsFalse(choices.Single(c => c.Header == "2").IsEnabled);

        // 点击父级列 (松开时) 请求下拉; 选 "无"
        LineRow? requested = null;
        Fakes.HostOf(t).OnShowParentMenu += r => requested = r;
        double mx = t.Layout.ValueX + 10;
        Assert.AreEqual(HeaderZone.ParentMenu, t.HitTestHeader(mx, CenterY(t, RowOf(t, line2))).Zone);
        t.HeaderPointerPressed(mx, CenterY(t, RowOf(t, line2)), InputModifiers.None, PointerButton.Left, 1);
        Assert.IsNull(requested);
        t.HeaderPointerReleased(mx, CenterY(t, RowOf(t, line2)), InputModifiers.None);
        Assert.AreSame(line2, requested!.Line);
        t.ParentChoices(line2)[0].Execute!();
        Assert.IsNull(line2.ParentId);
        s.History.Undo();
        Assert.AreEqual(line1.Id, line2.ParentId);
        s.History.Undo();
        Assert.IsNull(line2.ParentId);
    }

    // ================= 流速模式 =================

    [TestMethod]
    public void SpeedRowHeader_TogglesSpeedMode()
    {
        var (s, t, line) = Create();
        t.ToggleExpand(RowOf(t, line));
        var speed = t.Rows.OfType<PropertyRow>().Single(r => r.Id == "speed");
        double x = t.Layout.SpeedModeX + 5, y = CenterY(t, speed);
        Assert.AreEqual(HeaderZone.SpeedMode, t.HitTestHeader(x, y).Zone);
        Assert.AreNotEqual(HeaderZone.SpeedMode, t.HitTestHeader(x, CenterY(t, t.Rows.OfType<PropertyRow>().Single(r => r.Id == "rotation"))).Zone);

        var before = line.SpeedMode;
        t.HeaderPointerPressed(x, y, InputModifiers.None, PointerButton.Left, 1);
        t.HeaderPointerReleased(x, y, InputModifiers.None);
        Assert.AreNotEqual(before, line.SpeedMode);
        s.History.Undo();
        Assert.AreEqual(before, line.SpeedMode);
    }
}
