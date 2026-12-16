using Axphi.Core.Animation;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Editing;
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
        // 自由尺: 按毫秒连续
        t.FreePlayhead = true;
        t.ModifiersChanged(InputModifiers.None);
        Assert.AreEqual(730, Ms(), 1e-6);
        t.FreePlayhead = false;
        t.ModifiersChanged(InputModifiers.None);
        Assert.AreEqual(734.375, Ms(), 1e-6);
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

    // 判定线编辑区: 视口 1700×1000, 每单位 100 像素, x=0 在 850; 判定线 y=820; 每拍 125 像素; 横向分割步长 1
    private const double Cx = 850, Ppu = 100, JudgeY = 820, BeatPx = 125;
    private static double Y(double beat) => JudgeY - beat * BeatPx;
    private static double X(double x) => Cx + x * Ppu;

    private static (DocumentSession S, LineEditorViewModel E, JudgeLine Line) CreateEditor()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        t.Snapper.Enabled = false; // 默认 (同旧版)
        var e = new LineEditorViewModel(s, t.Playhead, t, new NoteSelection(s));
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
