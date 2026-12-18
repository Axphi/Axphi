using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Input;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>
/// 删除尺子 (以前会卡死: 工作区的一端落在尺子的刻度上, 删掉尺子后工作区指向不存在的尺子, 每次重绘都抛异常)、
/// 尺子道里选中尺子 (高亮受影响的尺子, Delete / X 删除)、颜色不随删除变化、创建尺子的把手优先于工作区手柄。
/// 视口 1000 宽, 0.1 px/ms, 从 0 开始: x = ms / 10, 120 BPM: 1 拍 = 500ms = 50px, 4/4 一小节 = 200px (第 2 小节 x 200~400)。
/// </summary>
[TestClass]
public sealed class RulerDeleteTests
{
    private static (DocumentSession S, TimelineViewModel T) Create()
    {
        var s = new DocumentSession();
        s.Chart.Duration = TimeRef.Ms(20000);
        var t = Fakes.CreateTimeline(s);
        t.Snapper.Enabled = false;
        t.SetViewport(1000, 400);
        t.PxPerMs = 0.1;
        t.ScrollTo(ms: 0, y: 0);
        return (s, t);
    }

    private static double RowY(int row) => TimelineViewModel.RulerLaneRowTop(row) + TimelineViewModel.RulerLaneBarHeight / 2;

    private static Ruler Derived(DocumentSession s) => s.Chart.Rulers.Rulers.Last(r => !r.IsRoot);

    private static void SetWorkArea(DocumentSession s, TimeRef? start, TimeRef? end) =>
        s.Execute(new SetWorkAreaCommand(s.Metadata, s.Metadata.WorkAreaStart, s.Metadata.WorkAreaEnd, start, end));

    /// <summary>画一帧要用的东西都算一遍 (以前在这里抛 KeyNotFoundException, 界面停在那里不动)。</summary>
    private static void Render(TimelineViewModel t)
    {
        _ = t.WorkAreaMs;
        _ = t.HitTestWorkArea(300);
        _ = t.RulerLaneBars();
        _ = t.RulerLaneFeet();
        _ = t.BeatGrid();
        _ = t.DerivedRulerViews();
        _ = t.Snapper.Snap(2600, t.Rulers, t.PxPerMs);
        _ = WorkArea.Resolve(t.Session.Project);
    }

    // ================= 卡死 =================

    [TestMethod]
    public void Delete_RulerUnderWorkArea_WorkAreaStaysInPlace_UndoRedo()
    {
        var (s, t) = Create();
        t.RulerService.MakeTuplet(1, 2, TupletMode.PerPulse, 3);
        var tri = Derived(s);
        SetWorkArea(s, new TimeRef(tri.Id, 3), new TimeRef(tri.Id, 9)); // 第 5 拍、第 7 拍
        var before = t.WorkAreaMs;
        Assert.AreEqual(2500, before.Start, 1e-6);
        Assert.IsNull(t.RulerService.RemovalBlocker(tri), "工作区不算用到这把尺子 (不挡删除)");

        Assert.IsTrue(t.RulerService.Remove(tri));
        Assert.IsFalse(s.Chart.Rulers.Contains(tri.Id));
        Render(t);
        Assert.AreEqual(before, t.WorkAreaMs, "工作区不动");
        Assert.AreEqual(TimeRef.Beat(5), s.Metadata.WorkAreaStart, "改挂到拍子上的同一时刻");
        Assert.AreEqual(TimeRef.Beat(7), s.Metadata.WorkAreaEnd);

        s.History.Undo();
        Assert.IsTrue(s.Chart.Rulers.Contains(tri.Id));
        Assert.AreEqual(new TimeRef(tri.Id, 3), s.Metadata.WorkAreaStart, "撤销: 换回来");
        s.History.Redo();
        Render(t);
        Assert.AreEqual(TimeRef.Beat(5), s.Metadata.WorkAreaStart);
        // 撤销删除、撤销设置工作区、撤销创建: 每一步都能画
        s.History.Undo();
        Render(t);
        s.History.Undo();
        Render(t);
        s.History.Undo();
        Render(t);
        Assert.IsFalse(s.Chart.Rulers.Rulers.Any(r => !r.IsRoot));
    }

    [TestMethod]
    public void Delete_FromLaneMenu_WhileWorkAreaHandleWasDroppedOnTheRuler()
    {
        var (s, t) = Create();
        t.RulerService.MakeTuplet(1, 2, TupletMode.PerPulse, 3);
        var tri = Derived(s);
        // 拖工作区起点到第 2 小节里: 落在三连音尺的刻度上
        t.RulerPointerPressed(0, InputModifiers.None, onWorkAreaBar: true);
        t.RulerPointerMoved(250, InputModifiers.None);
        t.RulerPointerReleased();
        Assert.AreEqual(tri.Id, s.Metadata.WorkAreaStart!.Value.Ruler, "落在显示尺 (三连音尺) 的刻度上");
        double start = t.WorkAreaMs.Start;

        t.RulerLaneExpanded = true;
        var item = t.RulerLaneContextActions(300, RowY(0)).First(a => a.Header.StartsWith("删除这把尺子", StringComparison.Ordinal));
        Assert.IsTrue(item.IsEnabled);
        item.Execute!();
        Render(t);
        Assert.AreEqual(start, t.WorkAreaMs.Start, 1e-6);
    }

    [TestMethod]
    public void WorkAreaOnMissingRuler_TreatedAsUnset_NothingThrows()
    {
        // 旧版本删尺子后留下的工程: 工作区指向不存在的尺子
        var (s, t) = Create();
        s.Metadata.WorkAreaStart = new TimeRef(new RulerId("R9"), 2);
        s.Metadata.WorkAreaEnd = new TimeRef(new RulerId("R9"), 4);
        Render(t);
        Assert.AreEqual((0.0, 20000.0), t.WorkAreaMs);
        // 拖工作区手柄也不出错
        t.RulerPointerPressed(0, InputModifiers.None, onWorkAreaBar: true);
        t.RulerPointerMoved(100, InputModifiers.None);
        t.RulerPointerReleased();
        Render(t);
    }

    [TestMethod]
    public void EditRuler_KeepsWorkAreaInPlace()
    {
        var (s, t) = Create();
        t.RulerService.MakeTuplet(1, 2, TupletMode.PerPulse, 3);
        var tri = Derived(s);
        SetWorkArea(s, new TimeRef(tri.Id, 3), null);
        Assert.IsTrue(t.RulerService.SetDivision(tri, 4));
        Assert.AreEqual(2500, t.WorkAreaMs.Start, 1e-6, "第 5 拍: 新尺子上也有这个刻度");
        Assert.AreEqual(new TimeRef(tri.Id, 4), s.Metadata.WorkAreaStart);
        s.History.Undo();
        Assert.AreEqual(new TimeRef(tri.Id, 3), s.Metadata.WorkAreaStart);
    }

    [TestMethod]
    public void Delete_DisplayRuler_ForgetsTheChoice_UndoRestoresIt()
    {
        var (s, t) = Create();
        t.RulerService.MakeTuplet(1, 2, TupletMode.PerPulse, 3);
        var tri = Derived(s);
        t.Grid.SetDisplayRulerChosen(tri.Id, true);
        t.Grid.SetDisplayRulerChosen(RulerId.Beat, true);
        Assert.IsTrue(t.RulerService.Remove(tri));
        CollectionAssert.AreEqual(new[] { "B0" }, s.Metadata.DisplayRulers);
        // 新尺子不用删掉的尺子的标识, 也就不会继承它的选择
        t.RulerService.MakeTuplet(2, 3, TupletMode.PerPulse, 5);
        Assert.AreNotEqual(tri.Id, Derived(s).Id);
        Assert.IsFalse(t.Grid.IsDisplayRulerChosen(Derived(s).Id));
        Assert.IsFalse(t.Grid.IsDisplayRulerChosen(tri.Id));
        s.History.Undo();
        s.History.Undo();
        Assert.IsTrue(t.Grid.IsDisplayRulerChosen(tri.Id));
        Render(t);
    }

    [TestMethod]
    public void Delete_RulerOthersHangOn_IsRefused_NothingDangles()
    {
        var (s, t) = Create();
        t.RulerService.MakeTuplet(1, 2, TupletMode.PerPulse, 3);
        var tri = Derived(s);
        t.Playhead.Ms = 2600;
        t.RulerService.BeginCreation();
        t.RulerService.CommitCreation();
        var child = Derived(s);
        Assert.AreEqual(tri.Id, child.Start.Ruler, "Ctrl+R 在三连音尺里: 挂在它上面");

        StringAssert.Contains(t.RulerService.RemovalBlocker(tri), "被其他尺子引用");
        StringAssert.Contains(t.RulerService.RemovalBlocker(tri), child.Id.Value);
        Assert.IsFalse(t.RulerService.Remove(tri));
        Assert.IsFalse(s.Chart.TryRemoveRuler(tri.Id, out var reason));
        StringAssert.Contains(reason, "被其他尺子引用");
        t.Selection.SelectRuler(tri.Id);
        t.DeleteSelectedRulerCommand.Execute(null);
        Assert.IsTrue(s.Chart.Rulers.Contains(tri.Id));
        StringAssert.Contains(t.RulerService.LastNotice, "被其他尺子引用");

        // 先删挂在上面的, 再删它
        Assert.IsTrue(t.RulerService.Remove(child));
        Assert.IsTrue(t.RulerService.Remove(tri));
        Render(t);
        s.History.Undo();
        s.History.Undo();
        Assert.AreEqual(tri.Id, s.Chart.Rulers.Find(child.Id)!.Start.Ruler);
        Render(t);
    }

    [TestMethod]
    public void Delete_WhileCreatingOnThatRuler_CancelsCreation()
    {
        var (s, t) = Create();
        t.RulerService.MakeTuplet(1, 2, TupletMode.PerPulse, 3);
        var tri = Derived(s);
        t.Playhead.Ms = 2600;
        Assert.IsTrue(t.RulerService.BeginCreation());
        Assert.AreEqual(tri.Id, t.RulerService.Draft!.Start.Ruler);
        Assert.IsTrue(t.RulerService.Remove(tri));
        Assert.IsFalse(t.IsCreatingRuler);
        Assert.IsNull(t.RulerDraftViewData());
        Render(t);
    }

    [TestMethod]
    public void TempoKeyframes_AreVisited_EditRulerLeavesThemAlone()
    {
        // BPM 关键帧只能放在 B0 / T0 上, 但也走同一个 TimeRef 遍历 (以前改尺子时漏掉了它们)
        var (s, t) = Create();
        t.RulerService.MakeTuplet(1, 2, TupletMode.PerPulse, 3);
        var tri = Derived(s);
        var k = new TempoKeyframe(TimeRef.Beat(6), 90);
        s.Execute(new KeyframesCommand("BPM", [new KeyframeChange(s.Chart.TempoProperty, null, k)]));
        CollectionAssert.Contains(ProjectTimeRefs.InChart(s.Chart).ToList(), TimeRef.Beat(6));
        Assert.IsTrue(t.RulerService.SetDivision(tri, 4));
        Assert.AreEqual(TimeRef.Beat(6), s.Chart.Tempo.Keyframes.Single(x => x.Bpm == 90).Time);
        Render(t);
    }

    // ================= 选中 =================

    [TestMethod]
    public void Lane_ClickSelects_HighlightsAffected_EmptyClickDeselects()
    {
        var (s, t) = Create();
        t.RulerLaneExpanded = true;
        t.RulerService.MakeTuplet(1, 2, TupletMode.PerPulse, 3);
        var tri = Derived(s);
        t.Playhead.Ms = 2600;
        t.RulerService.BeginCreation();
        t.RulerService.CommitCreation();
        var child = Derived(s);

        Assert.IsFalse(t.RulerLanePointerPressed(300, RowY(0)));
        Assert.AreEqual(tri.Id, t.Selection.Ruler);
        Assert.IsFalse(t.Grid.IsDisplayRulerChosen(tri.Id), "单击尺子只是选中, 不改显示尺");
        var bars = t.RulerLaneBars();
        Assert.IsTrue(bars.Single(b => b.Ruler.Id == tri.Id).IsSelected);
        Assert.IsTrue(bars.Single(b => b.Ruler.Id == child.Id).IsAffected, "挂在它上面: 改它会受影响");

        // 母尺: 所有挂在它上面的都受影响
        t.RulerLanePointerPressed(300, RowY(TimelineViewModel.RulerLaneMotherRow));
        Assert.AreEqual(RulerId.Beat, t.Selection.Ruler);
        Assert.IsTrue(t.RulerLaneMotherView().IsSelected);
        Assert.IsTrue(t.RulerLaneBars().All(b => b.IsAffected));
        t.DeleteSelectedRulerCommand.Execute(null);
        Assert.AreEqual("母尺不能删除", t.RulerService.LastNotice);

        // 空白处: 取消选中
        t.RulerLanePointerPressed(900, RowY(0));
        Assert.IsNull(t.Selection.Ruler);
        Assert.IsFalse(t.DeleteSelectedRulerCommand.CanExecute(null));

        // 选中别的东西 (关键帧) 时取消
        t.Selection.SelectRuler(child.Id);
        var line = s.Chart.Lines[0];
        var kf = new Keyframe<double>(TimeRef.Beat(1), 0);
        s.Execute(new KeyframesCommand("k", [new KeyframeChange(line.Properties.Rotation, null, kf)]));
        t.Selection.SelectKeyframes([new KeyframeRef(line.Properties.Rotation, kf)]);
        Assert.IsNull(t.Selection.Ruler);
    }

    [TestMethod]
    public void Lane_DeleteSelected_ThenUndo()
    {
        var (s, t) = Create();
        t.RulerLaneExpanded = true;
        t.RulerService.MakeTuplet(1, 2, TupletMode.PerPulse, 3);
        var tri = Derived(s);
        t.RulerLanePointerPressed(300, RowY(0));
        Assert.IsTrue(t.DeleteSelectedRulerCommand.CanExecute(null));
        t.DeleteSelectedRulerCommand.Execute(null);
        Assert.IsFalse(s.Chart.Rulers.Contains(tri.Id));
        Assert.IsNull(t.Selection.Ruler);
        Assert.IsEmpty(t.RulerLaneBars());
        s.History.Undo();
        Assert.HasCount(1, t.RulerLaneBars());
    }

    // ================= 颜色 =================

    [TestMethod]
    public void RulerColour_FollowsItsId_NotChangedByDeletingOthers_DraftUsesTheNewRulersColour()
    {
        var (s, t) = Create();
        t.RulerService.MakeTuplet(1, 2, TupletMode.PerPulse, 3);
        t.RulerService.MakeTuplet(3, 4, TupletMode.PerPulse, 5);
        t.RulerService.MakeTuplet(5, 6, TupletMode.PerPulse, 7);
        var ids = s.Chart.Rulers.Rulers.Where(r => !r.IsRoot).Select(r => r.Id).ToArray();
        var colours = ids.Select(RulerColors.IndexOf).ToArray();
        Assert.AreEqual(3, colours.Distinct().Count());
        t.RulerService.Remove(s.Chart.Rulers.Find(ids[0])!);
        Assert.AreEqual(colours[2], RulerColors.IndexOf(ids[2]), "删掉前面的尺子, 后面的不变色");
        Assert.AreEqual(colours[2], t.RulerLaneBars().Single(b => b.Ruler.Id == ids[2]).ColorIndex);

        // 创建尺子的把手: 新尺子将用的颜色 (删掉的 R1 的标识不再用, 新尺子是 R4)
        t.Playhead.Ms = 9000;
        Assert.IsTrue(t.RulerService.BeginCreation());
        Assert.AreEqual(new RulerId("R4"), s.Chart.Rulers.NextFreeId());
        int next = RulerColors.IndexOf(new RulerId("R4"));
        Assert.AreEqual(next, t.RulerDraftViewData()!.ColorIndex);
        t.RulerService.CommitCreation();
        Assert.AreEqual(new RulerId("R4"), Derived(s).Id);
        Assert.AreEqual(next, t.RulerLaneBars().Single(b => b.Ruler.Id == Derived(s).Id).ColorIndex);
    }

    // ================= 把手优先于工作区手柄 =================

    [TestMethod]
    public void RulerHandle_TakesPriorityOverWorkAreaHandle()
    {
        var (s, t) = Create();
        SetWorkArea(s, TimeRef.Beat(4), TimeRef.Beat(16)); // 工作区起点在第 2 小节开头 (x 200)
        t.Playhead.Ms = 2600;
        Assert.IsTrue(t.RulerService.BeginCreation()); // 把手在 x 200 / 400
        Assert.AreEqual(WorkAreaZone.Start, t.HitTestWorkArea(200));

        t.RulerPointerPressed(201, InputModifiers.None, onWorkAreaBar: true);
        t.RulerPointerMoved(251, InputModifiers.None);
        t.RulerPointerReleased();
        Assert.AreNotEqual(TimeRef.Beat(4), t.RulerService.Draft!.Start, "拖的是创建尺子的左把手");
        Assert.AreEqual(TimeRef.Beat(4), s.Metadata.WorkAreaStart, "工作区不动");
    }
}
