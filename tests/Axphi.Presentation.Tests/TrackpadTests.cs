using Axphi.Presentation.Editing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.LineEditor;
using Axphi.Presentation.Preview;
using Axphi.Presentation.Services;

namespace Axphi.Presentation.Tests;

/// <summary>触摸板: 预览的双指滑动平移 (触摸板模式)、各处的捏合缩放与横向滑动。</summary>
[TestClass]
public sealed class TrackpadTests
{
    [TestMethod]
    public void Preferences_TrackpadMode_DefaultsBySystem_PersistsExplicitChoice()
    {
        var path = Path.Combine(Path.GetTempPath(), $"axphi-prefs-{Guid.NewGuid():N}.json");
        try
        {
            var p = new UserPreferences(path);
            Assert.AreEqual(OperatingSystem.IsMacOS(), p.TrackpadMode, "没设置过: 按系统");
            Assert.IsFalse(File.Exists(path) && File.ReadAllText(path).Contains("trackpadMode"), "默认值不写进文件");

            p.TrackpadMode = !OperatingSystem.IsMacOS();
            Assert.AreEqual(!OperatingSystem.IsMacOS(), new UserPreferences(path).TrackpadMode, "明确的选择会保存");
            // 明确选成与系统默认相同的值也保存 (以后不随默认值变)
            p.TrackpadMode = OperatingSystem.IsMacOS();
            StringAssert.Contains(File.ReadAllText(path), "trackpadMode");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void PreviewWheel_MouseMode_Zooms_TrackpadMode_PansUnlessCtrl()
    {
        var s = new DocumentSession();
        var p = Fakes.CreatePreview(s);
        p.Timeline.Preferences.TrackpadMode = false;

        p.Wheel(0, 1, false, 800, 450);
        Assert.AreEqual(1.15, p.Zoom, 1e-9, "鼠标: 滚轮缩放");

        p.Timeline.Preferences.TrackpadMode = true;
        var pan = p.Pan;
        double zoom = p.Zoom;
        p.Wheel(0.5, -1, false, 800, 450);
        Assert.AreEqual(zoom, p.Zoom, 1e-12, "触摸板: 双指滑动不缩放");
        double ppu = p.PixelsPerUnit;
        // 内容跟着手指: 向右 (deltaX > 0) 内容右移 → 视图中心左移; 向下 (deltaY < 0 = 内容上移)
        Assert.AreEqual(pan.X - 0.5 * PreviewViewModel.TrackpadPanPx / ppu, p.Pan.X, 1e-9);
        Assert.AreEqual(pan.Y - 1 * PreviewViewModel.TrackpadPanPx / ppu, p.Pan.Y, 1e-9);

        p.Wheel(0, 1, true, 800, 450);
        Assert.AreEqual(zoom * 1.15, p.Zoom, 1e-9, "触摸板 + Ctrl/⌘: 缩放");
    }

    [TestMethod]
    public void LineEditor_HorizontalWheelPans_MagnifyZoomsAroundPointer()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        var sel = new NoteSelection(s);
        var p = new PreviewViewModel(s, t.Playhead, t.Cache, t.Selection, t, sel);
        p.SetViewport(1700, 1000);
        var e = new LineEditorViewModel(s, t.Playhead, t.Grid, t.Selection, t, sel, p);
        e.SetViewport(1700, 1000);
        e.Layout = CenterLayout.Split;

        double ms = t.Playhead.Ms;
        double x0 = e.ScreenToX(900);
        e.HorizontalWheel(1);
        Assert.AreEqual(ms, t.Playhead.Ms, "横向滑动不拖动时间");
        Assert.IsLessThan(x0, e.ScreenToX(900), "向右滑: 内容右移 (同时间轴)");

        double anchor = e.ScreenToX(600);
        double ppu = e.PxPerUnit;
        e.Magnify(1.25, 600, 500);
        Assert.AreEqual(ppu * 1.25, e.PxPerUnit, 1e-9);
        Assert.AreEqual(anchor, e.ScreenToX(600), 1e-9, "以指针为中心");
    }

    [TestMethod]
    public void Timeline_MagnifyZoomsTimeAroundPointer()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        t.SetViewport(1200, 600);
        double anchorMs = t.XToMs(500);
        double pxPerMs = t.PxPerMs;
        t.Magnify(1.5, 500);
        Assert.AreEqual(pxPerMs * 1.5, t.PxPerMs, 1e-12);
        Assert.AreEqual(anchorMs, t.XToMs(500), 1e-6);
    }
}
