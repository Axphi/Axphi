using Axphi.Core.Model;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Editing;
using Axphi.Presentation.Input;
using Axphi.Presentation.LineEditor;
using Axphi.Presentation.Services;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>
/// 编辑区的缩放上下限 (Ctrl+滚轮两个方向一起停下)、画面外放置 (可编辑范围自动扩展)、滚轮幅度设置。
/// 视口 1700×1000: 每单位 100 像素, x=0 在 850; 判定线 y=820; 0.25 px/ms; 120 BPM → 每拍 125 像素。
/// </summary>
[TestClass]
public sealed class LineEditorRangeTests
{
    private const double JudgeY = 820, BeatPx = 125;

    private static double Y(double beat) => JudgeY - beat * BeatPx;

    private static (DocumentSession S, LineEditorViewModel E, JudgeLine Line, UserPreferences Prefs) Create()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        var prefs = new UserPreferences();
        var e = new LineEditorViewModel(s, t.Playhead, t.Grid, t.Selection, t, new NoteSelection(s), preferences: prefs);
        e.SetViewport(1700, 1000);
        return (s, e, s.Chart.Lines[0], prefs);
    }

    private static void Click(LineEditorViewModel e, double x, double y)
    {
        e.PointerPressed(x, y, InputModifiers.None);
        e.PointerReleased(InputModifiers.None);
    }

    // ================= Ctrl+滚轮的上下限 =================

    [TestMethod]
    public void CtrlWheel_AtLimit_StopsBothAxes_InsteadOfZoomingTimeOnly()
    {
        var (_, e, _, _) = Create();
        double ratio = e.PxPerUnit / e.PxPerMs;
        // 放大到头: 横向先到上限 (4 倍), 时间不能再自己接着放大
        for (int i = 0; i < 100; i++)
        {
            e.Wheel(1, ctrl: true, anchorX: 400, anchorY: 300);
            Assert.AreEqual(ratio, e.PxPerUnit / e.PxPerMs, 1e-6, "两个方向始终同比例");
        }
        Assert.AreEqual(LineEditorViewModel.MaxViewZoom, e.PxPerUnit / 100, 1e-9);
        double ppm = e.PxPerMs, ppu = e.PxPerUnit, x400 = e.ScreenToX(400), ms300 = e.YToMs(300);
        e.Wheel(1, ctrl: true, anchorX: 400, anchorY: 300);
        Assert.AreEqual(ppm, e.PxPerMs);
        Assert.AreEqual(ppu, e.PxPerUnit);
        Assert.AreEqual(x400, e.ScreenToX(400), 1e-9);
        Assert.AreEqual(ms300, e.YToMs(300), 1e-9);

        // 缩小到头: 同样一起停下
        for (int i = 0; i < 200; i++)
        {
            e.Wheel(-1, ctrl: true, anchorX: 400, anchorY: 300);
            Assert.AreEqual(ratio, e.PxPerUnit / e.PxPerMs, 1e-6, "两个方向始终同比例");
        }
        Assert.AreEqual(LineEditorViewModel.MinViewZoom, e.PxPerUnit / 100, 1e-9);
        ppm = e.PxPerMs;
        e.Wheel(-1, ctrl: true);
        Assert.AreEqual(ppm, e.PxPerMs);

        // 能往回放大
        e.Wheel(1, ctrl: true);
        Assert.IsGreaterThan(ppm, e.PxPerMs);
    }

    [TestMethod]
    public void CtrlWheel_AfterAltZoom_TimeLimitAlsoStopsHorizontal()
    {
        var (_, e, _, _) = Create();
        for (int i = 0; i < 100; i++) e.Wheel(1, ctrl: false, alt: true); // 时间放大到上限
        Assert.AreEqual(LineEditorViewModel.MaxPxPerMs, e.PxPerMs, 1e-9);
        double ppu = e.PxPerUnit;
        e.Wheel(1, ctrl: true);                                             // 时间到头了: 横向也不动
        Assert.AreEqual(ppu, e.PxPerUnit, 1e-9);
        Assert.AreEqual(LineEditorViewModel.MaxPxPerMs, e.PxPerMs, 1e-9);
        e.Wheel(-1, ctrl: true);                                            // 缩小照常, 两个方向一起
        Assert.AreEqual(ppu / 1.1, e.PxPerUnit, 1e-9);
        Assert.AreEqual(LineEditorViewModel.MaxPxPerMs / 1.1, e.PxPerMs, 1e-9);
    }

    [TestMethod]
    public void Magnify_AlsoStopsAtLimit()
    {
        var (_, e, _, _) = Create();
        double ratio = e.PxPerUnit / e.PxPerMs;
        for (int i = 0; i < 50; i++) e.Magnify(1.5, 850, 500);
        Assert.AreEqual(ratio, e.PxPerUnit / e.PxPerMs, 1e-6);
        Assert.AreEqual(LineEditorViewModel.MaxViewZoom * 100, e.PxPerUnit, 1e-9);
    }

    // ================= 画面外放置 =================

    [TestMethod]
    public void EditableRange_DefaultTwiceScreen_GrowsWithFarthestNote()
    {
        var (_, e, line, _) = Create();
        Assert.AreEqual(16, e.EditableHalfRange);
        e.Wheel(-20, ctrl: true, anchorX: 850, anchorY: 500); // 缩到最小: 每单位 25 像素, 看得到 ±34
        Assert.AreEqual(25, e.PxPerUnit, 1e-9);

        // 画面外 (±8 以外) 可以放
        Click(e, e.XToScreen(12), e.MsToY(500));
        Assert.HasCount(1, line.Notes);
        Assert.AreEqual(12, line.Notes[0].Properties.Position.InitialValue.X, 1e-9);
        Assert.AreEqual(20, e.EditableHalfRange); // 最远的 note 外再留 8

        // 范围外点击: 放在范围边上, 范围随之再往外扩, 可以一直往外放
        Click(e, e.XToScreen(-30), e.MsToY(1000));
        Assert.AreEqual(-20, line.Notes[1].Properties.Position.InitialValue.X, 1e-9);
        Assert.AreEqual(28, e.EditableHalfRange);
        Click(e, e.XToScreen(-30), e.MsToY(1500));
        Assert.AreEqual(-28, line.Notes[2].Properties.Position.InitialValue.X, 1e-9);
        Assert.AreEqual(36, e.EditableHalfRange);
        Click(e, e.XToScreen(-30), e.MsToY(2000));
        Assert.AreEqual(-30, line.Notes[3].Properties.Position.InitialValue.X, 1e-9);
        Assert.AreEqual(38, e.EditableHalfRange);

        // 删掉远处的 note 后范围收回
        e.Session.History.Undo();
        e.Session.History.Undo();
        e.Session.History.Undo();
        Assert.AreEqual(20, e.EditableHalfRange);
    }

    [TestMethod]
    public void Ghost_ShowsOffscreenPosition()
    {
        var (_, e, _, _) = Create();
        e.Wheel(-1, ctrl: false, shift: true); // 横向平移, 露出右边画面外
        e.Wheel(-20, ctrl: false, shift: true);
        e.PointerMoved(e.XToScreen(10.2), Y(1), InputModifiers.None);
        Assert.AreEqual(10, e.Ghost!.Value.X, 1e-9);
        StringAssert.EndsWith(e.GhostLabel, "x 10");
    }

    [TestMethod]
    public void DragNote_BeyondScreenEdge()
    {
        var (_, e, line, _) = Create();
        Click(e, e.XToScreen(7), Y(1));
        Assert.HasCount(1, line.Notes);
        e.Wheel(-20, ctrl: true, anchorX: 850, anchorY: Y(1)); // 缩小, 看得到画面外
        double y = e.MsToY(500);
        e.PointerPressed(e.XToScreen(7), y, InputModifiers.None);
        e.PointerMoved(e.XToScreen(9), y, InputModifiers.None);
        e.PointerMoved(e.XToScreen(13), y, InputModifiers.None);
        e.PointerReleased(InputModifiers.None);
        Assert.AreEqual(13, line.Notes[0].Properties.Position.InitialValue.X, 1e-9);
        Assert.AreEqual(21, e.EditableHalfRange);
    }

    [TestMethod]
    public void VerticalGrid_ExtendsOutsideScreen_WithinEditableRange()
    {
        var (_, e, _, _) = Create();
        Assert.HasCount(17, e.VerticalGrid().ToList()); // 默认只看得到 -8..8
        e.Wheel(-20, ctrl: true, anchorX: 850);          // 缩小: ±34 可见, 可编辑 ±16
        var values = e.VerticalGrid().Select(g => g.Value).ToList();
        Assert.AreEqual(-16, values.Min(), 1e-9);
        Assert.AreEqual(16, values.Max(), 1e-9);
        Assert.HasCount(33, values);
        // 主线 (每 4 条) 在画面外接着排: ±8、±12、±16
        var majors = e.VerticalGrid().Where(g => g.Major).Select(g => g.Value).ToList();
        CollectionAssert.IsSubsetOf(new[] { -16.0, -12, -8, -4, 0, 4, 8, 12, 16 }, majors);

        var (sl, sr, el, er) = e.HorizontalBounds();
        Assert.AreEqual(e.XToScreen(-8), sl, 1e-9);
        Assert.AreEqual(e.XToScreen(8), sr, 1e-9);
        Assert.AreEqual(e.XToScreen(-16), el, 1e-9);
        Assert.AreEqual(e.XToScreen(16), er, 1e-9);
    }

    // ================= 滚轮幅度设置 =================

    [TestMethod]
    public void WheelTicks_FromPreferences_MouseNotchesStepTicks_SmoothScrollStaysPixels()
    {
        var (_, e, _, prefs) = Create(); // 120 BPM, 默认细分 1/4 拍: 一个刻度 125ms
        e.Timeline.Snapper.BeatDivision = 4;
        Assert.AreEqual(2, e.WheelTicks, "默认每格 2 个刻度");
        Assert.AreEqual(1.1, e.WheelZoomStep);

        e.Wheel(1, ctrl: false);                // 鼠标一格: 2 个刻度, 向上 = 往后
        Assert.AreEqual(250, e.Playhead.Ms, 1e-9);
        e.Wheel(-3, ctrl: false);               // 快速滚动一次 3 格: 6 个刻度 (不超出 0)
        Assert.AreEqual(0, e.Playhead.Ms, 1e-9);
        prefs.LineEditorWheelTicks = 8;
        e.Wheel(1, ctrl: false);
        Assert.AreEqual(1000, e.Playhead.Ms, 1e-9, "8 个刻度 = 2 拍");
        e.Timeline.Snapper.BeatDivision = 16;
        e.Wheel(1, ctrl: false);
        Assert.AreEqual(1000 + 8 * 31.25, e.Playhead.Ms, 1e-9, "刻度跟着吸附的细分");
        e.Playhead.Ms = 1010;                   // 不在刻度上: 第一步先落到刻度上 (同 ← / →)
        e.Wheel(-1, ctrl: false);
        Assert.AreEqual(1000 - 7 * 31.25, e.Playhead.Ms, 1e-9);

        prefs.ReverseLineEditorWheel = true;    // 反转: 向上 = 往前
        e.Playhead.Ms = 2000;
        e.Wheel(1, ctrl: false);
        Assert.AreEqual(2000 - 8 * 31.25, e.Playhead.Ms, 1e-9);
        prefs.ReverseLineEditorWheel = false;

        // 触摸板 (滚动量不是整格): 仍按像素平滑滚动, 每单位 24 像素, 与刻度设置无关
        e.Playhead.Ms = 2000;
        for (int i = 0; i < 10; i++) e.Wheel(0.1, ctrl: false);
        Assert.AreEqual(2000 + 24 / 0.25, e.Playhead.Ms, 2000.0 / 128 / 2 + 1e-9, "10 × 0.1 = 24 像素 = 96ms (游标落在最小单位上)");

        // Shift + 滚轮 / 横向滚动: 每格 24 像素
        e.Wheel(1, ctrl: false, shift: true);
        Assert.AreEqual(850 + 24, e.XToScreen(0), 1e-9);
        e.HorizontalWheel(-1);
        Assert.AreEqual(850, e.XToScreen(0), 1e-9);

        prefs.LineEditorZoomStep = 1.5;
        e.Wheel(1, ctrl: true);
        Assert.AreEqual(0.25 * 1.5, e.PxPerMs, 1e-9);
        Assert.AreEqual(150, e.PxPerUnit, 1e-9);
        e.Wheel(-1, ctrl: false, alt: true);
        Assert.AreEqual(0.25, e.PxPerMs, 1e-9);
    }

    [TestMethod]
    public void WholeNotches_MouseVsSmooth()
    {
        Assert.AreEqual(1, LineEditorViewModel.WholeNotches(1));
        Assert.AreEqual(-2, LineEditorViewModel.WholeNotches(-2));
        Assert.IsNull(LineEditorViewModel.WholeNotches(0.1));
        Assert.IsNull(LineEditorViewModel.WholeNotches(-1.5));
        Assert.IsNull(LineEditorViewModel.WholeNotches(0));
    }

    [TestMethod]
    public void ArrowCommands_OneTick_FollowWheelDirection()
    {
        var (_, e, _, prefs) = Create();
        e.Timeline.Snapper.BeatDivision = 4;
        prefs.LineEditorWheelTicks = 8; // ↑ / ↓ 总是一个刻度
        e.TickUpCommand.Execute(null);
        Assert.AreEqual(125, e.Playhead.Ms, 1e-9, "↑ = 滚轮向上 = 往后");
        e.TickUpCommand.Execute(null);
        e.TickDownCommand.Execute(null);
        Assert.AreEqual(125, e.Playhead.Ms, 1e-9);
        prefs.ReverseLineEditorWheel = true;
        e.TickUpCommand.Execute(null);
        Assert.AreEqual(0, e.Playhead.Ms, 1e-9, "反转后 ↑ = 往前");
        e.TickDownCommand.Execute(null);
        Assert.AreEqual(125, e.Playhead.Ms, 1e-9);
    }

    [TestMethod]
    public void WheelPreferences_ClampAndPersist_OldPixelValueNotReadAsTicks()
    {
        var path = Path.Combine(Path.GetTempPath(), $"axphi-prefs-{Guid.NewGuid():N}.json");
        try
        {
            var p = new UserPreferences(path);
            Assert.AreEqual(UserPreferences.DefaultLineEditorWheelTicks, p.LineEditorWheelTicks);
            Assert.AreEqual(UserPreferences.DefaultLineEditorZoomStep, p.LineEditorZoomStep);
            var changed = new List<string?>();
            p.PropertyChanged += (_, a) => changed.Add(a.PropertyName);

            p.LineEditorWheelTicks = 16;
            p.LineEditorZoomStep = 1.25;
            CollectionAssert.Contains(changed, nameof(UserPreferences.LineEditorWheelTicks));
            CollectionAssert.Contains(changed, nameof(UserPreferences.LineEditorZoomStep));
            var reloaded = new UserPreferences(path);
            Assert.AreEqual(16, reloaded.LineEditorWheelTicks);
            Assert.AreEqual(1.25, reloaded.LineEditorZoomStep);
            Assert.IsFalse(reloaded.ReverseLineEditorWheel, "其他设置不受影响");
            StringAssert.Contains(File.ReadAllText(path), "\"lineEditorWheelTicks\": 16");
            Assert.DoesNotContain("lineEditorWheelStep", File.ReadAllText(path), "旧的像素字段不再写入");

            // 超出范围夹住
            p.LineEditorWheelTicks = 10_000;
            Assert.AreEqual(256, p.LineEditorWheelTicks);
            p.LineEditorWheelTicks = 0;
            Assert.AreEqual(1, p.LineEditorWheelTicks);
            p.LineEditorZoomStep = 1;
            Assert.AreEqual(UserPreferences.MinLineEditorZoomStep, p.LineEditorZoomStep);
            p.LineEditorZoomStep = double.NaN;
            Assert.AreEqual(UserPreferences.DefaultLineEditorZoomStep, p.LineEditorZoomStep);

            // 旧版本的文件: 每格滚动存的是像素 (lineEditorWheelStep), 不能当成刻度数 → 用默认的 2 个刻度
            File.WriteAllText(path, "{ \"reverseLineEditorWheel\": true, \"lineEditorWheelStep\": 48 }");
            var old = new UserPreferences(path);
            Assert.AreEqual(2, old.LineEditorWheelTicks);
            Assert.AreEqual(1.1, old.LineEditorZoomStep);
            Assert.IsTrue(old.ReverseLineEditorWheel);
            // 手改成离谱的值: 夹住
            File.WriteAllText(path, "{ \"lineEditorWheelTicks\": -5, \"lineEditorZoomStep\": 99 }");
            var bad = new UserPreferences(path);
            Assert.AreEqual(1, bad.LineEditorWheelTicks);
            Assert.AreEqual(UserPreferences.MaxLineEditorZoomStep, bad.LineEditorZoomStep);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void Settings_EditorPage_BindsWheelSteps_AndResets()
    {
        var s = new DocumentSession();
        var prefs = new UserPreferences();
        var vm = new ViewModels.SettingsViewModel(s, Fakes.CreatePreview(s), preferences: prefs);
        Assert.AreEqual(2, vm.LineEditorWheelTicks);
        Assert.AreEqual("2", vm.LineEditorWheelTicksText);
        Assert.AreEqual(1.1, vm.LineEditorZoomStep);
        CollectionAssert.AreEqual(new[] { "1", "2", "4", "8", "16", "32", "64" }, ViewModels.SettingsViewModel.LineEditorWheelTickChoices.ToArray(),
            "下拉里是 2 的幂");
        var changed = new List<string?>();
        vm.PropertyChanged += (_, a) => changed.Add(a.PropertyName);

        vm.LineEditorWheelTicksText = "32";
        vm.LineEditorZoomStep = 1.3;
        Assert.AreEqual(32, prefs.LineEditorWheelTicks);
        Assert.AreEqual(1.3, prefs.LineEditorZoomStep);
        CollectionAssert.Contains(changed, nameof(ViewModels.SettingsViewModel.LineEditorWheelTicksText));
        CollectionAssert.Contains(changed, nameof(ViewModels.SettingsViewModel.LineEditorZoomStep));

        vm.LineEditorWheelTicksText = "12"; // 不是 2 的幂也可以
        Assert.AreEqual(12, prefs.LineEditorWheelTicks);
        vm.LineEditorWheelTicksText = "";   // 正在输入 (清空了): 不改
        vm.LineEditorWheelTicksText = "abc";
        Assert.AreEqual(12, prefs.LineEditorWheelTicks);
        changed.Clear();
        vm.LineEditorWheelTicksText = "999"; // 夹住后输入框也要显示夹住后的值
        Assert.AreEqual(256, vm.LineEditorWheelTicks);
        Assert.AreEqual("256", vm.LineEditorWheelTicksText);
        CollectionAssert.Contains(changed, nameof(ViewModels.SettingsViewModel.LineEditorWheelTicksText));

        vm.ResetLineEditorWheelCommand.Execute(null);
        Assert.AreEqual(2, prefs.LineEditorWheelTicks);
        Assert.AreEqual(1.1, prefs.LineEditorZoomStep);
        Assert.IsFalse(s.History.CanUndo); // 本机设置, 不进撤销栈
    }
}
