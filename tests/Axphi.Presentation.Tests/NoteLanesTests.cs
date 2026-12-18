using Axphi.Core.Editing;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Input;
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
    public void Stack_IsTheClusterUnderPointer_AltClickCycles()
    {
        var (s, t, line) = Create();
        var a = new Note(NoteKind.Tap, TimeRef.Beat(4));     // x 200
        var b = new Note(NoteKind.Tap, TimeRef.Beat(4.1));   // x 205: 菱形和 a 叠在一起
        var c = new Note(NoteKind.Tap, TimeRef.Beat(4.2));   // x 210: 离 a 不到一个菱形宽 (11px)
        var d = new Note(NoteKind.Tap, TimeRef.Beat(4.25));  // x 212.5: 离 a 超过一个菱形宽, 开下一簇
        s.Execute(new AddNotesCommand([(line, a), (line, b), (line, c), (line, d)]));
        double y = Row(t).Top + 11 - t.ScrollY;

        CollectionAssert.AreEqual(new[] { a, b, c }, t.NotesStackedAt(200, y).ToArray());
        CollectionAssert.AreEqual(new[] { d }, t.NotesStackedAt(215, y).ToArray());
        Assert.IsEmpty(t.NotesStackedAt(600, y));
        // 簇画在最早的 note 处: 命中的是画在最上面的 (排在最后的)
        Assert.AreEqual(new NoteHit(line, c, false), t.HitTestNote(200, y));

        void AltClick()
        {
            t.GraphPointerPressed(200, y, InputModifiers.Alt, PointerButton.Left, 1);
            t.GraphPointerReleased(200, y, InputModifiers.Alt);
        }
        AltClick();
        CollectionAssert.AreEquivalent(new[] { a }, t.Notes.Items.ToArray());
        Assert.AreEqual(new NoteHit(line, a, false), t.HitTestNote(200, y), "选中的画在最上面, 也优先命中");
        AltClick();
        CollectionAssert.AreEquivalent(new[] { b }, t.Notes.Items.ToArray());
        AltClick();
        CollectionAssert.AreEquivalent(new[] { c }, t.Notes.Items.ToArray());
        AltClick();
        CollectionAssert.AreEquivalent(new[] { a }, t.Notes.Items.ToArray());
        Assert.AreEqual(TimeRef.Beat(4), a.HitTime, "Alt+单击不会拖动");

        // 放大后不再叠在一起: 各是各的
        t.ZoomAt(10, 0);
        t.ScrollTo(ms: 1900);
        double xa = t.MsToX(2000), xb = t.MsToX(2050);
        CollectionAssert.AreEqual(new[] { a }, t.NotesStackedAt(xa, y).ToArray());
        CollectionAssert.AreEqual(new[] { b }, t.NotesStackedAt(xb, y).ToArray());
    }

    [TestMethod]
    public void Stack_OnlyWithinTheSameLane()
    {
        var (s, t, line) = Create();
        var h = new Note(NoteKind.Hold, TimeRef.Beat(2)) { HoldEnd = TimeRef.Beat(6) };   // x 100 .. 300, 第 0 道
        var a = new Note(NoteKind.Tap, TimeRef.Beat(4));                                 // x 200, 第 1 道
        var b = new Note(NoteKind.Tap, TimeRef.Beat(4));                                 // x 200, 第 2 道
        s.Execute(new AddNotesCommand([(line, h), (line, a), (line, b)]));
        // 分了道就不叠在一起: Hold 的身体上没有簇, 每道的 note 各自一簇
        Assert.IsEmpty(t.NotesStackedAt(200, LaneY(t, h)));
        CollectionAssert.AreEqual(new[] { a }, t.NotesStackedAt(200, LaneY(t, a)).ToArray());
        CollectionAssert.AreEqual(new[] { b }, t.NotesStackedAt(200, LaneY(t, b)).ToArray());
        Assert.IsTrue(t.NoteClustersOf(Row(t)).All(c => c.Count == 1));
    }

    [TestMethod]
    public void Clusters_LabelCountEqualsHoverCount()
    {
        var (s, t, line) = Create();
        AddStack(s, line, 8, 5);                     // 收起的 5 个 (x 400)
        AddStack(s, line, 8.1, 1);                   // x 405: 叠进同一簇
        AddStack(s, line, 12, 2);                    // x 600: 分两道
        var row = Row(t);
        foreach (var c in t.NoteClustersOf(row))
        {
            double y = row.Top + c.BandOffset + c.BandHeight / 2 - t.ScrollY;
            Assert.HasCount(c.Count, t.NotesStackedAt(t.MsToX(c.AnchorMs), y), $"{c.AnchorMs}ms 的簇");
        }
        var big = t.NoteClustersOf(row).Single(c => c.AnchorMs == 4000);
        Assert.AreEqual(6, big.Count);
        Assert.AreEqual(1.0, big.Scale);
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

    // ================= 行高、收起 =================

    [TestMethod]
    public void Band_CappedAtDefaultNoteSize_CentredInTallRow_CollapsesBelowThreshold()
    {
        // 行再高, 每道也只到 MaxLaneHeight, 整簇居中
        var (o0, h0) = NoteLanes.Band(200, 0, 2);
        var (o1, h1) = NoteLanes.Band(200, 1, 2);
        Assert.AreEqual(NoteLanes.MaxLaneHeight, h0, 1e-9);
        Assert.AreEqual(o0 + h0, o1, 1e-9);
        Assert.AreEqual(200 - (o1 + h1), o0, 1e-9, "居中");

        // 默认行高: 3 道还够, 4 道收起 (整行)
        Assert.IsFalse(NoteLanes.IsCollapsed(TimelineViewModel.RowHeight, 3));
        Assert.IsTrue(NoteLanes.IsCollapsed(TimelineViewModel.RowHeight, 4));
        Assert.AreEqual((0.0, 22.0), NoteLanes.Band(22, 2, 4));
        Assert.IsFalse(NoteLanes.IsCollapsed(NoteLanes.RowHeightForLanes(4), 4));
        Assert.IsTrue(NoteLanes.IsCollapsed(NoteLanes.RowHeightForLanes(4) - 1, 4));
        Assert.IsFalse(NoteLanes.IsCollapsed(1, 1), "单个 note 不会收起");
    }

    private static Note[] AddStack(DocumentSession s, JudgeLine line, double beat, int count)
    {
        var notes = Enumerable.Range(0, count).Select(_ => new Note(NoteKind.Tap, TimeRef.Beat(beat))).ToArray();
        s.Execute(new AddNotesCommand(notes.Select(n => (line, n)).ToList()));
        return notes;
    }

    [TestMethod]
    public void NoteRowHeight_DragEdge_LiveRelayout_PerLine_StoredInMetadata_NotUndoable()
    {
        var (s, t, line) = Create();
        var stack = AddStack(s, line, 8, 4); // x 400
        var row = Row(t);
        Assert.AreEqual(TimelineViewModel.RowHeight, row.Height, 1e-9);
        Assert.IsTrue(TimelineViewModel.IsCollapsed(row, SpanOf(t, stack[0])), "默认行高下 4 个叠在一起: 收起");

        // 轨道头上拖下边缘
        double edge = row.Bottom - t.ScrollY - 1;
        Assert.AreSame(row, t.HitTestNoteRowEdge(edge));
        Assert.IsNull(t.HitTestNoteRowEdge(row.Top - t.ScrollY + 10));
        bool undoable = s.History.CanUndo;
        t.HeaderPointerPressed(50, edge, InputModifiers.None, PointerButton.Left, 1);
        t.HeaderPointerMoved(50, edge + 10, InputModifiers.None);
        Assert.AreEqual(32, Row(t).Height, 1e-9, "拖动中实时改变");
        Assert.AreEqual(line, t.ResizingNoteRowLine);
        t.HeaderPointerMoved(50, edge + 30, InputModifiers.None);
        t.HeaderPointerReleased(50, edge + 30, InputModifiers.None);
        Assert.AreEqual(52, Row(t).Height, 1e-9);
        Assert.IsNull(t.ResizingNoteRowLine);
        Assert.IsFalse(TimelineViewModel.IsCollapsed(Row(t), SpanOf(t, stack[0])), "行够高了: 恢复分道");
        Assert.AreEqual(52, s.Metadata.NoteRowHeights![line.Id]);
        Assert.AreEqual(undoable, s.History.CanUndo, "界面状态, 不进撤销栈");
        Assert.AreEqual(Row(t).Bottom, t.ContentHeight, 1e-9, "后面的行 (滚动范围) 跟着变");

        // 不能比默认矮; 别的线不受影响
        t.HeaderPointerPressed(50, Row(t).Bottom - t.ScrollY - 1, InputModifiers.None, PointerButton.Left, 1);
        t.HeaderPointerMoved(50, Row(t).Bottom - t.ScrollY - 200, InputModifiers.None);
        Assert.AreEqual(TimelineViewModel.RowHeight, Row(t).Height, 1e-9);
        // Esc 取消: 回到拖动前
        t.CancelInteraction();
        Assert.AreEqual(52, Row(t).Height, 1e-9);
        var other = new JudgeLine();
        s.Execute(new AddLineCommand(s.Chart, other, s.Chart.Layout, s.Chart.Layout.Children.Count));
        Assert.AreEqual(TimelineViewModel.RowHeight, t.NoteRowHeightOf(other));

        // 关键帧区域里双击下边缘: 恢复默认 (不再记录)
        double gEdge = Row(t).Bottom - t.ScrollY - 1;
        t.GraphPointerPressed(700, gEdge, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerReleased(700, gEdge, InputModifiers.None);
        t.GraphPointerPressed(700, gEdge, InputModifiers.None, PointerButton.Left, 2);
        t.GraphPointerReleased(700, gEdge, InputModifiers.None);
        Assert.AreEqual(TimelineViewModel.RowHeight, Row(t).Height, 1e-9);
        Assert.IsNull(s.Metadata.NoteRowHeights);
    }

    [TestMethod]
    public void NoteRowHeight_ChangeMarksDirty_CancelDoesNot_UndoDoesNotClear()
    {
        var (s, t, line) = Create();
        AddStack(s, line, 8, 2);
        var dir = Path.Combine(Path.GetTempPath(), "axphi-pt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "x.axp");
            s.Save(path);
            Assert.IsFalse(s.IsDirty);

            // Esc 取消: 高度没变, 不算修改
            double edge = Row(t).Bottom - t.ScrollY - 1;
            t.HeaderPointerPressed(50, edge, InputModifiers.None, PointerButton.Left, 1);
            t.HeaderPointerMoved(50, edge + 20, InputModifiers.None);
            t.CancelInteraction();
            Assert.IsFalse(s.IsDirty);
            // 按下又原地松开: 不算修改
            t.HeaderPointerPressed(50, edge, InputModifiers.None, PointerButton.Left, 1);
            t.HeaderPointerReleased(50, edge, InputModifiers.None);
            Assert.IsFalse(s.IsDirty);

            // 拖动改了高度: 未保存
            t.HeaderPointerPressed(50, edge, InputModifiers.None, PointerButton.Left, 1);
            t.HeaderPointerMoved(50, edge + 20, InputModifiers.None);
            t.HeaderPointerReleased(50, edge + 20, InputModifiers.None);
            Assert.IsTrue(s.IsDirty);
            // 别的修改撤销回保存点: 行高的修改仍未保存
            s.Execute(new AddNotesCommand([(line, new Note(NoteKind.Tap, TimeRef.Beat(2)))]));
            s.History.Undo();
            Assert.IsTrue(s.IsDirty);

            s.Save(path);
            Assert.IsFalse(s.IsDirty);
            // 双击恢复默认: 也算修改
            double gEdge = Row(t).Bottom - t.ScrollY - 1;
            t.GraphPointerPressed(700, gEdge, InputModifiers.None, PointerButton.Left, 2);
            t.GraphPointerReleased(700, gEdge, InputModifiers.None);
            Assert.AreEqual(TimelineViewModel.RowHeight, Row(t).Height, 1e-9);
            Assert.IsTrue(s.IsDirty);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [TestMethod]
    public void CollapsedStack_FullRowHit_ClickCyclesThroughNotes_MarqueePicksAll()
    {
        var (s, t, line) = Create();
        var stack = AddStack(s, line, 8, 4); // x 400
        var row = Row(t);
        double top = row.Top - t.ScrollY;

        // 收起后整行都能点中; 画在最上面的是排在最后的
        Assert.AreEqual(new NoteHit(line, stack[3], false), t.HitTestNote(400, top + 3));
        Assert.AreEqual(new NoteHit(line, stack[3], false), t.HitTestNote(400, top + 18));

        void Click()
        {
            t.GraphPointerPressed(400, top + 11, InputModifiers.None, PointerButton.Left, 1);
            t.GraphPointerReleased(400, top + 11, InputModifiers.None);
        }
        Click();
        CollectionAssert.AreEquivalent(new[] { stack[3] }, t.Notes.Items.ToArray());
        // 再单击: 轮流选中下一个 (选中的画在最上面, 也优先命中)
        Click();
        CollectionAssert.AreEquivalent(new[] { stack[0] }, t.Notes.Items.ToArray());
        Assert.AreEqual(new NoteHit(line, stack[0], false), t.HitTestNote(400, top + 11));
        Click();
        CollectionAssert.AreEquivalent(new[] { stack[1] }, t.Notes.Items.ToArray());
        Assert.AreEqual(TimeRef.Beat(8), stack[1].HitTime, "单击不会拖动");

        // 框选碰到行的任何部分都选中整簇
        t.GraphPointerPressed(380, top + 1, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(420, top + 2, InputModifiers.None);
        t.GraphPointerReleased(420, top + 2, InputModifiers.None);
        CollectionAssert.AreEquivalent(stack, t.Notes.Items.ToArray());

        // 拉高之后分道: 每道各点各的
        t.SetNoteRowHeight(line, 60);
        foreach (var n in stack) Assert.AreEqual(new NoteHit(line, n, false), t.HitTestNote(400, LaneY(t, n)));
    }

    [TestMethod]
    public void NoteSpan_CarriesKind()
    {
        var (s, t, line) = Create();
        var d = new Note(NoteKind.Drag, TimeRef.Beat(1));
        var f = new Note(NoteKind.Flick, TimeRef.Beat(2));
        s.Execute(new AddNotesCommand([(line, d), (line, f)]));
        Assert.AreEqual(NoteKind.Drag, SpanOf(t, d).Kind);
        Assert.AreEqual(NoteKind.Flick, SpanOf(t, f).Kind);
    }
}
