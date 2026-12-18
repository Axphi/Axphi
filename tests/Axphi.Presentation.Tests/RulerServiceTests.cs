using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Input;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>
/// 尺子服务 (<see cref="RulerService"/>): 尺子道排法的缓存、删除选中的尺子、创建尺子状态的通知,
/// 以及它和时间线手势的配合 (拖动把手时确定 / 取消创建、拖动端点时不重排)。
/// 视口 1000 宽, 0.1 px/ms, 120 BPM: 1 拍 = 50px, 4/4 一小节 = 200px。
/// </summary>
[TestClass]
public sealed class RulerServiceTests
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

    [TestMethod]
    public void Layout_IsCachedUntilRulersChange()
    {
        var (s, t) = Create();
        var rulers = t.RulerService;
        var empty = rulers.Layout;
        Assert.AreSame(empty, rulers.Layout);
        Assert.AreEqual(0, empty.RowCount);

        rulers.MakeTuplet(1, 3, TupletMode.PerPulse, 3);
        var one = rulers.Layout;
        Assert.AreNotSame(empty, one);
        Assert.AreEqual(1, one.RowCount);
        Assert.AreSame(one, rulers.Layout);

        s.History.Undo();
        Assert.AreEqual(0, rulers.Layout.RowCount);
    }

    [TestMethod]
    public void LaneDrag_KeepsLayoutUntilRelease()
    {
        var (s, t) = Create();
        t.RulerService.MakeTuplet(1, 2, TupletMode.PerPulse, 3); // x 200~400
        var before = t.RulerService.Layout;
        Assert.IsTrue(t.RulerLanePointerPressed(399, RowY(0)));
        // 拖动期间加了一把会和它重叠的尺子: 尺子道不重排 (新尺子不在拖动开始时的排法里)
        t.RulerService.MakeTuplet(1, 2, TupletMode.PerBar, 5);
        Assert.AreEqual(1, t.DerivedRulerCount);
        Assert.HasCount(1, t.RulerLaneBars());
        t.RulerLanePointerReleased();
        Assert.AreEqual(2, t.DerivedRulerCount);
        Assert.AreNotSame(before, t.RulerService.Layout);
    }

    [TestMethod]
    public void DeleteSelected_ExplainsWhyNot_AndClearsSelection()
    {
        var (s, t) = Create();
        var rulers = t.RulerService;
        t.Selection.SelectRuler(RulerId.Beat);
        Assert.IsFalse(rulers.DeleteSelected());
        Assert.AreEqual("母尺不能删除", rulers.LastNotice);

        rulers.MakeTuplet(1, 2, TupletMode.PerPulse, 3);
        var r = s.Chart.Rulers.Rulers.Single(x => !x.IsRoot);
        // 另一把尺子挂在它上面: 先确认
        var child = new Ruler { Id = s.Chart.Rulers.NextFreeId(), Start = new TimeRef(r.Id, 0), End = new TimeRef(r.Id, 6), DivisionsPerBeat = 2 };
        s.Chart.Rulers.Add(child);
        t.Selection.SelectRuler(r.Id);
        Assert.IsFalse(rulers.DeleteSelected());
        Assert.IsTrue(s.Chart.Rulers.Contains(r.Id));
        Assert.HasCount(2, rulers.PendingDelete!.Rulers);
        Assert.AreEqual(r.Id, t.Selection.Ruler, "等着确认时保持选中");

        Assert.IsTrue(rulers.DeleteSelected(), "再按一次: 确认");
        Assert.IsFalse(s.Chart.Rulers.Contains(r.Id));
        Assert.IsFalse(s.Chart.Rulers.Contains(child.Id));
        Assert.IsNull(t.Selection.Ruler);
        Assert.IsNull(rulers.PendingDelete);
        Assert.AreEqual("删除尺子", s.History.UndoDescription);
    }

    [TestMethod]
    public void Creation_NotifiesTimelineProperties()
    {
        var (_, t) = Create();
        var changed = new List<string?>();
        t.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        int creating = 0;
        t.RulerService.CreatingChanged += (_, _) => creating++;
        t.Playhead.Ms = 2600;

        Assert.IsTrue(t.RulerService.BeginCreation());
        Assert.AreEqual(1, creating);
        CollectionAssert.Contains(changed, nameof(TimelineViewModel.IsCreatingRuler));
        CollectionAssert.Contains(changed, nameof(TimelineViewModel.CreateRulerButtonText));
        Assert.IsTrue(t.IsCreatingRuler);
        Assert.IsTrue(t.RulerService.BeginCreation(), "已经在创建: 不重复进入");
        Assert.AreEqual(1, creating);

        Assert.IsTrue(t.RulerService.DraftKeyDown(RulerDraftKey.Digit, 7));
        Assert.AreEqual(7, t.RulerService.Draft!.Divisions);
        Assert.AreEqual(1, creating, "改等分数不算进入 / 退出");

        t.RulerService.CancelCreation();
        Assert.AreEqual(2, creating);
        Assert.IsFalse(t.IsCreatingRuler);
        Assert.IsFalse(t.RulerService.DraftKeyDown(RulerDraftKey.Digit, 7), "不在创建尺子状态: 按键交给别人");
    }

    [TestMethod]
    public void CommitWhileDraggingHandle_EndsTheGesture()
    {
        var (s, t) = Create();
        t.Playhead.Ms = 2600;
        t.RulerService.BeginCreation(); // 第 4~8 拍 (x 200~400)
        t.RulerPointerPressed(400, InputModifiers.None);
        Assert.AreEqual(1, t.RulerService.DraggingHandle);
        t.RulerPointerMoved(600, InputModifiers.None);
        Assert.AreEqual(TimeRef.Beat(12), t.RulerService.Draft!.End);

        Assert.IsTrue(t.RulerService.DraftKeyDown(RulerDraftKey.Enter));
        Assert.IsFalse(t.IsCreatingRuler);
        Assert.AreEqual(-1, t.RulerService.DraggingHandle);
        Assert.AreEqual(TimeRef.Beat(12), s.Chart.Rulers.Rulers.Last().End, "确定的是拖到的位置");
        // 手势已经结束: 再移动指针不动游标、不改什么
        double playhead = t.Playhead.Ms;
        t.RulerPointerMoved(800, InputModifiers.None);
        Assert.AreEqual(playhead, t.Playhead.Ms);
    }

    [TestMethod]
    public void CancelWhileDraggingHandle_RestoresAndEndsTheGesture()
    {
        var (_, t) = Create();
        t.Playhead.Ms = 2600;
        t.RulerService.BeginCreation();
        t.RulerPointerPressed(200, InputModifiers.None);
        Assert.AreEqual(0, t.RulerService.DraggingHandle);
        t.RulerPointerMoved(100, InputModifiers.None);
        t.RulerService.CancelCreation();
        Assert.IsNull(t.RulerService.Draft);
        Assert.AreEqual(-1, t.RulerService.DraggingHandle);
        double playhead = t.Playhead.Ms;
        t.RulerPointerMoved(800, InputModifiers.None);
        Assert.AreEqual(playhead, t.Playhead.Ms);
    }

    [TestMethod]
    public void NewDocument_CancelsCreation()
    {
        var (s, t) = Create();
        t.Playhead.Ms = 2600;
        t.RulerService.BeginCreation();
        s.New();
        Assert.IsFalse(t.RulerService.IsCreating);
        Assert.IsFalse(t.IsCreatingRuler);
    }
}
