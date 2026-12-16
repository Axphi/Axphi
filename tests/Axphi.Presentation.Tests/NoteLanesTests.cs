using Axphi.Core.Editing;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>时间线 note 行的分道: 纯函数 <see cref="NoteLanes"/>, 以及 note 行上的绘制数据、命中、拖动冻结、Alt+单击轮流选中。</summary>
[TestClass]
public sealed class NoteLanesTests
{
    private static LaneInterval Tap(double t, long order = 0) => new(t, t, order);
    private static LaneInterval Hold(double a, double b, long order = 0) => new(a, b, order);

    private static (int Lane, int Count)[] Layout(params LaneInterval[] items) =>
        NoteLanes.Layout(items).Select(s => (s.Lane, s.Count)).ToArray();

    [TestMethod]
    public void NonOverlapping_KeepFullRow()
    {
        CollectionAssert.AreEqual(new[] { (0, 1), (0, 1), (0, 1) }, Layout(Tap(0), Hold(10, 20), Tap(30)));
        Assert.IsEmpty(NoteLanes.Layout([]));
    }

    [TestMethod]
    public void SameTimeTaps_Overlap_OrderBreaksTies()
    {
        // 输入顺序无关: 同一时刻按 Order 排
        CollectionAssert.AreEqual(new[] { (1, 3), (0, 3), (2, 3) }, Layout(Tap(5, 1), Tap(5, 0), Tap(5, 2)));
        // 前后的 note 不受影响
        CollectionAssert.AreEqual(new[] { (0, 1), (0, 2), (1, 2), (0, 1) }, Layout(Tap(0, 0), Tap(5, 1), Tap(5, 2), Tap(9, 3)));
    }

    [TestMethod]
    public void HoldEndTouchingNextHit_Overlaps()
    {
        CollectionAssert.AreEqual(new[] { (0, 2), (1, 2) }, Layout(Hold(0, 10), Tap(10, 1)));
        CollectionAssert.AreEqual(new[] { (0, 1), (0, 1) }, Layout(Hold(0, 10), Tap(10.001, 1)));
    }

    [TestMethod]
    public void TransitiveCluster_LaneCountIsMaxSimultaneous_LowestFreeLane()
    {
        // A [0,10] B [5,15] C [12,20]: 一簇, 但同时最多 2 个; C 放回 A 空出来的第 0 道
        CollectionAssert.AreEqual(new[] { (0, 2), (1, 2), (0, 2) }, Layout(Hold(0, 10, 0), Hold(5, 15, 1), Hold(12, 20, 2)));
        // 三个 Hold 同时存在; 之后的 Tap 放进最低的空闲道 (第 0 道的长 Hold 还没完, 第 1 道空了)
        CollectionAssert.AreEqual(new[] { (0, 3), (1, 3), (2, 3), (1, 3), (0, 1) },
            Layout(Hold(0, 100, 0), Hold(10, 50, 1), Hold(20, 60, 2), Tap(70, 3), Tap(200, 4)));
    }

    [TestMethod]
    public void EditingLaterNote_NeverMovesEarlierOnes()
    {
        var before = Layout(Hold(0, 100, 0), Hold(10, 50, 1), Tap(30, 2), Tap(60, 3));
        // 把最后一个 note 挪到更早 (仍在前面几个之后开始) 或改长: 前面的道不变
        var after = Layout(Hold(0, 100, 0), Hold(10, 50, 1), Tap(30, 2), Hold(35, 90, 3));
        for (int i = 0; i < 3; i++) Assert.AreEqual(before[i].Lane, after[i].Lane);
    }

    [TestMethod]
    public void Band_SplitsRowHeight_FullRowWhenSingle()
    {
        Assert.AreEqual((0.0, 22.0), NoteLanes.Band(22, 0, 1));
        var (o0, h0) = NoteLanes.Band(22, 0, 3);
        var (o2, h2) = NoteLanes.Band(22, 2, 3);
        Assert.AreEqual(NoteLanes.LanePadding, o0, 1e-9);
        Assert.AreEqual((22 - 2 * NoteLanes.LanePadding) / 3, h0, 1e-9);
        Assert.AreEqual(22 - NoteLanes.LanePadding, o2 + h2, 1e-9);
    }

    // ================= note 行 =================

    // 120 BPM: 1 拍 = 500ms; 默认缩放 0.1 px/ms => 1 拍 = 50px
    private static (DocumentSession S, TimelineViewModel T, JudgeLine Line) Create()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        t.SetViewport(1000, 400);
        t.ScrollTo(ms: 0, y: 0);
        var line = s.Chart.Lines[0];
        t.ExpandLine(line);
        return (s, t, line);
    }

    private static NoteRow Row(TimelineViewModel t) => t.Rows.OfType<NoteRow>().Single();

    /// <summary>note 所在道的中线 (视图 y)。</summary>
    private static double LaneY(TimelineViewModel t, Note note)
    {
        var row = Row(t);
        var s = t.NoteSpansOf(row.Line).Single(x => ReferenceEquals(x.Note, note));
        var (off, h) = TimelineViewModel.NoteBand(row, s);
        return row.Top + off + h / 2 - t.ScrollY;
    }

    private static NoteSpan SpanOf(TimelineViewModel t, Note note) =>
        t.NoteSpansOf(Row(t).Line).Single(x => ReferenceEquals(x.Note, note));

    [TestMethod]
    public void NoteRow_OverlapsGetLanes_HitTestPicksLane_RowHeightFixed()
    {
        var (s, t, line) = Create();
        var h1 = new Note(NoteKind.Hold, TimeRef.Beat(2)) { HoldEnd = TimeRef.Beat(6) };  // x 100 .. 300
        var h2 = new Note(NoteKind.Hold, TimeRef.Beat(3)) { HoldEnd = TimeRef.Beat(5) };  // x 150 .. 250
        var a = new Note(NoteKind.Tap, TimeRef.Beat(8));                                 // x 400
        var b = new Note(NoteKind.Tap, TimeRef.Beat(8));
        var c = new Note(NoteKind.Tap, TimeRef.Beat(10));                                // x 500, 单独
        s.Execute(new AddNotesCommand([(line, h1), (line, h2), (line, a), (line, b), (line, c)]));

        Assert.AreEqual(TimelineViewModel.RowHeight, Row(t).Height, 1e-9);
        Assert.AreEqual((0, 2), (SpanOf(t, h1).Lane, SpanOf(t, h1).LaneCount));
        Assert.AreEqual((1, 2), (SpanOf(t, h2).Lane, SpanOf(t, h2).LaneCount));
        Assert.AreEqual((0, 2), (SpanOf(t, a).Lane, SpanOf(t, a).LaneCount));
        Assert.AreEqual((1, 2), (SpanOf(t, b).Lane, SpanOf(t, b).LaneCount));
        Assert.AreEqual((0, 1), (SpanOf(t, c).Lane, SpanOf(t, c).LaneCount));

        // 同一 x 上两道: 点哪道选哪个
        Assert.AreEqual(new NoteHit(line, a, false), t.HitTestNote(400, LaneY(t, a)));
        Assert.AreEqual(new NoteHit(line, b, false), t.HitTestNote(400, LaneY(t, b)));
        Assert.AreEqual(new NoteHit(line, h2, true), t.HitTestNote(250, LaneY(t, h2)));
        Assert.IsNull(t.HitTestNote(250, LaneY(t, h1)), "第 0 道在 250 处只有 Hold 的身体");
        double rowCy = Row(t).Top + Row(t).Height / 2 - t.ScrollY;
        Assert.AreEqual(new NoteHit(line, c, false), t.HitTestNote(500, rowCy - 8), "不重叠的 note 占满整行");

        // 单击第 1 道
        t.GraphPointerPressed(400, LaneY(t, b), InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerReleased(400, LaneY(t, b), InputModifiers.None);
        CollectionAssert.AreEquivalent(new[] { b }, t.Notes.Items.ToArray());

        // 框选只碰到第 0 道: 只选第 0 道的
        double y0 = LaneY(t, a);
        t.GraphPointerPressed(380, y0 - 1, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(420, y0 + 1, InputModifiers.None);
        t.GraphPointerReleased(420, y0 + 1, InputModifiers.None);
        CollectionAssert.AreEquivalent(new[] { a }, t.Notes.Items.ToArray());
    }

    [TestMethod]
    public void Stack_CountAndAltClickCycles()
    {
        var (s, t, line) = Create();
        var h = new Note(NoteKind.Hold, TimeRef.Beat(2)) { HoldEnd = TimeRef.Beat(6) };   // x 100 .. 300
        var a = new Note(NoteKind.Tap, TimeRef.Beat(4));                                 // x 200
        var b = new Note(NoteKind.Tap, TimeRef.Beat(4));
        s.Execute(new AddNotesCommand([(line, h), (line, a), (line, b)]));
        double y = Row(t).Top + 3 - t.ScrollY;

        CollectionAssert.AreEqual(new[] { h, a, b }, t.NotesStackedAt(200, y).ToArray());
        Assert.HasCount(1, t.NotesStackedAt(150, y), "Hold 身体上只有它自己");
        Assert.IsEmpty(t.NotesStackedAt(600, y));

        void AltClick()
        {
            t.GraphPointerPressed(200, y, InputModifiers.Alt, PointerButton.Left, 1);
            t.GraphPointerReleased(200, y, InputModifiers.Alt);
        }
        AltClick();
        CollectionAssert.AreEquivalent(new[] { h }, t.Notes.Items.ToArray());
        AltClick();
        CollectionAssert.AreEquivalent(new[] { a }, t.Notes.Items.ToArray());
        AltClick();
        CollectionAssert.AreEquivalent(new[] { b }, t.Notes.Items.ToArray());
        AltClick();
        CollectionAssert.AreEquivalent(new[] { h }, t.Notes.Items.ToArray());
        Assert.AreEqual(TimeRef.Beat(4), a.HitTime, "Alt+单击不会拖动");
    }

    [TestMethod]
    public void DraggingNote_FreezesLanes_RecomputedAfterReleaseAndCancel()
    {
        var (s, t, line) = Create();
        var a = new Note(NoteKind.Tap, TimeRef.Beat(4));   // x 200
        var b = new Note(NoteKind.Tap, TimeRef.Beat(4));
        var c = new Note(NoteKind.Tap, TimeRef.Beat(8));   // x 400
        s.Execute(new AddNotesCommand([(line, a), (line, b), (line, c)]));
        Assert.AreEqual((1, 2), (SpanOf(t, b).Lane, SpanOf(t, b).LaneCount));

        // 拖 b (第 1 道) 到 c 上: 拖动中谁都不换道
        double y = LaneY(t, b);
        t.GraphPointerPressed(200, y, InputModifiers.None, PointerButton.Left, 1);
        for (double x = 203; x <= 400; x += 3) t.GraphPointerMoved(x, y, InputModifiers.None);
        t.GraphPointerMoved(400, y, InputModifiers.None);
        Assert.AreEqual(TimeRef.Beat(8), b.HitTime);
        Assert.AreEqual((0, 2), (SpanOf(t, a).Lane, SpanOf(t, a).LaneCount));
        Assert.AreEqual((1, 2), (SpanOf(t, b).Lane, SpanOf(t, b).LaneCount));
        Assert.AreEqual((0, 1), (SpanOf(t, c).Lane, SpanOf(t, c).LaneCount));

        // 取消: 回到原处, 重新分道 (同原来)
        t.CancelInteraction();
        Assert.AreEqual(TimeRef.Beat(4), b.HitTime);
        Assert.AreEqual((1, 2), (SpanOf(t, b).Lane, SpanOf(t, b).LaneCount));

        // 再拖一次并松开: 重新分道 (a 独占一行, b 和 c 叠在第 8 拍; 同一时刻按判定线里的先后, b 在上面)
        t.GraphPointerPressed(200, y, InputModifiers.None, PointerButton.Left, 1);
        for (double x = 203; x <= 400; x += 3) t.GraphPointerMoved(x, y, InputModifiers.None);
        t.GraphPointerMoved(400, y, InputModifiers.None);
        t.GraphPointerReleased(400, y, InputModifiers.None);
        Assert.AreEqual(TimeRef.Beat(8), b.HitTime);
        Assert.AreEqual((0, 1), (SpanOf(t, a).Lane, SpanOf(t, a).LaneCount));
        Assert.AreEqual((0, 2), (SpanOf(t, b).Lane, SpanOf(t, b).LaneCount));
        Assert.AreEqual((1, 2), (SpanOf(t, c).Lane, SpanOf(t, c).LaneCount));
    }

    [TestMethod]
    public void FirstNoteReaching_IncludesHoldsStartingOffscreen()
    {
        var (s, t, line) = Create();
        var h = new Note(NoteKind.Hold, TimeRef.Beat(0)) { HoldEnd = TimeRef.Beat(40) }; // 0 .. 20000ms
        var taps = Enumerable.Range(1, 30).Select(i => new Note(NoteKind.Tap, TimeRef.Beat(i))).ToList();
        s.Execute(new AddNotesCommand([(line, h), .. taps.Select(n => (line, n))]));
        Assert.AreEqual(0, t.FirstNoteReaching(line, 10_000), "长 Hold 从左边看不见的地方开始, 也要画");

        var spans = t.NoteSpansOf(line);
        Assert.AreEqual(2, spans.Max(x => x.LaneCount));
        Assert.IsTrue(spans.Where(x => !ReferenceEquals(x.Note, h)).All(x => x.Lane == 1));
    }
}
