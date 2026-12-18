using Axphi.Core.Editing;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>
/// 尺子道 (连音尺的横条)。视口 1000 宽, 0.1 px/ms, 从 0 开始: x = ms / 10, 120 BPM: 1 拍 = 50px, 4/4 一小节 = 200px。
/// </summary>
[TestClass]
public sealed class RulerLaneTests
{
    private static (DocumentSession S, TimelineViewModel T) Create()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        t.SetViewport(1000, 400);
        t.PxPerMs = 0.1;
        t.ScrollTo(ms: 0, y: 0);
        return (s, t);
    }

    private static TimelineAction Find(IEnumerable<TimelineAction> actions, string prefix) =>
        actions.First(a => a.Header.StartsWith(prefix, StringComparison.Ordinal));

    private static double RowY(int row) => TimelineViewModel.RulerLaneRowTop(row) + TimelineViewModel.RulerLaneBarHeight / 2;

    // ================= 摆放 =================

    [TestMethod]
    public void Packing_OverlapsFallToLowerRows_TouchingStaysInRow()
    {
        // A [0,10] 外层; B [2,4] 嵌在 A 里; C [10,20] 和 A 首尾相接; D [3,12] 和 A、B 都重叠
        var rows = RulerLanePacking.Pack([(0, 10), (2, 4), (10, 20), (3, 12)]);
        CollectionAssert.AreEqual(new[] { 0, 1, 0, 2 }, rows);
        // 同一时刻开始: 长的在上面, 短的落到下面 (和添加顺序无关)
        CollectionAssert.AreEqual(new[] { 1, 0 }, RulerLanePacking.Pack([(0, 4), (0, 8)]));
        Assert.IsEmpty(RulerLanePacking.Pack([]));
    }

    [TestMethod]
    public void Bars_NestedRulersStack_TooltipUsesTupletWording_HeightGrows()
    {
        var (s, t) = Create();
        double oneRow = t.RulerLaneHeight;
        t.RulerService.MakeTuplet(1, 3, TupletMode.PerBar, 5);   // 第 2–3 小节 (第 4~12 拍) 每小节 5 等分
        t.RulerService.MakeTuplet(1, 2, TupletMode.PerPulse, 3); // 第 2 小节每拍 3 等分 (嵌在里面)
        var bars = t.RulerLaneBars();
        Assert.HasCount(2, bars);
        var outer = bars.Single(b => b.Ruler.Segments == 10);
        var inner = bars.Single(b => b.Ruler.Segments == 12);
        Assert.AreEqual((0, 1), (outer.Row, inner.Row));
        Assert.AreEqual(200, inner.X0, 1e-6);
        Assert.AreEqual(400, inner.X1, 1e-6);
        Assert.IsGreaterThan(oneRow, t.RulerLaneHeight, "两排比一排高");
        Assert.AreEqual(2, t.DerivedRulerCount);

        StringAssert.StartsWith(t.RulerLaneTooltip(300, RowY(1)), "第 2 小节, 三连音 (每拍 3 等分), 共 12 格");
        StringAssert.StartsWith(t.RulerLaneTooltip(300, RowY(0)), "第 2–3 小节, 每小节 5 等分, 共 10 格");
        Assert.IsNull(t.RulerLaneTooltip(700, RowY(0)), "空白处没有提示");
        Assert.AreEqual(new RulerBarHit(inner.Ruler, RulerBarZone.EndEdge), t.HitTestRulerLane(398, RowY(1)));
        Assert.AreEqual(new RulerBarHit(inner.Ruler, RulerBarZone.Body), t.HitTestRulerLane(300, RowY(1)));
    }

    [TestMethod]
    public void CollapseState_InMetadata_NotUndoable_MarksDirty()
    {
        var (s, t) = Create();
        t.RulerService.MakeTuplet(0, 1, TupletMode.PerPulse, 3);
        Assert.IsTrue(t.RulerLaneExpanded, "默认展开");
        int undoCount = s.History.UndoCount;
        t.ToggleRulerLaneCommand.Execute(null);
        Assert.IsFalse(t.RulerLaneExpanded);
        Assert.IsFalse(s.Metadata.RulerLaneExpanded);
        Assert.AreEqual(TimelineViewModel.RulerLaneCollapsedHeight, t.RulerLaneHeight);
        Assert.AreEqual(undoCount, s.History.UndoCount, "不进撤销栈");
        Assert.IsTrue(s.IsDirty);
        Assert.IsNull(t.HitTestRulerLane(100, 6), "收起时不能编辑");
        StringAssert.Contains(t.RulerLaneTooltip(100, 6), "三连音");

        // 存进工程, 再打开还是收起的
        var dir = Path.Combine(Path.GetTempPath(), "axphi-lane-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "x.axp");
            s.Save(path);
            var s2 = new DocumentSession();
            var t2 = Fakes.CreateTimeline(s2);
            s2.Open(path);
            Assert.IsFalse(t2.RulerLaneExpanded);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [TestMethod]
    public void ContextMenu_ChangeDivision_OneUndo_NotesKeepPosition()
    {
        var (s, t) = Create();
        t.RulerService.MakeTuplet(1, 2, TupletMode.PerPulse, 3);
        var r = s.Chart.Rulers.Rulers.Single(x => !x.IsRoot);
        var note = new Note(NoteKind.Tap, new TimeRef(r.Id, 3)); // 第 5 拍
        s.Execute(new AddNotesCommand([(s.Chart.Lines[0], note)]));
        double ms = s.Chart.Rulers.ToMs(note.HitTime);
        int undoCount = s.History.UndoCount;

        var menu = t.RulerLaneContextActions(300, RowY(0));
        Assert.AreEqual("第 2 小节, 三连音 (每拍 3 等分), 共 12 格", menu[0].Header);
        var division = Find(menu, "等分数 (当前 3)");
        Assert.IsTrue(division.Children!.Single(c => c.Header == "3").IsChecked);
        Find(division.Children!, "5").Execute!();

        var changed = s.Chart.Rulers.Find(r.Id)!;
        Assert.AreEqual(20, changed.Segments);
        StringAssert.StartsWith(changed.Name, "五连音 (每拍 5 等分)");
        Assert.AreEqual(new TimeRef(r.Id, 5), note.HitTime, "第 5 拍在 5 等分里是第 5 格");
        Assert.AreEqual(ms, s.Chart.Rulers.ToMs(note.HitTime), 1e-9);
        Assert.AreEqual(undoCount + 1, s.History.UndoCount);
        s.History.Undo();
        Assert.AreEqual(12, s.Chart.Rulers.Find(r.Id)!.Segments);
        Assert.AreEqual(new TimeRef(r.Id, 3), note.HitTime);

        // 被用着的尺子不能删 (同时间尺的菜单)
        Assert.IsFalse(Find(t.RulerLaneContextActions(300, RowY(0)), "删除这把尺子").IsEnabled);
        // 空白处: 同时间尺的右键菜单
        Assert.IsTrue(t.RulerLaneContextActions(700, RowY(0)).Any(a => a.Header.Contains("变成连音")));
    }

    [TestMethod]
    public void DragEnd_SnapsToBarLine_PreviewUntilRelease_OneUndo()
    {
        var (s, t) = Create();
        t.RulerService.MakeTuplet(1, 2, TupletMode.PerPulse, 3);  // 第 4~8 拍 (x 200~400)
        var r = s.Chart.Rulers.Rulers.Single(x => !x.IsRoot);
        int undoCount = s.History.UndoCount;

        Assert.IsTrue(t.RulerLanePointerPressed(399, RowY(0)));
        t.RulerLanePointerMoved(560); // 第 11.2 拍: 最近的小节线是第 12 拍
        Assert.AreEqual(TimeRef.Beat(8), s.Chart.Rulers.Find(r.Id)!.End, "松开前只是预览");
        var preview = t.RulerLaneBars().Single();
        Assert.IsTrue(preview.IsPreview);
        Assert.AreEqual(600, preview.X1, 1e-6);
        StringAssert.StartsWith(t.RulerLaneTooltip(560, RowY(0)), "第 2–3 小节");
        t.RulerLanePointerReleased();

        var changed = s.Chart.Rulers.Find(r.Id)!;
        Assert.AreEqual(TimeRef.Beat(12), changed.End);
        Assert.AreEqual(24, changed.Segments, "刻度间距不变 (每拍 3 等分)");
        StringAssert.Contains(changed.Name, "第 2–3 小节");
        Assert.AreEqual(undoCount + 1, s.History.UndoCount);
        s.History.Undo();
        Assert.AreEqual(TimeRef.Beat(8), s.Chart.Rulers.Find(r.Id)!.End);

        // 起点拖过终点: 停在终点前的小节线上; 取消就不改
        Assert.IsTrue(t.RulerLanePointerPressed(201, RowY(0)));
        t.RulerLanePointerMoved(900);
        Assert.AreEqual(200, t.RulerLaneBars().Single().X0, 1e-6, "第 2 小节只有一小节, 起点没有别处可去");
        t.RulerLanePointerMoved(10);
        Assert.AreEqual(0, t.RulerLaneBars().Single().X0, 1e-6);
        t.CancelRulerLaneDrag();
        Assert.AreEqual(TimeRef.Beat(4), s.Chart.Rulers.Find(r.Id)!.Start);
        Assert.AreEqual(undoCount, s.History.UndoCount);
    }

    [TestMethod]
    public void ResizedRuler_OnlyBarLinesKeepingTheGridEven()
    {
        var (s, t) = Create();
        // 4/4 两小节, 第 8 拍起 3/4
        s.Chart.Meters.SetPoints([new MeterPoint(0, TimeSignature.Common), new MeterPoint(8, new TimeSignature(3, 4))]);
        // 第 1 小节 (0~4 拍) 每小节 5 等分: 一格 0.8 拍; 拖到第 8 拍可以 (10 格), 第 11 拍 (11 拍 / 0.8 不是整数) 不行
        var r = new Ruler { Id = new RulerId("R1"), Start = TimeRef.Beat(0), End = TimeRef.Beat(4), DivisionsPerBeat = 5, Beats = 1 };
        s.Execute(new AddRulersCommand(s.Chart.Rulers, [r], "x"));
        Assert.AreEqual(TimeRef.Beat(8), t.RulerService.Resized(r, start: false, 8.3)!.End);
        Assert.AreEqual(TimeRef.Beat(8), t.RulerService.Resized(r, start: false, 10.6)!.End, "第 11 拍对不上刻度, 取更近的能用的");
        Assert.AreEqual(2, t.RulerService.Resized(r, start: false, 8)!.Beats);
        Assert.AreEqual(TimeRef.Beat(4), t.RulerService.Resized(r, start: false, 4.4)!.End, "回到原位");
        Assert.AreSame(r, t.RulerService.Resized(r, start: false, 4.4), "原位不改名");
    }

    [TestMethod]
    public void BeatRangeName_BarsOrPositions()
    {
        var (_, t) = Create();
        Assert.AreEqual("第 2 小节", t.RulerService.BeatRangeName(4, 8));
        Assert.AreEqual("第 2 小节第 2 拍 – 第 3 小节第 2.5 拍", t.RulerService.BeatRangeName(5, 9.5));
    }
}
