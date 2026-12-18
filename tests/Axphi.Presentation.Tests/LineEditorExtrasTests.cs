using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Editing;
using Axphi.Presentation.Input;
using Axphi.Presentation.LineEditor;
using Axphi.Presentation.Preview;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>
/// 编辑区的悬停标签、横向分割、Esc、删除、中键平移、叠加模式与预览对齐。
/// 视口 1700×1000 (并排时每单位 100 像素, x=0 在 850); 判定线 y=820; 0.25 px/ms; 120 BPM → 每拍 125 像素。
/// </summary>
[TestClass]
public sealed class LineEditorExtrasTests
{
    private const double Cx = 850, Ppu = 100, JudgeY = 820, BeatPx = 125;

    private static double Y(double beat) => JudgeY - beat * BeatPx;
    private static double X(double x) => Cx + x * Ppu;

    private static (DocumentSession S, LineEditorViewModel E, PreviewViewModel P, JudgeLine Line) Create()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        var sel = t.Notes; // 同应用里: 时间线、预览、判定线编辑区共用一份 note 选择
        var p = new PreviewViewModel(s, t.Playhead, t.Cache, t.Selection, t, sel);
        p.SetViewport(1700, 1000);
        var e = new LineEditorViewModel(s, t.Playhead, t.Grid, t.Selection, t, sel, p);
        e.SetViewport(1700, 1000);
        e.Layout = CenterLayout.Split;
        return (s, e, p, s.Chart.Lines[0]);
    }

    [TestMethod]
    public void FormatBeat_ShowsFractionOverDivision()
    {
        Assert.AreEqual("12 + 3/16", LineEditorViewModel.FormatBeat(12 + 3.0 / 16, 16));
        Assert.AreEqual("3/16", LineEditorViewModel.FormatBeat(3.0 / 16, 16));
        Assert.AreEqual("2/4", LineEditorViewModel.FormatBeat(0.5, 4)); // 不约分, 与网格对应
        Assert.AreEqual("7", LineEditorViewModel.FormatBeat(7, 4));
        Assert.AreEqual("1+1/3", LineEditorViewModel.FormatBeat(1 + 1.0 / 3, 0)); // 不吸附: 通用格式
    }

    [TestMethod]
    public void Hover_ShowsSnappedBeatAndX()
    {
        var (_, e, _, _) = Create();
        e.PointerMoved(X(1.9), Y(1.26), InputModifiers.None);
        Assert.AreEqual((2.0, 625.0), e.Ghost);
        Assert.AreEqual("1 + 1/4  x 2", e.GhostLabel);

        e.PointerExited();
        Assert.IsNull(e.GhostLabel);
    }

    [TestMethod]
    public void XDivisions_AnyValueFrom1To64()
    {
        var (_, e, _, _) = Create();
        e.XDivisions = 5;
        Assert.AreEqual(5, e.XDivisions);
        // 分割线从 -8 起每 3.2 一条 (-8, -4.8, -1.6, 1.6, 4.8, 8); 吸附落在画出来的线上 (以前按 0 对齐, 落到 3.2 这种不在网格上的位置)
        Assert.AreEqual(1.6, e.SnapX(2, snap: true), 1e-9);
        Assert.AreEqual(8, e.SnapX(7.9, snap: true), 1e-9);
        var grid = e.VerticalGrid().ToList();
        Assert.HasCount(6, grid); // 视口里只看得到 ±8.5
        foreach (double x in new[] { -7, -3, 0.5, 2, 6 })
            Assert.IsTrue(grid.Any(g => Math.Abs(g.Value - e.SnapX(x, snap: true)) < 1e-9), $"{x} 吸附到网格线上");

        e.XDivisions = 0;
        Assert.AreEqual(1, e.XDivisions);
        e.XDivisions = 100;
        Assert.AreEqual(64, e.XDivisions);
    }

    [TestMethod]
    public void Escape_CancelsDrag_ThenClosesEditor()
    {
        var (_, e, _, line) = Create();
        e.PointerPressed(X(0), Y(1), InputModifiers.None);
        e.PointerMoved(X(3), Y(1), InputModifiers.None); // 框选中
        Assert.IsTrue(e.IsInteracting);
        Assert.IsTrue(e.Escape());
        Assert.IsFalse(e.IsInteracting);
        Assert.AreEqual(CenterLayout.Split, e.Layout);

        Assert.IsTrue(e.Escape());
        Assert.AreEqual(CenterLayout.Preview, e.Layout);
        Assert.IsFalse(e.Escape()); // 已经关了: 不处理
        Assert.IsEmpty(line.Notes);
    }

    [TestMethod]
    public void DeleteSelected_RemovesSelectedNotes_Undoable()
    {
        var (s, e, _, line) = Create();
        e.PointerPressed(X(1), Y(1), InputModifiers.None);
        e.PointerReleased(InputModifiers.None);
        e.PointerPressed(X(-1), Y(2), InputModifiers.None);
        e.PointerReleased(InputModifiers.None);
        Assert.HasCount(2, line.Notes);

        e.DeleteSelectedCommand.Execute(null); // 只选中了刚放的第二个
        Assert.HasCount(1, line.Notes);
        Assert.AreEqual(TimeRef.Beat(1), line.Notes[0].HitTime);

        s.History.Undo();
        Assert.HasCount(2, line.Notes);
    }

    [TestMethod]
    public void MiddleDrag_PansViewInScreenSpace_WithoutMovingPlayhead()
    {
        var (_, e, _, _) = Create();
        e.Playhead.Ms = 1000;
        e.PanByPixels(30, 125); // 同旧版: 视图跟着指针走, 1 像素对 1 像素, 游标不动
        Assert.AreEqual(1000, e.Playhead.Ms, 1e-9);
        Assert.AreEqual(JudgeY + 125, e.JudgeY, 1e-9);           // 判定线跟着往下
        Assert.AreEqual(Y(1) + 125, e.MsToY(1500), 1e-9);        // note 也一起往下
        Assert.AreEqual(1500, e.YToMs(Y(1) + 125), 1e-9);
        Assert.AreEqual(Cx + 30, e.XToScreen(0), 1e-9);

        // 缩放后拖动的距离仍是 1:1
        e.Wheel(3, ctrl: true, anchorX: Cx, anchorY: e.JudgeY);
        double jy = e.JudgeY, x0 = e.XToScreen(0);
        e.PanByPixels(-10, -40);
        Assert.AreEqual(jy - 40, e.JudgeY, 1e-9);
        Assert.AreEqual(x0 - 10, e.XToScreen(0), 1e-9);
        Assert.AreEqual(1000, e.Playhead.Ms, 1e-9);

        e.ResetViewCommand.Execute(null);
        Assert.AreEqual(JudgeY, e.JudgeY, 1e-9);
        Assert.AreEqual(Cx, e.XToScreen(0), 1e-9);
    }

    [TestMethod]
    public void MiddleDrag_PlacementFollowsPannedView()
    {
        var (_, e, _, _) = Create();
        e.PanByPixels(0, -200);
        e.PointerMoved(X(1.9), Y(1.26) - 200, InputModifiers.None);
        Assert.AreEqual((2.0, 625.0), e.Ghost);
    }

    [TestMethod]
    public void Wheel_MouseNotchIsTicks_SmoothScrollMatchesOldVersion()
    {
        var (_, e, _, _) = Create();
        int div = e.Timeline.Snapper.BeatDivision;
        e.Wheel(1, ctrl: false);                 // 鼠标一格 = 2 个刻度 (向上滚 = 往后)
        Assert.AreEqual(2 * 500.0 / div, e.Playhead.Ms, 1e-9);
        e.Wheel(-1, ctrl: false);
        Assert.AreEqual(0, e.Playhead.Ms, 1e-9);
        e.Wheel(0.5, ctrl: false);               // 平滑滚动 (触摸板): 同旧版, 每单位 24 像素的时间 (游标落在最小单位 1/128 小节上)
        e.Wheel(0.5, ctrl: false);
        Assert.AreEqual(24 / 0.25, e.Playhead.Ms, 2000.0 / 128 / 2 + 1e-9);
        e.Wheel(-0.5, ctrl: false);
        e.Wheel(-0.5, ctrl: false);
        Assert.AreEqual(0, e.Playhead.Ms, 1e-9);

        e.Wheel(1, ctrl: false, shift: true);    // Shift: 横向平移 24 像素
        Assert.AreEqual(Cx + 24, e.XToScreen(0), 1e-9);
        Assert.AreEqual(0, e.Playhead.Ms, 1e-9);
    }

    [TestMethod]
    public void CtrlWheel_KeepsTimeUnderPointer()
    {
        var (_, e, _, _) = Create();
        double ay = Y(2), ax = X(-4);
        double ms = e.YToMs(ay);
        e.Wheel(2, ctrl: true, anchorX: ax, anchorY: ay);
        Assert.AreEqual(0.25 * 1.1 * 1.1, e.PxPerMs, 1e-9);
        Assert.AreEqual(ms, e.YToMs(ay), 1e-6);   // 指针下的时刻不动 (同旧版), 判定线随之移动
        Assert.AreEqual(-4, e.ScreenToX(ax), 1e-9);
        Assert.AreEqual(0, e.Playhead.Ms, 1e-9);
        Assert.AreNotEqual(JudgeY, e.JudgeY);

        // Alt 只缩放时间, 同样以指针为中心
        double ay2 = Y(1);
        double ms2 = e.YToMs(ay2), ppu = e.PxPerUnit;
        e.Wheel(-1, ctrl: false, alt: true, anchorY: ay2);
        Assert.AreEqual(ms2, e.YToMs(ay2), 1e-6);
        Assert.AreEqual(ppu, e.PxPerUnit, 1e-9);
    }

    [TestMethod]
    public void CtrlWheel_ZoomsBothAxes_AroundPointer_AndResets()
    {
        var (_, e, p, _) = Create();
        double ppu = e.PxPerUnit, ppm = e.PxPerMs;
        double anchor = X(3);
        e.Wheel(-Math.Log(2) / Math.Log(1.1), ctrl: true, anchorX: anchor); // 缩小一半
        Assert.AreEqual(ppu / 2, e.PxPerUnit, 1e-9);
        Assert.AreEqual(ppm / 2, e.PxPerMs, 1e-9);
        Assert.AreEqual(3, e.ScreenToX(anchor), 1e-9);       // 指针下的位置不动
        Assert.AreEqual("50%", e.ViewZoomText);

        e.Wheel(1, ctrl: false, alt: true);                    // Alt 只缩放时间
        Assert.AreEqual(ppu / 2, e.PxPerUnit, 1e-9);
        Assert.AreEqual(ppm / 2 * 1.1, e.PxPerMs, 1e-9);

        e.PanByPixels(50, 0);                                  // 并排模式也能横向平移
        Assert.AreEqual(3, e.ScreenToX(anchor + 50), 1e-9);

        e.ResetViewCommand.Execute(null);
        Assert.AreEqual(ppu, e.PxPerUnit, 1e-9);
        Assert.AreEqual(ppm, e.PxPerMs, 1e-9);
        Assert.AreEqual(Cx, e.XToScreen(0), 1e-9);

        // 叠加模式: 也只缩放编辑区自己, 后面的预览不动
        e.Layout = CenterLayout.Overlay;
        double before = p.PixelsPerUnit;
        e.Wheel(1, ctrl: true, anchorX: 300);
        Assert.AreEqual(before, p.PixelsPerUnit, 1e-9);
        Assert.AreEqual(ppu * 1.1, e.PxPerUnit, 1e-9);
    }

    [TestMethod]
    public void Overlay_ZoomPanAndMiddleDrag_DoNotMovePreview()
    {
        var (_, e, p, _) = Create();
        e.Layout = CenterLayout.Overlay;
        var zoom = p.Zoom;
        var pan = p.Pan;
        double ppu = e.PxPerUnit;

        e.Wheel(1, ctrl: true, anchorX: 300, anchorY: 200); // Ctrl+滚轮缩放
        e.Wheel(1, ctrl: false, shift: true);               // Shift+滚轮横向平移
        e.PanByPixels(40, 25);                              // 中键拖动
        Assert.AreEqual(zoom, p.Zoom);
        Assert.AreEqual(pan, p.Pan);
        Assert.AreEqual(ppu * 1.1, e.PxPerUnit, 1e-9);
        Assert.AreEqual(-3, e.ScreenToX(e.XToScreen(-3)), 1e-9);

        e.ResetViewCommand.Execute(null);                   // 重置也只重置编辑区
        Assert.AreEqual(ppu, e.PxPerUnit, 1e-9);
        Assert.AreEqual(pan, p.Pan);
    }

}
