using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Input;
using Axphi.Presentation.Problems;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>
/// 尺子道里的编辑: 连同挂在上面的尺子一起删除 (先确认, 精确改挂, 问题栏里的"不在刻度上"警告)、自由尺、拖动尺子 (整体移动落点、拖一端)。
/// 视口 1000 宽, 0.1 px/ms, 从 0 开始: x = ms / 10, 120 BPM: 1 拍 = 500ms = 50px, 4/4 一小节 = 200px; 吸附细分 1/4 拍。
/// </summary>
[TestClass]
public sealed class RulerLaneEditTests
{
    private sealed record Env(DocumentSession S, TimelineViewModel T, ProblemService P, ProblemsViewModel Problems, FakeTimelineHost Host)
    {
        public RulerService R => T.RulerService;
        public JudgeLine Line => S.Chart.Lines[0];
        public RulerGraph G => S.Chart.Rulers;
    }

    private static Env Create()
    {
        var s = new DocumentSession();
        s.Chart.Duration = TimeRef.Ms(20000);
        var t = Fakes.CreateTimeline(s, new FakeAudioEngine(), new ManualTime());
        t.SetViewport(1000, 400);
        t.PxPerMs = 0.1;
        t.ScrollTo(ms: 0, y: 0);
        t.RulerLaneExpanded = true;
        var p = new ProblemService(s, t.Playhead, t.Playback);
        return new Env(s, t, p, new ProblemsViewModel(p, t), Fakes.HostOf(t));
    }

    private static double RowY(int row) => TimelineViewModel.RulerLaneRowTop(row) + TimelineViewModel.RulerLaneBarHeight / 2;

    /// <summary>第 2 小节 (第 4~8 拍, x 200~400) 的三连音尺 (12 格), 和 Ctrl+R 在它上面建的尺子 (整段, 24 格; 尺子道第 1 排)。</summary>
    private static (Ruler Tri, Ruler Child) TriWithChild(Env e)
    {
        e.R.MakeTuplet(1, 2, TupletMode.PerPulse, 3);
        var tri = e.G.Rulers.Last(r => !r.IsRoot);
        e.T.Playhead.Ms = 2600;
        Assert.IsTrue(e.R.BeginCreation());
        Assert.IsTrue(e.R.CommitCreation());
        var child = e.G.Rulers.Last(r => !r.IsRoot);
        Assert.AreEqual(tri.Id, child.Start.Ruler);
        return (tri, child);
    }

    private static void AddNote(Env e, TimeRef time) => e.S.Execute(new AddNotesCommand([(e.Line, new Note(NoteKind.Tap, time))]));

    private static IEnumerable<Problem> OffTick(Env e) => e.P.Problems.Where(p => p.Source == ProblemSource.OffTick);

    // ================= 删除: 先确认, 连同挂在上面的 =================

    [TestMethod]
    public void CascadeDelete_AsksFirst_HighlightsWhatGoes_ThenOneUndo()
    {
        var e = Create();
        var (tri, child) = TriWithChild(e);
        AddNote(e, new TimeRef(tri.Id, 1));   // 第 4⅓ 拍: 改挂后不在母尺的刻度上
        AddNote(e, new TimeRef(child.Id, 4)); // 第 4⅔ 拍
        AddNote(e, new TimeRef(tri.Id, 3));   // 第 5 拍
        int undo = e.S.History.UndoCount;
        e.T.Selection.SelectRuler(tri.Id);

        e.T.DeleteSelectedRulerCommand.Execute(null);
        Assert.IsTrue(e.G.Contains(tri.Id), "第一次不删");
        var notice = e.Host.Notices.Last();
        Assert.AreEqual(NoticeLevel.Confirm, notice.Level, "一直显示");
        StringAssert.StartsWith(notice.Message, "确定删除? 此操作会删除 2 把尺子, 3 项改挂，时间不变，3 处回到母尺，2 项不在刻度上");
        StringAssert.Contains(notice.Message, "再按 X / Delete / Enter 确认, Esc 取消");
        var bars = e.T.RulerLaneBars();
        Assert.IsTrue(bars.All(b => b.IsDoomed), "要删的两把都标出来");

        double[] before = e.Line.Notes.Select(n => e.G.ToMs(n.HitTime)).ToArray();
        Assert.IsTrue(e.R.ConfirmDelete(), "X / Delete / Enter: 确认");
        Assert.AreEqual(1, e.Host.HiddenNotices, "收起确认提示");
        Assert.IsFalse(e.G.Contains(tri.Id) || e.G.Contains(child.Id));
        CollectionAssert.AreEqual(before, e.Line.Notes.Select(n => e.G.ToMs(n.HitTime)).ToArray(), "时间不变");
        Assert.IsTrue(e.Line.Notes.All(n => n.HitTime.Ruler == RulerId.Beat));
        Assert.AreEqual(undo + 1, e.S.History.UndoCount, "一步撤销");
        Assert.IsEmpty(e.T.RulerLaneBars());

        e.S.History.Undo();
        Assert.AreEqual(child, e.G.Find(child.Id));
        Assert.AreEqual(new TimeRef(tri.Id, 1), e.Line.Notes[0].HitTime);
        Assert.AreEqual(new TimeRef(child.Id, 4), e.Line.Notes[1].HitTime);
        Assert.IsTrue(e.T.RulerLaneBars().All(b => !b.IsDoomed));
    }

    [TestMethod]
    public void CascadeDelete_OlderRulerWasMovedOntoNewerParent_ConfirmsCorrectTargetAndRestoresOrder()
    {
        var e = Create();
        e.R.MakeTuplet(1, 2, TupletMode.PerPulse, 3);
        var child = e.G.Rulers.Last();
        e.R.MakeTuplet(3, 4, TupletMode.PerPulse, 5);
        e.R.MakeTuplet(0, 1, TupletMode.PerPulse, 3);
        var parent = e.G.Rulers.Last();
        var moved = RulerEdits.EndpointMoved(e.G, e.R.LandingTargets(child), child, true, 1500, 4)!;
        Assert.AreEqual(parent.Id, moved.Start.Ruler);
        e.R.ApplyMove(child, moved, "拖动起点");
        var before = e.G.Rulers.ToArray();
        Assert.IsFalse(e.R.RequestDelete(parent));
        Assert.AreEqual(parent.Id, e.R.PendingDelete!.Ruler);
        Assert.IsTrue(e.R.RequestDelete(parent));
        Assert.IsFalse(e.G.Contains(parent.Id) || e.G.Contains(child.Id));
        e.S.History.Undo();
        CollectionAssert.AreEqual(before, e.G.Rulers.ToArray());
        e.S.History.Redo();
        Assert.IsFalse(e.G.Contains(parent.Id) || e.G.Contains(child.Id));
    }

    [TestMethod]
    public void CascadeDelete_EscSelectionChangeOrOtherEditCancels()
    {
        var e = Create();
        var (tri, child) = TriWithChild(e);
        e.T.Selection.SelectRuler(tri.Id);

        Assert.IsFalse(e.R.DeleteSelected());
        e.R.CancelDelete(); // Esc
        Assert.IsNull(e.R.PendingDelete);
        Assert.AreEqual(1, e.Host.HiddenNotices);
        Assert.IsFalse(e.R.ConfirmDelete(), "取消后没有可确认的");
        Assert.IsTrue(e.G.Contains(tri.Id));

        Assert.IsFalse(e.R.DeleteSelected());
        e.T.Selection.SelectRuler(child.Id); // 改了选择
        Assert.IsNull(e.R.PendingDelete);

        e.T.Selection.SelectRuler(tri.Id);
        Assert.IsFalse(e.R.DeleteSelected());
        AddNote(e, TimeRef.Beat(1)); // 别的操作
        Assert.IsNull(e.R.PendingDelete);

        Assert.IsFalse(e.R.DeleteSelected());
        e.T.RulerLanePointerPressed(900, RowY(0)); // 在尺子道里点别处
        Assert.IsNull(e.R.PendingDelete);
        Assert.IsTrue(e.G.Contains(tri.Id) && e.G.Contains(child.Id));
    }

    [TestMethod]
    public void LeafRulerWithItems_DeletesAtOnce_ShortNoticeCountsRebound()
    {
        var e = Create();
        var (tri, child) = TriWithChild(e);
        AddNote(e, new TimeRef(child.Id, 1));
        e.S.Execute(new KeyframesCommand("k", [new KeyframeChange(e.Line.Properties.Rotation, null, new Keyframe<double>(new TimeRef(child.Id, 2), 5))]));
        var plan = e.R.PlanDelete(child)!;
        Assert.AreEqual(2, plan.Rebound);
        Assert.AreEqual(1, plan.OffTick);
        Assert.AreEqual(new ReboundPositions(1, 1, 0), plan.Positions);
        Assert.AreEqual(child.Id, e.Line.Properties.Rotation.Keyframes.Single().Time.Ruler);
        e.T.Selection.SelectRuler(child.Id);
        Assert.IsTrue(e.R.DeleteSelected());
        Assert.IsFalse(e.G.Contains(child.Id));
        var notice = e.Host.Notices.Last();
        Assert.AreEqual(NoticeLevel.Hint, notice.Level);
        Assert.AreEqual("已删除尺子, 2 项改挂，时间不变，1 处跟随等分尺，1 处回到母尺，1 项不在刻度上", notice.Message);
        Assert.AreEqual(RulerId.Beat, e.Line.Notes[0].HitTime.Ruler);
        Assert.AreEqual(4 + 1.0 / 6, e.Line.Notes[0].HitTime.Local, 1e-9);
        Assert.AreEqual(new TimeRef(tri.Id, 1), e.Line.Properties.Rotation.Keyframes.Single().Time);
        Assert.AreEqual(TimeRefKind.NoteHit, OffTick(e).Single().Location.Site);
    }

    [TestMethod]
    public void DeleteMode_ChangesNextDelete_NotPendingConfirmationOrRedo()
    {
        var e = Create();
        var (tri, child) = TriWithChild(e);
        AddNote(e, new TimeRef(child.Id, 2));
        var note = e.Line.Notes.Single();
        Assert.IsFalse(e.R.RequestDelete(tri));
        e.T.Preferences.RulerRebindMode = RulerRebindMode.RootOnly;
        Assert.IsNull(e.R.PendingDelete);
        Assert.IsFalse(e.R.ConfirmDelete());
        Assert.IsTrue(e.R.RequestDelete(child));
        Assert.AreEqual(RulerId.Beat, note.HitTime.Ruler);
        Assert.HasCount(1, OffTick(e));
        e.S.History.Undo();
        e.T.Preferences.RulerRebindMode = RulerRebindMode.Ancestors;
        e.S.History.Redo();
        Assert.AreEqual(RulerId.Beat, note.HitTime.Ruler);
        e.S.History.Undo();
        Assert.IsTrue(e.R.Remove(child));
        Assert.AreEqual(new TimeRef(tri.Id, 1), note.HitTime);
        Assert.IsEmpty(OffTick(e));
    }

    [TestMethod]
    public void CascadeDelete_SeveralMatchingRulers_ExplainsFallbackBeforeAndAfter()
    {
        var e = Create();
        var (tri, child) = TriWithChild(e);
        e.R.MakeTuplet(1, 2, TupletMode.PerPulse, 9);
        e.R.MakeTuplet(1, 2, TupletMode.PerPulse, 12);
        var original = new TimeRef(child.Id, 2);
        AddNote(e, original);
        Assert.IsFalse(e.R.RequestDelete(tri));
        Assert.AreEqual(original, e.Line.Notes.Single().HitTime);
        const string message = "1 处回到母尺（其中 1 处有多把尺子对齐）";
        StringAssert.Contains(e.Host.Notices.Last().Message, message);
        Assert.IsTrue(e.R.ConfirmDelete());
        StringAssert.Contains(e.Host.Notices.Last().Message, message);
        Assert.AreEqual(TimeRef.Beat(4 + 1.0 / 3), e.Line.Notes.Single().HitTime);
        Assert.HasCount(1, OffTick(e));
    }

    [TestMethod]
    public void FreeRulerBeyondEndlessFreeze_PreservesOffsetUntilItCanBeResolved()
    {
        var e = Create();
        var free = new Ruler { Id = new("R1"), Kind = RulerKind.Free, Start = TimeRef.Beat(4), End = TimeRef.Beat(8) };
        e.G.Add(free);
        var original = new TimeRef(free.Id, 125);
        AddNote(e, original);
        var note = e.Line.Notes.Single();
        e.S.Chart.Tempo.AddKeyframe(new TempoKeyframe(TimeRef.Beat(3), 0));
        int before = e.S.History.UndoCount;
        var blocker = e.R.PlanDelete(free)!.Blocker;
        Assert.IsNotNull(blocker);
        Assert.IsFalse(e.R.RequestDelete(free));
        Assert.AreEqual(blocker, e.Host.Notices.Last().Message);
        Assert.IsTrue(e.G.Contains(free.Id));
        Assert.AreEqual(original, note.HitTime);
        Assert.AreEqual(before, e.S.History.UndoCount);
        e.S.Chart.Tempo.AddKeyframe(new TempoKeyframe(TimeRef.Ms(3000), 120));
        Assert.IsTrue(e.R.RequestDelete(free));
        Assert.AreEqual(3625, e.G.ToMs(note.HitTime), 1e-9);
    }

    [TestMethod]
    public void RightClickDelete_GoesThroughTheSameConfirmation()
    {
        var e = Create();
        var (tri, _) = TriWithChild(e);
        var item = e.T.RulerLaneContextActions(300, RowY(0)).First(a => a.Header.StartsWith("删除这把尺子", StringComparison.Ordinal));
        StringAssert.Contains(item.Header, "连同挂在它上面的 1 把");
        item.Execute!();
        Assert.IsNotNull(e.R.PendingDelete);
        Assert.AreEqual(tri.Id, e.T.Selection.Ruler);
        Assert.IsTrue(e.R.DeleteSelected(), "再按 X: 确认");
        Assert.IsFalse(e.G.Contains(tri.Id));
    }

    // ================= 问题栏: 不在刻度上 =================

    [TestMethod]
    public void OffTickWarnings_AppearAfterDelete_GoAwayAfterUndo_AndWhenDraggedOntoATick()
    {
        var e = Create();
        e.R.MakeTuplet(1, 2, TupletMode.PerPulse, 3);
        var tri = e.G.Rulers.Last(r => !r.IsRoot);
        // 拍号点拖到三连音的第 1 格上 (第 4⅓ 拍, x 216.7); 按住 Shift: 不吸附, 落在显示尺 (三连音尺) 的刻度上
        Assert.IsTrue(e.T.SetMeterAtBar(1, new TimeSignature(3, 4)));
        e.T.ExpandAudio();
        var row = e.T.Rows.OfType<MeterRow>().Single();
        double y = row.Top + row.Height / 2 - e.T.ScrollY;
        Drag(e.T, 200, 217, y, InputModifiers.Shift);
        Assert.AreEqual(new TimeRef(tri.Id, 1), e.S.Chart.Meters.Points[1].Time);
        Assert.IsEmpty(OffTick(e));

        Assert.IsTrue(e.R.Remove(tri));
        var warning = OffTick(e).Single();
        Assert.AreEqual(ProblemLevel.Warning, warning.Level);
        Assert.AreEqual("拍号点" + OffTickProblems.RootMessage, warning.Message);
        StringAssert.StartsWith(warning.LocationText, "拍号点 · ");
        Assert.AreEqual(1, e.Problems.WarningCount);

        e.S.History.Undo();
        Assert.IsEmpty(OffTick(e), "撤销后没有了");
        e.S.History.Redo();
        Assert.HasCount(1, OffTick(e));

        // 点这条警告: 选中这个拍号点, 游标移过去
        e.T.Playhead.Ms = 0;
        Assert.IsTrue(e.Problems.NavigateTo(OffTick(e).Single()));
        Assert.AreEqual(2000 + 500.0 / 3, e.T.Playhead.Ms, 1e-6);
        CollectionAssert.AreEqual(new[] { e.S.Chart.Meters.Points[1].Time }, e.T.Selection.MeterPoints.ToArray());

        // 拖到刻度上: 警告没了
        Drag(e.T, 217, 300, y, InputModifiers.Shift);
        Assert.AreEqual(TimeRef.Beat(6), e.S.Chart.Meters.Points[1].Time);
        Assert.IsEmpty(OffTick(e));
    }

    [TestMethod]
    public void OffTickWarnings_CoverEveryTimePosition_GroupedPerLineAndProperty_Navigable()
    {
        var e = Create();
        var line = e.Line;
        var third = TimeRef.Beat(1.0 / 3);
        line.Start = TimeRef.Beat(2 + 1.0 / 3);
        line.End = TimeRef.Beat(30);
        var notes = Enumerable.Range(0, 50).Select(i => new Note(NoteKind.Tap, TimeRef.Beat(4 + i + 1.0 / 3))).ToList();
        foreach (var n in notes) line.AddNote(n);
        line.AddNote(new Note(NoteKind.Tap, TimeRef.Beat(3))); // 在刻度上
        foreach (var n in notes.Take(3)) n.Properties.Opacity.Add(new Keyframe<double>(TimeRef.Beat(5 + 2.0 / 3), 0.5));
        line.Properties.Rotation.Add(new Keyframe<double>(third, 10));
        line.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Beat(2.5), 20));
        e.S.Chart.TempoProperty.AddKeyframe(new TempoKeyframe(TimeRef.Ms(1234.5), 100));
        e.S.Chart.Duration = TimeRef.Ms(19999.5);
        e.S.Metadata.WorkAreaEnd = TimeRef.Beat(10 + 1.0 / 3);
        e.P.Refresh();

        var list = OffTick(e).ToList();
        string Of(string location) => list.Single(p => p.LocationText.Contains(location, StringComparison.Ordinal)).Message;
        Assert.AreEqual("50 个 note " + OffTickProblems.RootMessage + " (跳到最早的一个)", Of("note 时刻"), "50 个 note 一条");
        Assert.AreEqual("3 个关键帧" + OffTickProblems.RootMessage + " (跳到最早的一个)", Of("不透明度"), "这条线上所有 note 的同一属性一条");
        Assert.AreEqual("关键帧" + OffTickProblems.RootMessage, Of("旋转"));
        Assert.AreEqual("关键帧" + OffTickProblems.RootMessage, Of("BPM"));
        Assert.AreEqual(OffTickProblems.RootMessage, Of("入点"));
        Assert.AreEqual(OffTickProblems.RootMessage, Of("合成结尾"));
        Assert.AreEqual(OffTickProblems.RootMessage, Of("工作区结尾"));
        Assert.HasCount(7, list);
        Assert.IsFalse(list.Any(p => p.LocationText.Contains("出点", StringComparison.Ordinal)), "出点在刻度上");

        // 入点: 选中判定线, 游标到入点
        Assert.IsTrue(e.Problems.NavigateTo(list.Single(p => p.LocationText.Contains("入点", StringComparison.Ordinal))));
        Assert.AreEqual(e.G.ToMs(line.Start!.Value), e.T.Playhead.Ms, 1e-6);
        CollectionAssert.Contains(e.T.Selection.Lines.ToList(), line);
        // note: 选中最早的那个
        Assert.IsTrue(e.Problems.NavigateTo(list.Single(p => p.LocationText.Contains("note 时刻", StringComparison.Ordinal))));
        CollectionAssert.AreEqual(new[] { notes[0] }, e.T.Selection.Notes.Items.ToList());
        Assert.AreEqual(e.G.ToMs(notes[0].HitTime), e.T.Playhead.Ms, 1e-6);
        // 工作区结尾: 游标移过去
        Assert.IsTrue(e.Problems.NavigateTo(list.Single(p => p.LocationText.Contains("工作区结尾", StringComparison.Ordinal))));
        Assert.AreEqual(e.G.ToMs(e.S.Metadata.WorkAreaEnd!.Value), e.T.Playhead.Ms, 1e-6);
        // 关键帧: 选中它
        Assert.IsTrue(e.Problems.NavigateTo(list.Single(p => p.LocationText.Contains("旋转", StringComparison.Ordinal))));
        Assert.AreEqual(third, e.T.Selection.Keyframes.Single().Keyframe.Time);
    }

    private static void Drag(TimelineViewModel t, double x0, double x1, double y, InputModifiers mods)
    {
        t.GraphPointerPressed(x0, y, mods, PointerButton.Left, 1);
        t.GraphPointerMoved((x0 + x1) / 2, y, mods);
        t.GraphPointerMoved(x1, y, mods);
        t.GraphPointerReleased(x1, y, mods);
    }

    // ================= 自由尺 =================

    [TestMethod]
    public void FreeDraft_FToggles_DigitsIgnored_CommitsAFreeRuler_DrawnAsPlainBar()
    {
        var e = Create();
        e.T.Playhead.Ms = 9000; // 第 5 小节 (第 16~20 拍, x 800~1000)
        Assert.IsTrue(e.R.BeginCreation());
        Assert.IsTrue(e.R.DraftKeyDown(RulerDraftKey.Free));
        var view = e.T.RulerDraftViewData()!;
        Assert.IsTrue(view.IsFree);
        Assert.AreEqual("自由", view.Label);
        Assert.IsEmpty(view.Ticks);
        int n = e.R.Draft!.Divisions;
        Assert.IsTrue(e.R.DraftKeyDown(RulerDraftKey.Digit, 5), "数字键不起作用, 但也不交给别人");
        Assert.AreEqual(n, e.R.Draft!.Divisions);
        Assert.IsFalse(e.R.DraftTyping);
        // 再按 F 变回来; 再按一次又是自由尺
        e.R.DraftKeyDown(RulerDraftKey.Free);
        Assert.AreEqual(n.ToString(System.Globalization.CultureInfo.InvariantCulture), e.T.RulerDraftViewData()!.Label);
        e.R.DraftKeyDown(RulerDraftKey.Free);

        Assert.IsTrue(e.R.DraftKeyDown(RulerDraftKey.Enter));
        var free = e.G.Rulers.Last(r => !r.IsRoot);
        Assert.IsTrue(free.IsFree);
        Assert.AreEqual("自由尺 第 5 小节", free.Name);
        var bar = e.T.RulerLaneBars().Single();
        Assert.AreEqual("自由", bar.Label);
        Assert.IsEmpty(bar.Ticks!);

        // 它的范围里按整毫秒放置 (离起点的毫秒数)
        Assert.AreEqual(new TimeRef(free.Id, 500), e.T.Snapper.Place(8500.3, e.G));
        // 它是 DAG 的终点: 不能在它上面创建尺子
        e.T.Playhead.Ms = 8500;
        Assert.IsFalse(e.R.BeginCreation());
        Assert.AreEqual(RulerEdits.CannotCreateOnFree, e.R.LastNotice);
        // 也能选中、拖动、删除
        Assert.IsTrue(e.T.RulerLanePointerPressed(900, RowY(0)));
        e.T.RulerLanePointerMoved(850);
        e.T.RulerLanePointerReleased();
        Assert.AreEqual(TimeRef.Beat(15), e.G.Find(free.Id)!.Start);
        e.T.Selection.SelectRuler(free.Id);
        Assert.IsTrue(e.R.DeleteSelected());
        Assert.IsFalse(e.G.Contains(free.Id));
    }

    // ================= 拖动 =================

    [TestMethod]
    public void BodyDrag_MovesLandingPoints_DependentsAndNotesFollow_OneUndo()
    {
        var e = Create();
        var (tri, child) = TriWithChild(e);
        AddNote(e, new TimeRef(tri.Id, 3)); // 第 5 拍
        int undo = e.S.History.UndoCount;

        Assert.IsTrue(e.T.RulerLanePointerPressed(300, RowY(0)));
        Assert.AreEqual(tri.Id, e.T.Selection.Ruler);
        e.T.RulerLanePointerMoved(301);
        Assert.AreEqual(tri, e.G.Find(tri.Id), "没过拖动阈值");
        e.T.RulerLanePointerMoved(406); // 2.12 拍: 起点到第 6.12 拍附近 → 1/4 拍的网格上是第 6 拍
        var moved = e.G.Find(tri.Id)!;
        Assert.AreEqual(TimeRef.Beat(6), moved.Start);
        Assert.AreEqual(TimeRef.Beat(10), moved.End, "长度不变");
        Assert.AreEqual(12, moved.Segments, "等分数不变");
        var bars = e.T.RulerLaneBars();
        Assert.IsTrue(bars.Single(b => b.Ruler.Id == child.Id).IsAffected, "挂在它上面的一直高亮");
        Assert.AreEqual(e.G.ToMs(moved.Start), e.G.ToMs(e.G.Find(child.Id)!.Start), 1e-9, "挂在它上面的跟着移动");
        Assert.AreEqual(e.G.ToMs(moved.Start) + 500, e.G.ToMs(e.Line.Notes[0].HitTime), 1e-9, "落在它刻度上的 note 跟着移动");
        e.T.RulerLanePointerReleased();
        Assert.AreEqual(undo + 1, e.S.History.UndoCount, "一步撤销");
        Assert.AreEqual("移动尺子", e.S.History.UndoDescription);

        e.S.History.Undo();
        Assert.AreEqual(TimeRef.Beat(4), e.G.Find(tri.Id)!.Start);
        Assert.AreEqual(2500, e.G.ToMs(e.Line.Notes[0].HitTime), 1e-9);
    }

    [TestMethod]
    public void Drag_EscRestoresTheOriginal()
    {
        var e = Create();
        var (tri, child) = TriWithChild(e);
        int undo = e.S.History.UndoCount;
        Assert.IsTrue(e.T.RulerLanePointerPressed(300, RowY(0)));
        e.T.RulerLanePointerMoved(500);
        Assert.AreNotEqual(tri, e.G.Find(tri.Id));
        e.T.CancelRulerLaneDrag();
        Assert.AreEqual(tri, e.G.Find(tri.Id));
        Assert.AreEqual(child, e.G.Find(child.Id));
        Assert.AreEqual(undo, e.S.History.UndoCount);
        Assert.IsFalse(e.T.IsDraggingRulerLane);
    }

    [TestMethod]
    public void EndpointDrag_OnlyThatEnd_TicksStretch_InvalidStaysAtLastValid()
    {
        var e = Create();
        e.R.MakeTuplet(1, 2, TupletMode.PerPulse, 3); // 第 4~8 拍
        var tri = e.G.Rulers.Last(r => !r.IsRoot);
        Assert.AreEqual(RulerBarZone.EndEdge, e.T.HitTestRulerLane(399, RowY(0))!.Value.Zone);

        Assert.IsTrue(e.T.RulerLanePointerPressed(399, RowY(0)));
        e.T.RulerLanePointerMoved(499); // 第 10 拍
        var r = e.G.Find(tri.Id)!;
        Assert.AreEqual(TimeRef.Beat(4), r.Start);
        Assert.AreEqual(TimeRef.Beat(10), r.End);
        Assert.AreEqual(12, r.Segments);
        e.T.RulerLanePointerMoved(150); // 越过起点: 停在上一个合法的位置
        Assert.AreEqual(TimeRef.Beat(10), e.G.Find(tri.Id)!.End);
        e.T.RulerLanePointerMoved(400, InputModifiers.Shift); // 按住 Shift: 母尺上落到最小单位
        e.T.RulerLanePointerReleased();
        Assert.AreEqual(TimeRef.Beat(8 + 1.0 / 32), e.G.Find(tri.Id)!.End);
        e.S.History.Undo();
        Assert.AreEqual(tri, e.G.Find(tri.Id));
    }

    [TestMethod]
    public void RulerCreatedOnAnotherRuler_IsDraggable_LandsOnItsParentsTicks()
    {
        var e = Create();
        var (tri, child) = TriWithChild(e);
        // 建在三连音尺上的尺子 (第 1 排): 以前不能在尺子道里改范围
        Assert.AreEqual(RulerBarZone.EndEdge, e.T.HitTestRulerLane(399, RowY(1))!.Value.Zone);
        Assert.IsTrue(e.T.RulerLanePointerPressed(399, RowY(1)));
        e.T.RulerLanePointerMoved(351); // 第 7 拍附近: 三连音尺的第 9 格
        e.T.RulerLanePointerReleased();
        var moved = e.G.Find(child.Id)!;
        Assert.AreEqual(new TimeRef(tri.Id, 9), moved.End);
        Assert.AreEqual(child.Start, moved.Start);
        Assert.AreEqual(child.Segments, moved.Segments);

        // 三连音尺的端点不能落到挂在它上面的尺子上: 拖到它们的地方也只落在母尺上
        Assert.IsTrue(e.T.RulerLanePointerPressed(201, RowY(0)));
        e.T.RulerLanePointerMoved(262);
        e.T.RulerLanePointerReleased();
        Assert.AreEqual(RulerId.Beat, e.G.Find(tri.Id)!.Start.Ruler);
    }
}
