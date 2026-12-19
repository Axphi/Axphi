using Axphi.Core.Editing;
using Axphi.Core.Model;
using Axphi.Core.Scene;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Input;
using Axphi.Presentation.LineEditor;
using Axphi.Presentation.Timeline;
using Axphi.Presentation.ViewModels;

namespace Axphi.Presentation.Tests;

/// <summary>
/// note 属性行在取消选中后保留、N 键显示 note 行、时间线 note 锚点行的锚点模式开关、轨道头编辑按钮开关、note 剔除范围设置
/// (视口 1000 宽, 0.1 px/ms, 从 0 开始: x = ms / 10, 120 BPM: 1 拍 = 50px)。
/// </summary>
[TestClass]
public sealed class TimelineNoteRevealTests
{
    private static (DocumentSession S, TimelineViewModel T, LineEditorViewModel E) Create()
    {
        var s = new DocumentSession();
        var p = Fakes.CreatePreview(s);
        var t = p.Timeline;
        t.SetViewport(1000, 400);
        t.PxPerMs = 0.1;
        t.ScrollTo(ms: 0, y: 0);
        var e = new LineEditorViewModel(s, t.Playhead, t.Grid, t.Selection, t, t.Notes, p);
        return (s, t, e);
    }

    private static Note AddNote(DocumentSession s, JudgeLine line, double beat)
    {
        var n = new Note(NoteKind.Tap, TimeRef.Beat(beat));
        s.Execute(new AddNotesCommand([(line, n)]));
        return n;
    }

    private static PropertyRow[] NotePropertyRows(TimelineViewModel t) => t.Rows.OfType<PropertyRow>().Where(r => r.NoteOwner is not null).ToArray();

    private static double CenterY(TimelineViewModel t, TimelineRow row) => row.Top + row.Height / 2 - t.ScrollY;

    // ================= 1. 在 note 属性行的空白处单击不收起 =================

    [TestMethod]
    public void NoteProperties_StayAfterClickingEmptySpaceInTheirRows_CloseOnlyByExplicitAction()
    {
        var (s, t, _) = Create();
        var line = s.Chart.Lines[0];
        var a = AddNote(s, line, 4);
        var b = AddNote(s, line, 8);
        t.Notes.Set([a]);
        Assert.IsTrue(NotePropertyRows(t).All(r => ReferenceEquals(r.NoteOwner, a)));
        Assert.IsNotEmpty(NotePropertyRows(t));

        // 在 note 的属性行空白处单击 (取消选中 note): 属性行还在
        var row = NotePropertyRows(t).First(r => r.Id == "position");
        double y = CenterY(t, row);
        t.GraphPointerPressed(700, y, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerReleased(700, y, InputModifiers.None);
        Assert.AreEqual(0, t.Notes.Count, "单击空白处仍然取消选中 note");
        Assert.IsNotEmpty(NotePropertyRows(t), "属性行不收起");
        Assert.AreSame(a, t.Rows.OfType<NoteRow>().Single().Note);
        Assert.AreSame(a, t.PropertiesNote()!.Value.Note);

        // 单独选中别的 note: 换成它
        t.Notes.Set([b]);
        Assert.IsTrue(NotePropertyRows(t).All(r => ReferenceEquals(r.NoteOwner, b)));
        t.Notes.Clear();
        Assert.IsTrue(NotePropertyRows(t).All(r => ReferenceEquals(r.NoteOwner, b)));
        // 选中多个 note: 不显示某一个的属性 (同以前), 之后取消选中也不再出现
        t.Notes.Set([a, b]);
        Assert.IsEmpty(NotePropertyRows(t));
        t.Notes.Clear();
        Assert.IsEmpty(NotePropertyRows(t));
        t.Notes.Set([a]);
        t.Notes.Clear();

        // 点 note 行的小三角折叠: 收起 (没有选中, 判定线也没展开, note 行一起消失)
        t.ToggleExpand(t.Rows.OfType<NoteRow>().Single());
        Assert.IsEmpty(NotePropertyRows(t));
        Assert.IsFalse(t.Rows.OfType<NoteRow>().Any());
        Assert.IsNull(t.PropertiesNote());

        // 再选中: note 行折叠着 (同以前), 展开后显示属性
        t.Notes.Set([a]);
        t.ToggleExpand(t.Rows.OfType<NoteRow>().Single());
        Assert.IsNotEmpty(NotePropertyRows(t));
    }

    [TestMethod]
    public void NoteProperties_CollapsingLineUnpinsUnselectedNote_DeletedNoteGone()
    {
        var (s, t, _) = Create();
        var line = s.Chart.Lines[0];
        var a = AddNote(s, line, 4);
        t.ExpandLine(line);
        t.Notes.Set([a]);
        t.Notes.Clear();
        Assert.IsNotEmpty(NotePropertyRows(t));

        // 折叠判定线: 没选中的 note 的属性也收起
        t.ToggleExpand(t.Rows.OfType<LineRow>().Single(r => ReferenceEquals(r.Line, line)));
        Assert.IsEmpty(NotePropertyRows(t));
        Assert.IsFalse(t.Rows.OfType<NoteRow>().Any());

        // 选中着的 note: 折叠判定线后仍显示 (选中 note 就是想看它)
        t.Notes.Set([a]);
        t.ExpandLine(line);
        t.ToggleExpand(t.Rows.OfType<LineRow>().Single(r => ReferenceEquals(r.Line, line)));
        Assert.IsNotEmpty(NotePropertyRows(t));

        // 删除 note: 属性行消失
        s.Execute(new RemoveNotesCommand([(line, a)]));
        Assert.IsEmpty(NotePropertyRows(t));
        Assert.IsNull(t.PropertiesNote());
    }

    // ================= 2. N: 只显示 note 行 =================

    [TestMethod]
    public void RevealNotes_SoloShowsOnlyNoteRow_AgainCollapses_ShiftAdds()
    {
        var (s, t, _) = Create();
        var line = s.Chart.Lines[0];
        AddNote(s, line, 4);
        t.Selection.SelectLine(line, toggle: false);

        t.RevealProperty(TimelineViewModel.NotesRevealId, additive: false);
        Assert.IsTrue(t.IsLineExpanded(line));
        Assert.IsFalse(t.Rows.OfType<PropertyRow>().Any(r => ReferenceEquals(r.Owner, line)), "只显示 note 行");
        Assert.AreEqual(1, t.Rows.OfType<NoteRow>().Count());

        t.RevealProperty(TimelineViewModel.NotesRevealId, additive: false);
        Assert.IsFalse(t.IsLineExpanded(line), "再按一次折叠");
        Assert.IsFalse(t.Rows.OfType<NoteRow>().Any());

        // P 然后 Shift+N: 位置和 note 行
        t.RevealProperty("position", additive: false);
        Assert.IsFalse(t.Rows.OfType<NoteRow>().Any());
        t.RevealProperty(TimelineViewModel.NotesRevealId, additive: true);
        CollectionAssert.AreEqual(new[] { "position" },
            t.Rows.OfType<PropertyRow>().Where(r => ReferenceEquals(r.Owner, line) && r.NoteOwner is null).Select(r => r.Id).ToArray());
        Assert.AreEqual(1, t.Rows.OfType<NoteRow>().Count());
        // Shift+N 再按一次: 保留 note 行
        t.RevealProperty(TimelineViewModel.NotesRevealId, additive: true);
        Assert.AreEqual(1, t.Rows.OfType<NoteRow>().Count());

        // 菜单 "只显示 note 行" 走同一个命令
        t.ShowOnlyPropertyCommand.Execute(TimelineViewModel.NotesRevealId);
        Assert.AreEqual(1, t.Rows.OfType<NoteRow>().Count());
    }

    // ================= 3. 时间线 note 锚点行上的锚点模式开关 =================

    [TestMethod]
    public void NoteAnchorRow_ModeSwitch_ClickCycles_OneUndoPerClick_ShowsModeAndTooltip()
    {
        var (s, t, _) = Create();
        var line = s.Chart.Lines[0];
        var a = AddNote(s, line, 4);
        t.Notes.Set([a]);
        var row = NotePropertyRows(t).Single(r => r.Id == "anchor");
        double y = CenterY(t, row);

        var sw = t.HeaderSwitches(row).Single();
        Assert.AreEqual(HeaderZone.NoteAnchorMode, sw.Zone);
        Assert.AreEqual("自身", sw.Text);
        StringAssert.Contains(sw.Tooltip, "落点");
        StringAssert.Contains(sw.Tooltip, "线中心");
        Assert.AreEqual(HeaderZone.NoteAnchorMode, t.HitTestHeader(sw.X + 2, y).Zone);
        Assert.AreEqual(HeaderZone.Name, t.HitTestHeader(sw.X - 2, y).Zone, "开关左边是属性名");
        Assert.IsLessThanOrEqualTo(t.Layout.NavX, sw.X + sw.Width, "在导航按钮左边");
        // 别的 note 属性行没有开关
        Assert.IsFalse(NotePropertyRows(t).Where(r => r.Id != "anchor").Any(r => t.HeaderSwitches(r).Count > 0));

        int undo = s.History.UndoCount;
        void Click()
        {
            t.HeaderPointerPressed(sw.X + 2, y, InputModifiers.None, PointerButton.Left, 1);
            t.HeaderPointerReleased(sw.X + 2, y, InputModifiers.None);
        }
        Click();
        Assert.AreEqual(NoteAnchorMode.LandingPoint, a.AnchorMode);
        Assert.AreEqual("落点", t.HeaderSwitches(row).Single().Text);
        Click();
        Assert.AreEqual(NoteAnchorMode.LineCenter, a.AnchorMode);
        Assert.AreEqual("线中心", t.HeaderSwitches(row).Single().Text);
        Click();
        Assert.AreEqual(NoteAnchorMode.Self, a.AnchorMode, "自身 → 落点 → 线中心 → 自身");
        Assert.AreEqual(undo + 3, s.History.UndoCount, "每次一步撤销");
        Assert.IsTrue(s.History.Undo());
        Assert.AreEqual(NoteAnchorMode.LineCenter, a.AnchorMode);
    }

    [TestMethod]
    public void CycleNoteAnchorMode_SelectedNotesChangeTogether_OtherwiseOnlyThatNote()
    {
        var (s, t, _) = Create();
        var line = s.Chart.Lines[0];
        var a = AddNote(s, line, 4);
        var b = AddNote(s, line, 8);
        var c = AddNote(s, line, 12);
        b.AnchorMode = NoteAnchorMode.LineCenter;

        // a 在选中的 note 里: 选中的一起改成 a 的下一个模式, 一步撤销
        t.Notes.Set([a, b]);
        int undo = s.History.UndoCount;
        t.CycleNoteAnchorMode(a);
        Assert.AreEqual(NoteAnchorMode.LandingPoint, a.AnchorMode);
        Assert.AreEqual(NoteAnchorMode.LandingPoint, b.AnchorMode);
        Assert.AreEqual(NoteAnchorMode.Self, c.AnchorMode, "没选中的不动");
        Assert.AreEqual(undo + 1, s.History.UndoCount);

        // 不在选中的 note 里: 只改它自己
        t.CycleNoteAnchorMode(c);
        Assert.AreEqual(NoteAnchorMode.LandingPoint, c.AnchorMode);
        Assert.AreEqual(NoteAnchorMode.LandingPoint, a.AnchorMode);
        Assert.IsTrue(s.History.Undo());
        Assert.IsTrue(s.History.Undo());
        Assert.AreEqual(NoteAnchorMode.Self, a.AnchorMode);
        Assert.AreEqual(NoteAnchorMode.LineCenter, b.AnchorMode);
    }

    // ================= 4. 轨道头的编辑按钮: 再点一次退出 =================

    [TestMethod]
    public void HeaderEditButton_TogglesEditModeForThatLine_SwitchesForAnotherLine()
    {
        var (s, t, e) = Create();
        t.NewLineCommand.Execute(null);
        var line1 = s.Chart.Lines[0];
        var line2 = s.Chart.Lines[1];

        void ClickPencil(JudgeLine line)
        {
            var row = t.Rows.OfType<LineRow>().First(r => ReferenceEquals(r.Line, line));
            double x = t.Layout.EditLineX + HeaderLayout.EditLineWidth / 2, y = CenterY(t, row);
            Assert.AreEqual(HeaderZone.EditLine, t.HitTestHeader(x, y).Zone);
            t.HeaderPointerPressed(x, y, InputModifiers.None, PointerButton.Left, 1);
            t.HeaderPointerReleased(x, y, InputModifiers.None);
        }

        ClickPencil(line1);
        Assert.AreEqual(CenterLayout.Overlay, e.Layout);
        Assert.AreSame(line1, t.EditingLine);

        ClickPencil(line2);
        Assert.AreEqual(CenterLayout.Overlay, e.Layout, "别的线: 换成编辑它");
        Assert.AreSame(line2, e.ActiveLine);

        ClickPencil(line2);
        Assert.AreEqual(CenterLayout.Preview, e.Layout, "正在编辑的线再点一次: 退出编辑");
        Assert.IsNull(t.EditingLine);

        // 并排模式也一样退出
        e.Layout = CenterLayout.Split;
        ClickPencil(line2);
        Assert.AreEqual(CenterLayout.Preview, e.Layout);
    }

    // ================= 5. note 剔除范围 =================

    [TestMethod]
    public void NoteCullScale_SavedLocally_Clamped_AppliedToFrameCache()
    {
        string path = Path.Combine(Path.GetTempPath(), $"axphi-prefs-{Guid.NewGuid():N}.json");
        try
        {
            var prefs = new Services.UserPreferences(path);
            Assert.AreEqual(SceneMetrics.DefaultCullScale, prefs.NoteCullScale);
            prefs.NoteCullScale = 5.04;
            Assert.AreEqual(5.0, prefs.NoteCullScale, "取 1 位小数");
            Assert.AreEqual(5.0, new Services.UserPreferences(path).NoteCullScale, "存在本机");
            prefs.NoteCullScale = 0.5;
            Assert.AreEqual(SceneMetrics.MinCullScale, prefs.NoteCullScale);
            prefs.NoteCullScale = 1000;
            Assert.AreEqual(SceneMetrics.MaxCullScale, prefs.NoteCullScale);

            File.WriteAllText(path, "{ \"noteCullScale\": -3 }");
            Assert.AreEqual(SceneMetrics.MinCullScale, new Services.UserPreferences(path).NoteCullScale, "文件里的值超出范围: 夹住");
            File.WriteAllText(path, "{ \"reverseLineEditorWheel\": true }");
            Assert.AreEqual(SceneMetrics.DefaultCullScale, new Services.UserPreferences(path).NoteCullScale, "旧文件没有这一项: 默认 3");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void NoteCullScale_DisplayPanelValue_UpdatesPreferenceAndClearsCache()
    {
        var s = new DocumentSession();
        var p = Fakes.CreatePreview(s);
        var display = new DisplayOptionsViewModel(p, p.Timeline.Playback);
        Assert.AreEqual(SceneMetrics.DefaultCullScale, display.NoteCullScale.Value);
        Assert.AreEqual(SceneMetrics.DefaultCullScale, p.Cache.CullScale);

        _ = p.Frame; // 缓存一帧
        Assert.AreEqual(1, p.Cache.Count);
        int redraws = 0;
        p.Invalidated += (_, _) => redraws++;
        display.NoteCullScale.Value = 6;
        Assert.AreEqual(6, p.Timeline.Preferences.NoteCullScale);
        Assert.AreEqual(6, p.Cache.CullScale);
        Assert.AreEqual(6, p.Cache.Evaluator.CullScale);
        Assert.AreEqual(0, p.Cache.Count, "改了以后缓存作废");
        Assert.IsGreaterThan(0, redraws, "重画预览");

        // 换工程后新的求值器沿用设置
        s.New();
        Assert.AreEqual(6, p.Cache.Evaluator.CullScale);
    }
}
