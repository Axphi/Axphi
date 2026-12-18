using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Input;
using Axphi.Presentation.Preview;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

[TestClass]
public sealed class PreviewTests
{
    private const double Ppu = 96; // 1600×900 视口, 缩放 100%
    private const double Cx = 800, Cy = 450;

    private static (DocumentSession S, PreviewViewModel P, JudgeLine Line) Create()
    {
        var s = new DocumentSession();
        var p = Fakes.CreatePreview(s);
        return (s, p, s.Chart.Lines[0]);
    }

    private static void Drag(PreviewViewModel p, double x0, double y0, double x1, double y1, InputModifiers mods = InputModifiers.None)
    {
        p.PointerPressed(x0, y0, mods, PointerButton.Left);
        p.PointerMoved((x0 + x1) / 2, (y0 + y1) / 2, mods);
        p.PointerMoved(x1, y1, mods);
        p.PointerReleased();
    }

    [TestMethod]
    public void ScreenWorldMapping_AndZoomKeepsAnchor()
    {
        var (_, p, _) = Create();
        Assert.AreEqual(new Vec2(1, 1), p.ScreenToWorld(Cx + Ppu, Cy - Ppu));
        p.ZoomAt(2, 1000, 300);
        var w = p.ScreenToWorld(1000, 300);
        Assert.AreEqual((1000 - Cx) / Ppu, w.X, 1e-9);
        Assert.AreEqual((Cy - 300) / Ppu, w.Y, 1e-9);
    }

    [TestMethod]
    public void ClickLine_SelectsIt_DragMovesPosition_OneUndoStep()
    {
        var (s, p, line) = Create();
        Assert.AreEqual(PreviewHitKind.Line, p.HitTest(Cx + 300, Cy + 3).Kind);
        Assert.AreEqual(PreviewHitKind.None, p.HitTest(Cx + 300, Cy + 40).Kind);

        Drag(p, Cx + 300, Cy, Cx + 300 + Ppu, Cy - Ppu / 2);
        Assert.IsTrue(p.Timeline.Selection.IsLineSelected(line));
        Assert.AreEqual(new Vec2(1, 0.5), line.Properties.Position.InitialValue);

        s.History.Undo();
        Assert.AreEqual(Vec2.Zero, line.Properties.Position.InitialValue);
    }

    [TestMethod]
    public void DragChildLine_ConvertsToParentSpace()
    {
        var (s, p, parent) = Create();
        parent.Properties.Rotation.InitialValue = 90;
        var child = new JudgeLine { Name = "child" };
        child.Properties.Position.InitialValue = new Vec2(3, 0); // 世界 (0, 3)
        s.Chart.AddLine(child);
        s.Chart.SetParent(child, parent.Id);
        s.MarkDirty();

        // 子线在世界里是一条过 (0,3) 的竖线; 点它右侧一点的位置 (屏幕 x 偏移 2px)
        var hit = p.HitTest(Cx + 2, Cy - 3 * Ppu - 200);
        Assert.AreEqual(PreviewHitKind.Line, hit.Kind);
        Assert.AreEqual(1, hit.LineIndex);

        // 世界里向右拖 1 单位 = 父线坐标里 (0, -1)
        Drag(p, Cx + 2, Cy - 3 * Ppu - 200, Cx + 2 + Ppu, Cy - 3 * Ppu - 200);
        var pos = child.Properties.Position.InitialValue;
        Assert.AreEqual(3, pos.X, 1e-4);
        Assert.AreEqual(-1, pos.Y, 1e-4);
    }

    [TestMethod]
    public void ClickNote_SelectsIt_DragAnimatedPosition_AddsKeyframeAtPlayhead()
    {
        var (s, p, line) = Create();
        var note = new Note(NoteKind.Tap, TimeRef.Ms(250)); // 距离 1.35 单位
        note.Properties.Position.Add(new Keyframe<Vec2>(TimeRef.Ms(0), Vec2.Zero, Easing.Linear));
        note.Properties.Position.Add(new Keyframe<Vec2>(TimeRef.Ms(2000), Vec2.Zero, Easing.Linear));
        line.AddNote(note);
        s.MarkDirty();
        p.Playhead.Ms = 100; // 距离 0.81

        double ny = Cy - 0.81 * Ppu;
        Assert.AreEqual(PreviewHitKind.Note, p.HitTest(Cx + 50, ny).Kind);
        Drag(p, Cx + 50, ny, Cx + 50 + Ppu, ny);

        Assert.IsTrue(p.Notes.Contains(note));
        Assert.HasCount(3, note.Properties.Position.Keyframes);
        Assert.AreEqual(new Vec2(1, 0), note.Properties.Position.Evaluate(100, s.Chart.Rulers));
        Assert.AreEqual(Vec2.Zero, note.Properties.Position.InitialValue);
    }

    [TestMethod]
    public void EscDuringDrag_RollsBack_AndMarqueeSelectsNotes()
    {
        var (s, p, line) = Create();
        var a = new Note(NoteKind.Tap, TimeRef.Ms(250));
        var b = new Note(NoteKind.Tap, TimeRef.Ms(250));
        b.Properties.Position.InitialValue = new Vec2(4, 0);
        line.AddNote(a);
        line.AddNote(b);
        s.MarkDirty();

        double ny = Cy - 1.35 * Ppu;
        p.PointerPressed(Cx, ny, InputModifiers.None, PointerButton.Left);
        p.PointerMoved(Cx + 200, ny, InputModifiers.None);
        Assert.AreEqual(200 / Ppu, a.Properties.Position.InitialValue.X, 1e-3);
        p.CancelInteraction();
        Assert.AreEqual(Vec2.Zero, a.Properties.Position.InitialValue);

        // 框住两个 note
        Drag(p, Cx - 150, ny - 50, Cx + 4 * Ppu + 150, ny + 50);
        Assert.AreEqual(2, p.Notes.Count);
        // 点空白处清空
        p.PointerPressed(Cx - 600, Cy - 300, InputModifiers.None, PointerButton.Left);
        p.PointerReleased();
        Assert.AreEqual(0, p.Notes.Count);
    }

    // ================= 游戏界面 (HUD) =================

    [TestMethod]
    public void GameHud_AllPerfectScoreAndCombo_AtPlayhead()
    {
        var (s, p, line) = Create();
        s.Chart.Duration = TimeRef.Ms(10_000);
        s.Chart.Info.SongName = "测试曲";
        s.Chart.Info.Difficulty = Difficulty.IN;
        s.Chart.Info.Level = 15.8;
        for (int i = 0; i < 8; i++) line.AddNote(new Note(NoteKind.Tap, TimeRef.Ms(1000 + i * 500)));
        s.MarkDirty();

        Assert.IsTrue(p.ShowGameHud); // 默认开
        p.Playhead.Ms = 2500;         // 1000、1500、2000、2500 已打击
        var hud = p.HudFor(p.Frame);
        Assert.IsNotNull(hud);
        Assert.AreEqual(0.25, hud.Progress, 1e-9);
        Assert.AreEqual(4, hud.Combo);
        Assert.AreEqual(500_000, hud.Score);
        Assert.AreEqual("测试曲", hud.SongName);
        Assert.AreEqual("IN Lv.15", hud.LevelText);

        p.Playhead.Ms = 9000;
        hud = p.HudFor(p.Frame)!;
        Assert.AreEqual(8, hud.Combo);
        Assert.AreEqual(1_000_000, hud.Score);
        Assert.AreEqual(0.9, hud.Progress, 1e-9);
    }

    [TestMethod]
    public void GameHud_Toggle_StoredInMetadata_NotUndoable()
    {
        var (s, p, _) = Create();
        int redraws = 0;
        p.Invalidated += (_, _) => redraws++;
        p.ToggleGameHudCommand.Execute(null);
        Assert.IsFalse(p.ShowGameHud);
        Assert.IsFalse(s.Metadata.ShowGameHud);
        Assert.IsNull(p.HudFor(p.Frame));
        Assert.IsGreaterThan(0, redraws);
        Assert.IsFalse(s.History.CanUndo);

        var changed = new List<string?>();
        p.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        s.New();
        Assert.IsTrue(p.ShowGameHud);
        CollectionAssert.Contains(changed, nameof(p.ShowGameHud));
    }
}
