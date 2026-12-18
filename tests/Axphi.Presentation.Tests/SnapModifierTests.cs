using Axphi.Core.Animation;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Editing;
using Axphi.Presentation.Input;
using Axphi.Presentation.LineEditor;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>
/// 吸附的修饰键 (同旧版 / AE): "吸附"开关默认关闭, 拖动不吸附, 按住 Shift 才吸附; 打开后反过来。Alt 不影响吸附。
/// 判定线编辑区放置 note 时横向总是按分割吸附, 时间按住 Shift 才吸附。
/// </summary>
[TestClass]
public sealed class SnapModifierTests
{
    // 时间线: 120 BPM, 0.1 px/ms => 1 拍 = 50px
    private static (DocumentSession S, TimelineViewModel T) CreateTimeline()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        t.Snapper.Enabled = false; // 默认 (同旧版)
        t.SetViewport(1000, 400);
        t.ScrollTo(ms: 0, y: 0);
        return (s, t);
    }

    [TestMethod]
    public void Timeline_DragKeyframe_FreeByDefault_ShiftSnaps_ShiftMidDragAppliesImmediately()
    {
        var (s, t) = CreateTimeline();
        var line = s.Chart.Lines[0];
        line.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Beat(1), 0)); // x = 50
        t.ExpandLine(line);
        s.MarkDirty();
        var row = t.Rows.OfType<PropertyRow>().Single(r => r.Id == "rotation");
        double y = row.Top + row.Height / 2 - t.ScrollY;
        double Ms() => s.Chart.Rulers.ToMs(line.Properties.Rotation.Keyframes.Single().Time);

        // 不按修饰键: 不吸附, 但落在最小单位上 (730ms → 1/32 拍 = 15.625ms 的倍数 734.375ms)
        t.GraphPointerPressed(50, y, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(73, y, InputModifiers.None);
        Assert.AreEqual(734.375, Ms(), 1e-6);

        // 拖动中按下 Shift (鼠标不动): 立刻吸附到 1/4 拍网格 (750ms)
        t.ModifiersChanged(InputModifiers.Shift);
        Assert.AreEqual(750, Ms(), 1e-6);
        // 松开 Shift: 回到不吸附的位置
        t.ModifiersChanged(InputModifiers.None);
        Assert.AreEqual(734.375, Ms(), 1e-6);
        // "自由"只影响游标: 物体仍落在最小单位上
        t.Grid.FreePlayhead = true;
        t.ModifiersChanged(InputModifiers.None);
        Assert.AreEqual(734.375, Ms(), 1e-6);
        t.Grid.FreePlayhead = false;
        t.GraphPointerReleased(73, y, InputModifiers.None);
        Assert.AreEqual("移动关键帧", s.History.UndoDescription);

        // 打开"吸附": 反过来
        t.Snapper.Enabled = true;
        t.GraphPointerPressed(73, y, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(122, y, InputModifiers.None);
        Assert.AreEqual(1250, Ms(), 1e-6);
        t.GraphPointerMoved(122, y, InputModifiers.Shift);
        Assert.AreEqual(1218.75, Ms(), 1e-6);
        // Alt 不影响吸附
        t.GraphPointerMoved(122, y, InputModifiers.Alt);
        Assert.AreEqual(1250, Ms(), 1e-6);
        t.GraphPointerReleased(122, y, InputModifiers.Alt);
    }

    [TestMethod]
    public void Place_LandsOnActiveRulerTicks_TerminalAndLatestWins()
    {
        var s = new DocumentSession();
        var rulers = s.Chart.Rulers;
        var snapper = new Snapper();
        double Ms(double beat) => rulers.ToMs(TimeRef.Beat(beat));
        // 4~8 拍三连音尺 (每拍 3 份, 共 12 格)
        var tri = new Ruler { Id = rulers.NextFreeId(), Name = "三连音", Start = TimeRef.Beat(4), End = TimeRef.Beat(8), DivisionsPerBeat = 3, Beats = 4 };
        rulers.Add(tri);

        Assert.AreEqual(new TimeRef(tri.Id, 1), snapper.Place(Ms(4.3), rulers));            // 4+1/3 拍
        Assert.AreEqual(Ms(4 + 1.0 / 3), snapper.PlaceMs(Ms(4.3), rulers), 1e-6);
        Assert.AreEqual(TimeRef.Beat(3.3125), snapper.Place(Ms(3.31), rulers));             // 范围外: 1/32 拍
        Assert.AreEqual(new TimeRef(tri.Id, 2), snapper.Place(Ms(4.4), rulers, +1));
        Assert.AreEqual(new TimeRef(tri.Id, 1), snapper.Place(Ms(4.6), rulers, -1));

        // 嵌套: 在三连音尺的第 3~6 格 (5~6 拍) 上再建一把 5 等分的尺: 那一段用内层的 (嵌套最深)
        var inner = new Ruler { Id = rulers.NextFreeId(), Name = "五连音", Start = new TimeRef(tri.Id, 3), End = new TimeRef(tri.Id, 6), DivisionsPerBeat = 5, Beats = 1 };
        rulers.Add(inner);
        Assert.AreEqual(inner.Id, Snapper.ActiveRulerAt(Ms(5.5), rulers)?.Id);
        Assert.AreEqual(new TimeRef(inner.Id, 2), snapper.Place(Ms(5.41), rulers));          // 5 + 2/5 拍
        // 三连音尺的其余部分仍用三连音尺
        Assert.AreEqual(tri.Id, Snapper.ActiveRulerAt(Ms(4.3), rulers)?.Id);
        Assert.AreEqual(tri.Id, Snapper.ActiveRulerAt(Ms(7.5), rulers)?.Id);
        // 后建的、不相干的重叠尺子优先
        var later = new Ruler { Id = rulers.NextFreeId(), Name = "七连音", Start = TimeRef.Beat(7), End = TimeRef.Beat(8), DivisionsPerBeat = 7, Beats = 1 };
        rulers.Add(later);
        Assert.AreEqual(later.Id, Snapper.ActiveRulerAt(Ms(7.5), rulers)?.Id);
    }

    // 判定线编辑区: 视口 1700×1000, 每单位 100 像素, x=0 在 850; 判定线 y=820; 每拍 125 像素; 横向分割步长 1
    private const double Cx = 850, Ppu = 100, JudgeY = 820, BeatPx = 125;
    private static double Y(double beat) => JudgeY - beat * BeatPx;
    private static double X(double x) => Cx + x * Ppu;

    private static (DocumentSession S, LineEditorViewModel E, JudgeLine Line) CreateEditor()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        t.Snapper.Enabled = false; // 默认 (同旧版)
        var e = new LineEditorViewModel(s, t.Playhead, t.Grid, t.Selection, t, new NoteSelection(s));
        e.SetViewport(1700, 1000);
        return (s, e, s.Chart.Lines[0]);
    }

    private static void Drag(LineEditorViewModel e, double x0, double y0, double x1, double y1, InputModifiers mods = InputModifiers.None)
    {
        e.PointerPressed(x0, y0, mods);
        e.PointerMoved((x0 + x1) / 2, (y0 + y1) / 2, mods);
        e.PointerMoved(x1, y1, mods);
        e.PointerReleased(mods);
    }

    [TestMethod]
    public void LineEditor_PlaceXAlwaysSnaps_TimeOnlyWithShift_DragFreeUnlessShift()
    {
        var (s, e, line) = CreateEditor();
        double Ms(Note n) => s.Chart.Rulers.ToMs(n.HitTime);
        StringAssert.Contains(e.PlacementHint, "Shift 吸附");

        // 单击: 横向按分割吸附, 时间不吸附
        e.PointerPressed(X(1.234), Y(0.53), InputModifiers.None);
        e.PointerReleased(InputModifiers.None);
        var a = line.Notes.Single();
        Assert.AreEqual(1, a.Properties.Position.InitialValue.X, 1e-9);
        Assert.AreEqual(265.625, Ms(a), 1e-6); // 落在最小单位上

        // Shift+单击: 时间吸附到节拍细分 (1/4 拍)
        e.PointerPressed(X(3.4), Y(0.53), InputModifiers.Shift);
        e.PointerReleased(InputModifiers.Shift);
        var b = line.Notes.Single(n => !ReferenceEquals(n, a));
        Assert.AreEqual(3, b.Properties.Position.InitialValue.X, 1e-9);
        Assert.AreEqual(TimeRef.Beat(0.5), b.HitTime);
        CollectionAssert.AreEquivalent(new[] { b }, e.Selection.Items.ToArray());

        // 拖动 note: 默认不吸附
        Drag(e, X(3), Y(0.5), X(4.3), Y(1.07));
        Assert.AreEqual(4.3, b.Properties.Position.InitialValue.X, 1e-9);
        Assert.AreEqual(531.25, Ms(b), 1e-6);
        s.History.Undo();

        // 按住 Shift 拖动: 横向和时间都吸附
        Drag(e, X(3), Y(0.5), X(4.3), Y(1.07), InputModifiers.Shift);
        Assert.AreEqual(4, b.Properties.Position.InitialValue.X, 1e-9);
        Assert.AreEqual(TimeRef.Beat(1), b.HitTime);

        // Shift+拖动空白处: 框选追加
        Drag(e, X(-5), Y(2), X(2), Y(0.2), InputModifiers.Shift);
        CollectionAssert.AreEquivalent(new[] { a, b }, e.Selection.Items.ToArray());

        // 打开"吸附": 提示跟着变, 单击时间也吸附
        e.Snapper.Enabled = true;
        StringAssert.Contains(e.PlacementHint, "Shift 不吸附");
        e.PointerPressed(X(-2.2), Y(1.53), InputModifiers.None);
        e.PointerReleased(InputModifiers.None);
        var c = line.Notes.Single(n => !ReferenceEquals(n, a) && !ReferenceEquals(n, b));
        Assert.AreEqual(-2, c.Properties.Position.InitialValue.X, 1e-9);
        Assert.AreEqual(TimeRef.Beat(1.5), c.HitTime);
    }

    [TestMethod]
    public void LineEditor_HoverGhost_FollowsShift_WithoutMovingPointer()
    {
        var (_, e, _) = CreateEditor();
        e.PointerMoved(X(1.234), Y(0.53), InputModifiers.None);
        Assert.AreEqual((1.0, 265.625), e.Ghost);
        e.ModifiersChanged(InputModifiers.Shift);
        Assert.AreEqual((1.0, 250.0), e.Ghost);
        e.ModifiersChanged(InputModifiers.None);
        Assert.AreEqual((1.0, 265.625), e.Ghost);
    }
}
