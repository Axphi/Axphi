using Axphi.Core.Editing;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Input;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>
/// 创建尺子 (Ctrl+R)、显示尺、尺子道的列表 (挂在父尺子下面)。
/// 视口 1000 宽, 0.1 px/ms, 从 0 开始: x = ms / 10, 120 BPM: 1 拍 = 500ms = 50px, 4/4 一小节 = 200px (第 2 小节 x 200~400)。
/// </summary>
[TestClass]
public sealed class RulerCreateTests
{
    private static (DocumentSession S, TimelineViewModel T) Create()
    {
        var s = new DocumentSession();
        s.Chart.Duration = TimeRef.Ms(20000);
        var t = Fakes.CreateTimeline(s);
        t.Snapper.Enabled = false; // 默认: 按住 Shift 才吸附
        t.SetViewport(1000, 400);
        t.PxPerMs = 0.1;
        t.ScrollTo(ms: 0, y: 0);
        return (s, t);
    }

    private static double RowY(int row) => TimelineViewModel.RulerLaneRowTop(row) + TimelineViewModel.RulerLaneBarHeight / 2;

    private static Ruler Derived(DocumentSession s) => s.Chart.Rulers.Rulers.Last(r => !r.IsRoot);

    // ================= 默认范围 =================

    [TestMethod]
    public void CtrlR_DefaultsToBarAtPlayhead_ButtonText_SecondPressCommitsOneUndo()
    {
        var (s, t) = Create();
        t.Playhead.Ms = 2600; // 第 2 小节 (第 4~8 拍) 里
        Assert.AreEqual("创建尺子", t.CreateRulerButtonText);
        int undo = s.History.UndoCount;

        t.CreateOrCommitRulerCommand.Execute(null);
        Assert.IsTrue(t.IsCreatingRuler);
        Assert.AreEqual("确定尺子", t.CreateRulerButtonText);
        Assert.AreEqual(new RulerDraft(TimeRef.Beat(4), TimeRef.Beat(8), 12), t.RulerService.Draft, "默认每拍 3 等分: 4/4 一小节 12 等分");
        var view = t.RulerDraftViewData()!;
        Assert.AreEqual(200, view.X0, 1e-6);
        Assert.AreEqual(400, view.X1, 1e-6);
        Assert.HasCount(11, view.Ticks);
        Assert.AreEqual(undo, s.History.UndoCount, "进入状态不改谱面");

        t.CreateOrCommitRulerCommand.Execute(null);
        Assert.IsFalse(t.IsCreatingRuler);
        Assert.AreEqual("创建尺子", t.CreateRulerButtonText);
        var r = Derived(s);
        Assert.AreEqual(TimeRef.Beat(4), r.Start);
        Assert.AreEqual(TimeRef.Beat(8), r.End);
        Assert.AreEqual(12, r.Segments);
        Assert.AreEqual(undo + 1, s.History.UndoCount);
        Assert.AreEqual("创建尺子", s.History.UndoDescription);
        s.History.Undo();
        Assert.IsFalse(s.Chart.Rulers.Rulers.Any(x => !x.IsRoot));
    }

    [TestMethod]
    public void CtrlR_TruncatedBar_UsesTheShortBar()
    {
        var (s, t) = Create();
        // 第 6 拍起 3/4: 第 2 小节 (第 4 拍起) 被截短成 2 拍
        s.Chart.Meters.SetPoints([new MeterPoint(0, TimeSignature.Common), new MeterPoint(6, new TimeSignature(3, 4))]);
        t.Playhead.Ms = 2600;
        Assert.IsTrue(t.RulerService.BeginCreation());
        Assert.AreEqual(new RulerDraft(TimeRef.Beat(4), TimeRef.Beat(6), 6), t.RulerService.Draft);
    }

    [TestMethod]
    public void CtrlR_InsideDerivedRuler_UsesItsRange_NewRulerHangsUnderIt()
    {
        var (s, t) = Create();
        t.RulerService.MakeTuplet(1, 2, TupletMode.PerPulse, 3);
        var tri = Derived(s);
        t.Playhead.Ms = 2600;
        Assert.IsTrue(t.RulerService.BeginCreation());
        Assert.AreEqual(new RulerDraft(new TimeRef(tri.Id, 0), new TimeRef(tri.Id, 12), 24), t.RulerService.Draft, "默认把每一格再分两份");
        Assert.IsTrue(t.RulerService.CommitCreation());
        var child = Derived(s);
        Assert.AreEqual(tri.Id, child.Start.Ruler, "两端在三连音尺上 (尺子 DAG)");
        Assert.IsTrue(s.Chart.Rulers.DependsOn(child.Id, tri.Id));
        var bars = t.RulerLaneBars();
        Assert.AreEqual(0, bars.Single(b => b.Ruler.Id == tri.Id).Row);
        Assert.AreEqual(1, bars.Single(b => b.Ruler.Id == child.Id).Row, "挂在三连音尺下面");
        Assert.IsEmpty(t.RulerLaneFeet(), "两端都在正上方的尺子上, 不用画辅助线");
        // 新尺子是这里的显示尺: 吸附到它的刻度
        Assert.AreEqual(child.Id, t.Grid.DisplayRulers.At(2600));
    }

    [TestMethod]
    public void CtrlR_OnMillisecondRuler_Refused()
    {
        var (s, t) = Create();
        // 第 2 拍 (1000ms) 起冻结 (BPM=0), 2000ms 起 120 BPM: 冻结里只有毫秒
        s.Chart.Tempo.AddKeyframe(new TempoKeyframe(TimeRef.Beat(2), 0));
        s.Chart.Tempo.AddKeyframe(new TempoKeyframe(TimeRef.Ms(2000), 120));
        string? notice = null;
        t.RulerService.NoticeRaised += (_, m) => notice = m;
        t.Playhead.Ms = 1500;
        t.CreateOrCommitRulerCommand.Execute(null);
        Assert.IsFalse(t.IsCreatingRuler);
        Assert.AreEqual("此处不允许创建尺子", notice);
        Assert.AreEqual("创建尺子", t.CreateRulerButtonText);
    }

    // ================= 把手 =================

    [TestMethod]
    public void Handles_DragLikeKeyframes_SnapWithShift_CannotSwap_EscRestores()
    {
        var (s, t) = Create();
        t.Playhead.Ms = 2600; // x = 260
        t.RulerService.BeginCreation();
        Assert.AreEqual(0, t.HitTestRulerHandle(203));
        Assert.AreEqual(1, t.HitTestRulerHandle(397));
        Assert.AreEqual(-1, t.HitTestRulerHandle(300));

        // 左把手: 不吸附时落在最小单位上 (第 5.36 拍 → 5.375), Shift 吸附到 1/4 拍网格 (5.25)
        t.RulerPointerPressed(200, InputModifiers.None);
        t.RulerPointerMoved(268, InputModifiers.None);
        Assert.AreEqual(TimeRef.Beat(5.375), t.RulerService.Draft!.Start);
        t.RulerPointerMoved(268, InputModifiers.Shift);
        Assert.AreEqual(TimeRef.Beat(5.25), t.RulerService.Draft!.Start);
        // 拖过右把手: 停在右把手前面的刻度上 (左右不交换)
        t.RulerPointerMoved(900, InputModifiers.None);
        Assert.AreEqual(TimeRef.Beat(8 - 1.0 / 32), t.RulerService.Draft!.Start);
        Assert.AreEqual(TimeRef.Beat(8), t.RulerService.Draft!.End);
        t.RulerPointerReleased();
        Assert.AreEqual(TimeRef.Beat(8 - 1.0 / 32), t.RulerService.Draft!.Start);

        // 拖动中 Esc: 回到拖动前
        t.RulerPointerPressed(400, InputModifiers.None);
        t.RulerPointerMoved(500, InputModifiers.None);
        Assert.AreEqual(TimeRef.Beat(10), t.RulerService.Draft!.End);
        t.CancelInteraction();
        Assert.AreEqual(TimeRef.Beat(8), t.RulerService.Draft!.End);
        Assert.IsTrue(t.IsCreatingRuler, "取消拖动不退出创建状态");
        Assert.AreEqual(0, s.History.UndoCount, "拖动把手不进撤销栈");
    }

    [TestMethod]
    public void Handles_LandOnDisplayRulerTicks_NotOnCoveredMotherTicks()
    {
        var (s, t) = Create();
        t.RulerService.MakeTuplet(2, 3, TupletMode.PerPulse, 3); // 第 3 小节 (第 8~12 拍, x 400~600) 三连音
        var tri = Derived(s);
        t.Playhead.Ms = 2600;
        t.RulerService.BeginCreation(); // 第 2 小节
        t.RulerPointerPressed(400, InputModifiers.None);
        // 第 8.6 拍: 三连音尺的范围里, 落在它的第 2 格 (8.667 拍) 上, 不是母尺的 1/32 拍
        t.RulerPointerMoved(430, InputModifiers.None);
        Assert.AreEqual(new TimeRef(tri.Id, 2), t.RulerService.Draft!.End);
        // Shift 吸附: 母尺的 1/4 拍 (8.5) 被三连音尺盖住, 吸到三连音的刻度
        t.RulerPointerMoved(426, InputModifiers.Shift);
        Assert.AreEqual(tri.Id, t.RulerService.Draft!.End.Ruler);
        t.RulerPointerReleased();
        Assert.IsTrue(t.RulerService.CommitCreation());
        var r = Derived(s);
        Assert.AreEqual(TimeRef.Beat(4), r.Start);
        Assert.AreEqual(tri.Id, r.End.Ruler, "终点在三连音尺的刻度上");
    }

    // ================= 等分数 =================

    [TestMethod]
    public void Divisions_DigitsTypeUpDownStep_TakePriority_EscCancels()
    {
        var (s, t) = Create();
        Assert.IsFalse(t.RulerService.DraftKeyDown(RulerDraftKey.Up), "不在创建状态: 按键交给别人 (判定线编辑区的 ↑)");
        t.Playhead.Ms = 2600;
        t.RulerService.BeginCreation();
        Assert.IsTrue(t.RulerService.DraftKeyDown(RulerDraftKey.Digit, 1));
        Assert.IsTrue(t.RulerService.DraftKeyDown(RulerDraftKey.Digit, 6));
        Assert.AreEqual(16, t.RulerService.Draft!.Divisions);
        Assert.IsTrue(t.RulerDraftViewData()!.Typing);
        double playhead = t.Playhead.Ms;
        Assert.IsTrue(t.RulerService.DraftKeyDown(RulerDraftKey.Up), "↑ 由创建尺子处理 (优先于判定线编辑区的 ↑)");
        Assert.AreEqual(17, t.RulerService.Draft!.Divisions);
        Assert.AreEqual(playhead, t.Playhead.Ms, "游标不动");
        t.RulerService.DraftKeyDown(RulerDraftKey.Down);
        t.RulerService.DraftKeyDown(RulerDraftKey.Down);
        Assert.AreEqual(15, t.RulerService.Draft!.Divisions);
        // ↑ ↓ 之后再输入数字: 从头输入
        t.RulerService.DraftKeyDown(RulerDraftKey.Digit, 5);
        Assert.AreEqual(5, t.RulerService.Draft!.Divisions);
        t.RulerService.DraftKeyDown(RulerDraftKey.Digit, 0);
        Assert.AreEqual(50, t.RulerService.Draft!.Divisions);
        t.RulerService.DraftKeyDown(RulerDraftKey.Digit, 9); // 509 超过上限 256: 从这一位重新开始
        Assert.AreEqual(9, t.RulerService.Draft!.Divisions);
        t.RulerService.DraftKeyDown(RulerDraftKey.Digit, 3);
        t.RulerService.DraftKeyDown(RulerDraftKey.Backspace);
        Assert.AreEqual(9, t.RulerService.Draft!.Divisions);
        t.RulerService.DraftKeyDown(RulerDraftKey.Down);
        for (int i = 0; i < 20; i++) t.RulerService.DraftKeyDown(RulerDraftKey.Down);
        Assert.AreEqual(RulerEdits.MinDivisions, t.RulerService.Draft!.Divisions);

        Assert.IsTrue(t.RulerService.DraftKeyDown(RulerDraftKey.Escape));
        Assert.IsFalse(t.IsCreatingRuler);
        Assert.AreEqual(0, s.History.UndoCount);
        Assert.IsFalse(s.Chart.Rulers.Rulers.Any(x => !x.IsRoot));

        // Enter 也确定
        t.RulerService.BeginCreation();
        t.RulerService.DraftKeyDown(RulerDraftKey.Digit, 5);
        Assert.IsTrue(t.RulerService.DraftKeyDown(RulerDraftKey.Enter));
        Assert.AreEqual(5, Derived(s).Segments);
        Assert.AreEqual(1, s.History.UndoCount);
    }

    [TestMethod]
    public void Draft_CancelledWhenItsRulerIsUndone_SameRulerRefused()
    {
        var (s, t) = Create();
        t.Playhead.Ms = 2600;
        t.RulerService.BeginCreation();
        t.RulerService.CommitCreation();
        // 同样的尺子再来一次: 提示, 不加
        t.RulerService.BeginCreation(); // 现在游标在刚建的尺子里: 范围是它, 24 等分
        t.RulerService.DraftKeyDown(RulerDraftKey.Digit, 1);
        t.RulerService.DraftKeyDown(RulerDraftKey.Digit, 2);
        Assert.IsFalse(t.RulerService.CommitCreation());
        Assert.AreEqual("这里已经有一把同样的尺子", t.RulerService.LastNotice);
        Assert.IsTrue(t.IsCreatingRuler);
        // 撤销掉把手所在的尺子: 退出创建状态
        s.History.Undo();
        Assert.IsFalse(t.IsCreatingRuler);
    }

    // ================= 显示尺 =================

    [TestMethod]
    public void DisplayRuler_ClickInLaneToggles_PersistedAsViewState_ChangesGridAndSnapping()
    {
        var (s, t) = Create();
        t.RulerService.MakeTuplet(1, 2, TupletMode.PerPulse, 3); // 第 2 小节三连音
        var tri = Derived(s);
        int undo = s.History.UndoCount;
        var path = Path.Combine(Path.GetTempPath(), $"axphi-dr-{Guid.NewGuid():N}.axp");
        s.Save(path);
        Assert.IsFalse(s.IsDirty);

        // 默认: 三连音尺是第 2 小节的显示尺 —— 母尺的线被代替, 吸附只到三连音
        Assert.IsTrue(t.BeatGrid().Where(g => g.X > 205 && g.X < 395).All(g => g.Covered));
        Assert.IsFalse(t.BeatGrid().Where(g => g.X > 405 && g.X < 595).Any(g => g.Covered));
        Assert.HasCount(1, t.DerivedRulerViews());
        Assert.AreEqual(new TimeRef(tri.Id, 1), t.Snapper.Snap(2000 + 125 + 20, s.Chart.Rulers, t.PxPerMs), "1/4 拍被盖住, 吸到 1/3 拍");

        // 单击母尺那一排: 只是选中母尺, 不改显示尺
        Assert.IsFalse(t.RulerLanePointerPressed(300, RowY(TimelineViewModel.RulerLaneMotherRow)));
        Assert.AreEqual(RulerId.Beat, t.Selection.Ruler);
        Assert.IsFalse(t.Grid.IsDisplayRulerChosen(RulerId.Beat));
        // 单击母尺左端的 "1/4": 母尺设为显示尺 (盖过三连音尺)
        var (m0, m1) = t.MotherLabelSpan();
        Assert.AreEqual(RulerBarZone.Label, t.HitTestRulerLane((m0 + m1) / 2, RowY(TimelineViewModel.RulerLaneMotherRow))!.Value.Zone);
        Assert.IsFalse(t.RulerLanePointerPressed((m0 + m1) / 2, RowY(TimelineViewModel.RulerLaneMotherRow)));
        Assert.IsTrue(t.Grid.IsDisplayRulerChosen(RulerId.Beat));
        CollectionAssert.AreEqual(new[] { "B0" }, GetChosen(s));
        Assert.IsTrue(t.RulerLaneMotherView().IsChosen);
        Assert.IsFalse(t.BeatGrid().Any(g => g.Covered));
        Assert.IsEmpty(t.DerivedRulerViews());
        Assert.AreEqual(TimeRef.Beat(4.25), t.Snapper.Snap(2000 + 125 + 20, s.Chart.Rulers, t.PxPerMs));
        Assert.AreEqual(undo, s.History.UndoCount, "不进撤销栈");
        Assert.IsTrue(s.IsDirty, "要保存");

        // 再单击三连音尺左边的等分数: 它也是显示尺 (可以有多把), 它的范围里用它
        var (l0, l1) = TimelineViewModel.RulerLabelSpan(t.RulerLaneBars().Single());
        Assert.IsLessThan(200, l1, "数字在左脚左边");
        t.RulerLanePointerPressed((l0 + l1) / 2, RowY(0));
        Assert.IsTrue(t.Grid.IsDisplayRulerChosen(tri.Id));
        Assert.AreEqual(tri.Id, t.Grid.DisplayRulers.At(2600));
        Assert.IsTrue(t.RulerLaneBars().Single().IsChosen);
        // 右键菜单里也能取消
        var menu = t.RulerLaneContextActions(300, RowY(0));
        menu.First(a => a.Header == "取消显示尺").Execute!();
        Assert.IsFalse(t.Grid.IsDisplayRulerChosen(tri.Id));

        // 存进工程, 再打开还在
        try
        {
            s.Save(path);
            var s2 = new DocumentSession();
            var t2 = Fakes.CreateTimeline(s2);
            s2.Open(path);
            Assert.IsTrue(t2.Grid.IsDisplayRulerChosen(RulerId.Beat));
            Assert.IsFalse(t2.Grid.IsDisplayRulerChosen(tri.Id));
            Assert.AreEqual(RulerId.Beat, t2.Grid.DisplayRulers.At(2600));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string[] GetChosen(DocumentSession s) => s.Metadata.DisplayRulers?.ToArray() ?? [];

    [TestMethod]
    public void Place_UsesChosenDisplayRuler_ForEverythingThatLands()
    {
        var (s, t) = Create();
        t.RulerService.MakeTuplet(1, 2, TupletMode.PerPulse, 3);
        var tri = Derived(s);
        Assert.AreEqual(new TimeRef(tri.Id, 1), t.Snapper.Place(2000 + 150, s.Chart.Rulers));
        t.Grid.SetDisplayRulerChosen(RulerId.Beat, true);
        Assert.AreEqual(TimeRef.Beat(4.3125), t.Snapper.Place(2000 + 150, s.Chart.Rulers), "三连音尺被盖住: 落到母尺的最小单位上");
        // 游标停的位置也一样
        Assert.AreEqual(s.Chart.Rulers.ToMs(TimeRef.Beat(4.3125)), t.Grid.QuantizeTime(2150), 1e-6);
    }

    [TestMethod]
    public void StepTick_FollowsDisplayRulerTicks_AndCrossesFreezes()
    {
        var (s, t) = Create();
        t.RulerService.MakeTuplet(1, 2, TupletMode.PerPulse, 3); // 第 2 小节 (2000~4000ms) 三连音
        t.Playhead.Ms = 2000;
        t.Grid.StepTick(1);
        Assert.AreEqual(2000 + 500.0 / 3, t.Playhead.Ms, 1e-6, "三连音尺的范围里按它的刻度走");
        t.Grid.StepTick(-2);
        Assert.AreEqual(1875, t.Playhead.Ms, 1e-6, "退出范围后按母尺的 1/4 拍");

        // 冻结 (BPM=0) 里: 往后一格走出冻结
        var (s2, t2) = Create();
        s2.Chart.Tempo.AddKeyframe(new TempoKeyframe(TimeRef.Beat(2), 0));
        s2.Chart.Tempo.AddKeyframe(new TempoKeyframe(TimeRef.Ms(2000), 120));
        t2.Playhead.Ms = 1500;
        t2.Grid.StepTick(1);
        Assert.AreEqual(2125, t2.Playhead.Ms, 1e-6);
    }

    // ================= 尺子道 =================

    [TestMethod]
    public void Packing_ChildrenHangUnderParents_HighestFreeRow()
    {
        // A [0,10]; B [2,4] 挂在 A 下面; C [5,8] 和 A 重叠; E [12,14] 挂在 A 下面 (第 0 排空着也不上去)
        var rows = RulerLanePacking.Pack([(0, 10), (2, 4), (5, 8), (12, 14)], [[], [0], [], [0]]);
        CollectionAssert.AreEqual(new[] { 0, 1, 1, 1 }, rows);
        // 孙子在儿子下面
        CollectionAssert.AreEqual(new[] { 0, 1, 2 }, RulerLanePacking.Pack([(0, 10), (2, 8), (3, 4)], [[], [0], [1]]));
    }

    [TestMethod]
    public void Lane_MotherOnTop_HangingFeetPointToTheirRuler()
    {
        var (s, t) = Create();
        Assert.AreEqual("1/4", t.RulerLaneMotherView().Label, "母尺左端只写短名字");
        Assert.IsGreaterThan(TimelineViewModel.RulerLaneRowTop(TimelineViewModel.RulerLaneMotherRow), TimelineViewModel.RulerLaneRowTop(0));
        t.RulerService.MakeTuplet(1, 2, TupletMode.PerPulse, 3); // P: 第 4~8 拍
        t.RulerService.MakeTuplet(1, 3, TupletMode.PerBar, 5);   // Q: 第 4~12 拍 (长的在上面: 第 0 排; P 和它重叠, 第 1 排)
        var rulers = s.Chart.Rulers.Rulers.Where(r => !r.IsRoot).ToList();
        var p = rulers.Single(r => r.Segments == 12);
        var q = rulers.Single(r => r.Segments == 10);
        Assert.AreEqual(1, t.RulerLaneBars().Single(b => b.Ruler.Id == p.Id).Row);
        // P 的两端在母尺上, 而它在第 1 排: 两只脚都悬空, 指到母尺
        var feet = t.RulerLaneFeet();
        CollectionAssert.AreEquivalent(new[] { (p.Id, true, -1), (p.Id, false, -1) }, feet.Select(f => (f.Ruler, f.IsStart, f.TargetRow)).ToArray());

        // R: 从 P 的第 3 格 (第 5 拍) 到 Q 的第 7 格 (第 9.6 拍): 挂在 P、Q 下面 (第 2 排)
        var r = new Ruler { Id = s.Chart.Rulers.NextFreeId(), Start = new TimeRef(p.Id, 3), End = new TimeRef(q.Id, 7), DivisionsPerBeat = 4 };
        s.Execute(new AddRulersCommand(s.Chart.Rulers, [r], "x"));
        Assert.AreEqual(2, t.RulerLaneBars().Single(b => b.Ruler.Id == r.Id).Row);
        var foot = t.RulerLaneFeet().Single(f => f.Ruler == r.Id);
        Assert.IsFalse(foot.IsStart, "起点在 P (第 1 排, 正上方) 上; 终点在 Q (第 0 排) 上, 不在正上方: 悬空");
        Assert.AreEqual(0, foot.TargetRow);
        Assert.AreEqual(q.Id, foot.Target);
        Assert.AreEqual(7, foot.TargetLocal);
        Assert.AreEqual(480, foot.X, 1e-6);
    }
}
