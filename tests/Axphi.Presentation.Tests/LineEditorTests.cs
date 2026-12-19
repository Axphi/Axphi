using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Editing;
using Axphi.Presentation.Input;
using Axphi.Presentation.LineEditor;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>
/// 视口 1700×1000: 每单位 100 像素, x=0 在 850; 判定线 y=820; 0.25 px/ms; 120 BPM → 每拍 125 像素。
/// 游标在 0, 所以第 b 拍在 y = 820 - 125b。
/// </summary>
[TestClass]
public sealed class LineEditorTests
{
    private const double Cx = 850, Ppu = 100, JudgeY = 820, BeatPx = 125;

    private static double Y(double beat) => JudgeY - beat * BeatPx;
    private static double X(double x) => Cx + x * Ppu;

    private static (DocumentSession S, LineEditorViewModel E, JudgeLine Line) Create()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        var e = new LineEditorViewModel(s, t.Playhead, t.Grid, t.Selection, t, new NoteSelection(s));
        e.SetViewport(1700, 1000);
        return (s, e, s.Chart.Lines[0]);
    }

    private static void Click(LineEditorViewModel e, double x, double y, InputModifiers mods = InputModifiers.None)
    {
        e.PointerPressed(x, y, mods);
        e.PointerReleased(mods);
    }

    [TestMethod]
    public void NoNoteInFrozenTime_HoldMaySpanIt()
    {
        var (s, e, line) = Create();
        s.Chart.Tempo.SetKeyframes([new(TimeRef.Ms(500), 0), new(TimeRef.Ms(1500), 120)]);
        e.Layout = CenterLayout.Overlay;
        Click(e, X(1), Y(2));
        Assert.IsEmpty(line.Notes);
        e.PlaceHoldCommand.Execute(null);
        Click(e, X(1), Y(0));
        Click(e, X(1), Y(2));
        Assert.IsEmpty(line.Notes);
        Click(e, X(1), Y(4));
        Assert.HasCount(1, line.Notes);
        Assert.AreEqual(2000d, s.Chart.Time.ToMs(line.Notes[0].HoldEnd!.Value));
    }

    [TestMethod]
    public void ExitEditMode_CancelsDragAndReturnsToPreview()
    {
        var (s, e, line) = Create();
        Assert.IsFalse(e.ExitEditMode(), "不在编辑模式时不处理");
        e.Layout = CenterLayout.Overlay;
        int notes = line.Notes.Count;
        e.PointerPressed(X(0), Y(1), InputModifiers.None);
        e.PointerMoved(X(1), Y(2), InputModifiers.None);
        Assert.IsTrue(e.ExitEditMode());
        Assert.AreEqual(CenterLayout.Preview, e.Layout);
        Assert.IsFalse(e.IsInteracting);
        Assert.HasCount(notes, line.Notes);
        Assert.IsFalse(s.History.CanUndo, "拖动被取消, 没有留下撤销记录");
    }

    private static void Drag(LineEditorViewModel e, double x0, double y0, double x1, double y1, InputModifiers mods = InputModifiers.None)
    {
        e.PointerPressed(x0, y0, mods);
        e.PointerMoved((x0 + x1) / 2, (y0 + y1) / 2, mods);
        e.PointerMoved(x1, y1, mods);
        e.PointerReleased(mods);
    }

    [TestMethod]
    public void SnapTime_AlsoSnapsToTupletRulers_AndGridFollowsMeter()
    {
        var (s, e, _) = Create();
        // 第 1 小节 (0~4 拍) 变成三连音
        Assert.IsTrue(e.Timeline.RulerService.MakeTuplet(0, 1, TupletMode.PerPulse, 3));
        var r = s.Chart.Rulers.Rulers.Single(x => !x.IsRoot);
        Assert.AreEqual(new TimeRef(r.Id, 1), e.SnapTime(500.0 / 3 + 5, snap: true)); // 1/3 拍附近
        // 三连音尺是这一小节的显示尺: 母尺的 1/4 拍被它代替, 不吸附
        Assert.AreEqual(new TimeRef(r.Id, 1), e.SnapTime(125 + 3, snap: true));
        // 把母尺设为显示尺: 又吸附到母尺的 1/4 拍 (更近)
        e.Timeline.Grid.SetDisplayRulerChosen(RulerId.Beat, true);
        Assert.AreEqual(TimeRef.Beat(0.25), e.SnapTime(125 + 3, snap: true));
        Assert.IsEmpty(e.DerivedRulerGrid(), "三连音尺被盖住, 不画");
        e.Timeline.Grid.SetDisplayRulerChosen(RulerId.Beat, false);
        Assert.IsNotEmpty(e.DerivedRulerGrid());

        // 3/4: 第 3 拍处是小节线 (2 级), 标签为小节号
        s.Chart.Meters.SetPoints([new MeterPoint(0, new TimeSignature(3, 4))]);
        var grid = e.BeatGrid();
        Assert.IsTrue(grid.Any(g => g.Level == 2 && g.Label == "2" && Math.Abs(g.Y - Y(3)) < 1e-6));
        Assert.IsTrue(grid.Any(g => g.Level == 1 && g.Label == "2.2" && Math.Abs(g.Y - Y(4)) < 1e-6));
    }

    [TestMethod]
    public void Click_PlacesSnappedTap_AndSelectsIt()
    {
        var (s, e, line) = Create();
        Click(e, X(1.9), Y(0.96));

        Assert.HasCount(1, line.Notes);
        var n = line.Notes[0];
        Assert.AreEqual(NoteKind.Tap, n.Properties.Kind.InitialValue);
        Assert.AreEqual(TimeRef.Beat(1), n.HitTime);
        Assert.AreEqual(new Vec2(2, 0), n.Properties.Position.InitialValue);
        Assert.IsTrue(e.Selection.Contains(n));

        s.History.Undo();
        Assert.IsEmpty(line.Notes);
    }

    [TestMethod]
    public void Hold_DragUpSetsLength_OneUndoStep()
    {
        var (s, e, line) = Create();
        e.SetPlacementKindCommand.Execute(NoteKind.Hold);
        Drag(e, X(0), Y(1), X(0), Y(3));

        Assert.HasCount(1, line.Notes);
        Assert.AreEqual(TimeRef.Beat(1), line.Notes[0].HitTime);
        Assert.AreEqual(TimeRef.Beat(3), line.Notes[0].HoldEnd);
        Assert.AreEqual(1, s.History.UndoCount);

    }

    [TestMethod]
    public void Hold_TwoClicks_StartThenEnd_LikeOldVersion()
    {
        var (s, e, line) = Create();
        e.SetPlacementKindCommand.Execute(NoteKind.Hold);

        // 第一次单击: 只定起点, 不放 note
        Click(e, X(4), Y(2));
        Assert.IsEmpty(line.Notes);
        Assert.IsNotNull(e.PendingHold);
        StringAssert.Contains(e.PlacementHint, "结束位置");

        // 移动指针: 预览横向锁定在起点, 从起点画到指针处
        e.PointerMoved(X(-2), Y(5), InputModifiers.None);
        Assert.AreEqual((4.0, 1000.0, 2500.0), e.GhostHold);

        // 第二次单击确定结尾 (横向用起点的)
        Click(e, X(-2), Y(5));
        Assert.HasCount(1, line.Notes);
        Assert.AreEqual(TimeRef.Beat(2), line.Notes[0].HitTime);
        Assert.AreEqual(TimeRef.Beat(5), line.Notes[0].HoldEnd);
        Assert.AreEqual(new Vec2(4, 0), line.Notes[0].Properties.Position.InitialValue);
        Assert.IsNull(e.PendingHold);
        Assert.AreEqual(1, s.History.UndoCount);

        // 终点不晚于起点: 最短长度 (一个细分)
        Click(e, X(1), Y(3));
        Click(e, X(1), Y(2));
        Assert.AreEqual(TimeRef.Beat(3.25), line.Notes.Single(n => n.HitTime == TimeRef.Beat(3)).HoldEnd);

        // Esc 先取消待定的 Hold, 不关闭编辑区; 换种类也取消
        Click(e, X(0), Y(6));
        Assert.IsTrue(e.Escape());
        Assert.IsNull(e.PendingHold);
        Click(e, X(0), Y(6));
        e.SetPlacementKindCommand.Execute(NoteKind.Tap);
        Assert.IsNull(e.PendingHold);
        Assert.HasCount(2, line.Notes);
    }

    [TestMethod]
    public void DragNote_MovesTimeAndX_Snapped_OneUndoStep()
    {
        var (s, e, line) = Create();
        Click(e, X(0), Y(1));
        int before = s.History.UndoCount;

        Drag(e, X(0), Y(1), X(1.1), Y(2.05));
        var n = line.Notes[0];
        Assert.AreEqual(TimeRef.Beat(2), n.HitTime);
        Assert.AreEqual(new Vec2(1, 0), n.Properties.Position.InitialValue);
        Assert.AreEqual(before + 1, s.History.UndoCount);

        s.History.Undo();
        Assert.AreEqual(TimeRef.Beat(1), n.HitTime);
        Assert.AreEqual(Vec2.Zero, n.Properties.Position.InitialValue);
    }

    [TestMethod]
    public void DragAnimatedNote_TranslatesAllKeyframes()
    {
        var (s, e, line) = Create();
        var note = new Note(NoteKind.Tap, TimeRef.Beat(1));
        IAnimatedProperty pos = note.Properties.Position;
        pos.AddKeyframe(pos.CreateKeyframe(TimeRef.Beat(0), new Vec2(-2, 1), Easing.Linear));
        pos.AddKeyframe(pos.CreateKeyframe(TimeRef.Beat(2), new Vec2(2, 1), Easing.Linear));
        s.Execute(new Core.Editing.AddNotesCommand([(line, note)], "add"));

        Assert.AreEqual(0, e.Notes[0].X, 1e-9); // 打击时刻在两帧中间
        Drag(e, X(0), Y(1), X(3), Y(1));

        Assert.AreEqual(new Vec2(1, 1), (Vec2)pos.KeyframeList[0].BoxedValue);
        Assert.AreEqual(new Vec2(5, 1), (Vec2)pos.KeyframeList[1].BoxedValue);
        Assert.AreEqual(3, e.Notes[0].X, 1e-9);
        Assert.AreEqual(TimeRef.Beat(1), note.HitTime);

        s.History.Undo();
        Assert.AreEqual(new Vec2(-2, 1), (Vec2)pos.KeyframeList[0].BoxedValue);
    }

    [TestMethod]
    public void DragSelectedHoldTail_ChangesLength()
    {
        var (_, e, line) = Create();
        e.SetPlacementKindCommand.Execute(NoteKind.Hold);
        Drag(e, X(0), Y(1), X(0), Y(2));
        Assert.AreEqual(EditorHitPart.HoldTail, e.HitTest(X(0), Y(2)).Part);

        Drag(e, X(0), Y(2), X(0.4), Y(4));
        Assert.AreEqual(TimeRef.Beat(1), line.Notes[0].HitTime);
        Assert.AreEqual(TimeRef.Beat(4), line.Notes[0].HoldEnd);
        Assert.AreEqual(Vec2.Zero, line.Notes[0].Properties.Position.InitialValue);
    }

    [TestMethod]
    public void CancelDuringMove_RollsBack()
    {
        var (_, e, line) = Create();
        Click(e, X(0), Y(1));
        e.PointerPressed(X(0), Y(1), InputModifiers.None);
        e.PointerMoved(X(2), Y(3), InputModifiers.None);
        Assert.AreEqual(TimeRef.Beat(3), line.Notes[0].HitTime);
        e.CancelInteraction();
        Assert.AreEqual(TimeRef.Beat(1), line.Notes[0].HitTime);
        Assert.AreEqual(Vec2.Zero, line.Notes[0].Properties.Position.InitialValue);
    }

    [TestMethod]
    public void DragOnEmpty_MarqueeSelects_DoesNotPlace()
    {
        var (_, e, line) = Create();
        Click(e, X(-2), Y(1));
        Click(e, X(2), Y(1));
        Click(e, X(2), Y(3));
        Assert.HasCount(3, line.Notes);

        Drag(e, X(-4), Y(0.5), X(4), Y(1.5));
        Assert.HasCount(3, line.Notes);
        Assert.AreEqual(2, e.Selection.Count);
        Assert.IsFalse(e.Selection.Contains(line.Notes[2]));

        // Ctrl 点击切换
        Click(e, X(2), Y(3), InputModifiers.Ctrl);
        Assert.AreEqual(3, e.Selection.Count);
    }

    [TestMethod]
    public void Wheel_ScrubsPlayhead_CtrlZooms()
    {
        var (_, e, _) = Create();
        e.Wheel(1, ctrl: false);
        Assert.IsGreaterThan(0, e.Playhead.Ms);
        double z = e.PxPerMs;
        e.Wheel(1, ctrl: true);
        Assert.IsGreaterThan(z, e.PxPerMs);
    }

    [TestMethod]
    public void TimelineSelectingOneLine_SwitchesActiveLine()
    {
        var (s, e, _) = Create();
        var second = new JudgeLine { Name = "判定线 2" };
        s.Execute(new Core.Editing.AddLineCommand(s.Chart, second));
        e.Timeline.Selection.SelectLine(second, toggle: false);
        Assert.AreSame(second, e.ActiveLine);
    }

    // ================= 横向移动的 Hold =================

    /// <summary>第 2 拍到第 6 拍的 Hold, 自己的位置 X 从 0 线性移到 4 (第 4 拍时在 2)。</summary>
    private static (DocumentSession S, LineEditorViewModel E, Note Hold) CreateMovingHold()
    {
        var (s, e, line) = Create();
        var hold = new Note(NoteKind.Hold, TimeRef.Beat(2)) { HoldEnd = TimeRef.Beat(6) };
        hold.Properties.Position.Add(new Keyframe<Vec2>(TimeRef.Beat(2), new Vec2(0, 0)));
        hold.Properties.Position.Add(new Keyframe<Vec2>(TimeRef.Beat(6), new Vec2(4, 0)));
        s.Execute(new Core.Editing.AddNotesCommand([(line, hold)]));
        return (s, e, hold);
    }

    [TestMethod]
    public void MovingHold_BodyFollowsX_HeadStaysAtHitX()
    {
        var (_, e, _) = CreateMovingHold();
        var n = e.Notes.Single();
        Assert.IsTrue(n.XMoves);
        Assert.AreEqual(0, n.X, 1e-9, "头在打击时的 X");
        Assert.AreEqual(2, e.XAt(n, 2000), 1e-9);

        var path = e.HoldPathOf(n)!;
        Assert.AreEqual((0.0, 1000.0), path[0]);
        Assert.AreEqual(4, path[^1].X, 1e-9);
        Assert.AreEqual(3000, path[^1].Ms, 1e-9);
        // 可见范围里密集采样 (每 3 像素), 每个点都在那一刻的 X 上
        Assert.IsGreaterThan(100, path.Count);
        foreach (var (x, ms) in path) Assert.AreEqual((ms - 1000) / 500, x, 1e-6);

        // 不动的 Hold、Tap: 不算
        var (_, e2, line2) = Create();
        e2.Session.Execute(new Core.Editing.AddNotesCommand([(line2, new Note(NoteKind.Hold, TimeRef.Beat(1)) { HoldEnd = TimeRef.Beat(3) })]));
        Assert.IsFalse(e2.Notes.Single().XMoves);
        Assert.IsNull(e2.HoldPathOf(e2.Notes.Single()));
    }

    [TestMethod]
    public void MovingHold_HitTestFollowsTheDrawnShape()
    {
        var (_, e, hold) = CreateMovingHold();
        // 第 4 拍的高度: 身体在 X = 2, 不在头的 X = 0
        Assert.AreEqual(EditorHitPart.Note, e.HitTest(X(2), Y(4)).Part);
        Assert.AreEqual(EditorHitPart.None, e.HitTest(X(0), Y(4)).Part);
        // 头 (第 2 拍) 在 X = 0
        Assert.AreEqual(EditorHitPart.Note, e.HitTest(X(0), Y(2)).Part);
        // 选中后尾部手柄在结束时的 X = 4
        e.Selection.Set([hold]);
        Assert.AreEqual(EditorHitPart.HoldTail, e.HitTest(X(4), Y(6)).Part);
        Assert.AreEqual(EditorHitPart.None, e.HitTest(X(0), Y(6)).Part);
    }

    [TestMethod]
    public void MovingHold_DragHorizontally_ShiftsAllXKeyframes()
    {
        var (s, e, hold) = CreateMovingHold();
        // 按在身体上 (第 4 拍, X = 2) 往右拖 1 个单位
        e.PointerPressed(X(2), Y(4), InputModifiers.None);
        e.PointerMoved(X(3), Y(4), InputModifiers.None);
        e.PointerReleased(InputModifiers.None);
        var xs = hold.Properties.Position.Keyframes.Select(k => k.Value.X).ToArray();
        CollectionAssert.AreEqual(new[] { 1.0, 5.0 }, xs);
        Assert.AreEqual(TimeRef.Beat(2), hold.HitTime, "时间不变");
        s.History.Undo();
        CollectionAssert.AreEqual(new[] { 0.0, 4.0 }, hold.Properties.Position.Keyframes.Select(k => k.Value.X).ToArray());
    }
}
