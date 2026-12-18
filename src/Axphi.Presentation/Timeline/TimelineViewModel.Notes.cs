using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Presentation.Timeline;

/// <summary>
/// note 行上的一个 note (毫秒已换算好)。<see cref="Kind"/> 是打击时刻的种类 (决定颜色), <see cref="IsHold"/> 还要求有结尾。
/// 和别的 note 重叠时分道显示: 第 <see cref="Lane"/> 道, 共 <see cref="LaneCount"/> 道 (见 <see cref="NoteLanes"/>)。
/// </summary>
public readonly record struct NoteSpan(Note Note, double HitMs, double EndMs, bool IsHold, bool IsFake, NoteKind Kind = NoteKind.Tap,
    int Lane = 0, int LaneCount = 1);

/// <summary>note 行上命中的 note; <see cref="Tail"/> 表示命中的是 Hold 的尾巴 (拖动改长度)。</summary>
public readonly record struct NoteHit(JudgeLine Line, Note Note, bool Tail);

/// <summary>
/// 时间线的 note 行 (同旧版): 列出判定线上的所有 note。单击选中 (Shift 加选, Ctrl 切换), 拖动改打击时间 (选中的一起移动),
/// 拖 Hold 尾巴改长度; 按住 Shift 吸附 (同旧版; 打开"吸附"后反过来); 拖动合并为一步撤销。框选也能选 note。
/// 重叠的 note 分道显示 (见 <see cref="NoteLanes"/>); 拖动 note 期间每个 note 的道保持拖动开始时的样子, 松开后再重新分道。
/// 悬停在叠在一起的 note 上时显示个数, Alt+单击在它们之间轮流选中。
/// note 行的高度每条线单独设置 (拖动行的下边缘, 双击恢复默认), 存在工程的编辑器元数据里; 道太细时整簇收起, 按整行画。
/// </summary>
public sealed partial class TimelineViewModel
{
    /// <summary>一条判定线的 note 行数据: 按打击时间排序的区间 (已分道), 以及最长的 Hold (按可见范围查找时往前多看这么多)。</summary>
    private sealed record NoteRowCache(NoteSpan[] Spans, double MaxDurationMs);

    private readonly Dictionary<JudgeLine, NoteRowCache> _noteSpans = new(ReferenceEqualityComparer.Instance);

    /// <summary>拖动 note 期间冻结的分道 (拖动开始时的样子); 不在拖动时为 null。</summary>
    private Dictionary<JudgeLine, Dictionary<Note, LaneSlot>>? _frozenLanes;
    private List<(Note Note, TimeRef Hit, TimeRef? End)> _noteDrag = [];
    private NoteHit? _noteAnchor;
    private HashSet<Note> _marqueeNoteBase = new(ReferenceEqualityComparer.Instance);
    private bool _marqueeTouchedNotes;

    /// <summary>
    /// 判定线上所有 note 的区间, 按 (打击时间, 在判定线里的先后) 排序, 带分道 (谱面修改时清空缓存)。
    /// 拖动 note 期间用拖动开始时的分道。
    /// </summary>
    public NoteSpan[] NoteSpansOf(JudgeLine line) => NoteRowOf(line).Spans;

    private NoteRowCache NoteRowOf(JudgeLine line)
    {
        if (_noteSpans.TryGetValue(line, out var c) && c.Spans.Length == line.Notes.Count) return c;
        var notes = line.Notes;
        var spans = new NoteSpan[notes.Count];
        for (int i = 0; i < spans.Length; i++)
        {
            var n = notes[i];
            double hit = Rulers.ToMs(n.HitTime);
            var kind = n.JudgedKind(Rulers);
            bool hold = n.HoldEnd is not null && kind == NoteKind.Hold;
            double end = hold ? Math.Max(hit, Rulers.ToMs(n.HoldEnd!.Value)) : hit;
            spans[i] = new NoteSpan(n, hit, end, hold, n.Properties.IsFake.Evaluate(hit, Rulers), kind);
        }

        if (_frozenLanes?.GetValueOrDefault(line) is { } frozen)
        {
            for (int i = 0; i < spans.Length; i++)
            {
                var slot = frozen.GetValueOrDefault(spans[i].Note, LaneSlot.Full);
                spans[i] = spans[i] with { Lane = slot.Lane, LaneCount = slot.Count };
            }
        }
        else
        {
            // 同一时刻开始的按在判定线里的先后 (新加的 note 在后面, 不会把原来的挤走)
            var lanes = NoteLanes.Layout(spans.Select((s, i) => new LaneInterval(s.HitMs, s.EndMs, i)).ToArray());
            for (int i = 0; i < spans.Length; i++) spans[i] = spans[i] with { Lane = lanes[i].Lane, LaneCount = lanes[i].Count };
        }

        // 稳定排序: 同一时刻的保持判定线里的先后
        var sorted = spans.Select((s, i) => (s, i)).OrderBy(x => x.s.HitMs).ThenBy(x => x.i).Select(x => x.s).ToArray();
        double maxDuration = 0;
        foreach (var s in sorted)
            if (s.EndMs - s.HitMs > maxDuration) maxDuration = s.EndMs - s.HitMs;
        c = new NoteRowCache(sorted, maxDuration);
        _noteSpans[line] = c;
        return c;
    }

    /// <summary>可能和 [<paramref name="ms"/>, ∞) 相交的第一个 note 的下标 (往前多看最长的 Hold, 打击时刻在左边看不见的 Hold 也算)。</summary>
    public int FirstNoteReaching(JudgeLine line, double ms)
    {
        var c = NoteRowOf(line);
        return LowerBoundHit(c.Spans, ms - c.MaxDurationMs);
    }

    private static int LowerBoundHit(NoteSpan[] spans, double ms)
    {
        int lo = 0, hi = spans.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (spans[mid].HitMs < ms) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    /// <summary>note 所在的道相对行顶的位置和高度 (绘制和命中测试共用)。收起的簇 (道太细) 和不重叠的 note 是整行。</summary>
    public static (double Offset, double Height) NoteBand(TimelineRow row, in NoteSpan s) => NoteLanes.Band(row.Height, s.Lane, s.LaneCount);

    /// <summary>note 所在的簇在这一行里收起了 (道太细, 整簇按整行画, 同一位置的叠成一个图形并标出个数)。</summary>
    public static bool IsCollapsed(TimelineRow row, in NoteSpan s) => NoteLanes.IsCollapsed(row.Height, s.LaneCount);

    /// <summary>菱形的命中半宽 (像素)。</summary>
    private const double NoteHitPx = 6;

    /// <summary>Hold 尾巴的命中半宽 (像素)。</summary>
    private const double TailHitPx = 4;

    /// <summary>
    /// note 行上命中的 note: Hold 尾巴 ±4px 优先 (方便短 Hold 也能拉长), 否则是指针处的簇 (见 <see cref="ClusterAt"/>) 画在最上面的那个
    /// (<see cref="ClusterTop"/>: 选中的, 否则排在最后的)。分道时只算指针所在那一道。
    /// </summary>
    public NoteHit? HitTestNote(double x, double y)
    {
        if (RowAtY(y) is not NoteRow row) return null;
        var spans = NoteSpansOf(row.Line);
        double ly = y + ScrollY - row.Top;
        int first = FirstNoteReaching(row.Line, XToMs(x - NoteHitPx - 1));
        int last = LowerBoundHit(spans, XToMs(x + NoteHitPx + 1)) - 1;
        NoteHit? hit = null;
        for (int i = last; i >= first; i--)
        {
            var s = spans[i];
            if (!InBand(row, s, ly)) continue;
            if (s.IsHold && s.EndMs > s.HitMs && Math.Abs(MsToX(s.EndMs) - x) <= TailHitPx && MsToX(s.EndMs) - MsToX(s.HitMs) > 8)
            {
                if (Notes.Contains(s.Note)) return new NoteHit(row.Line, s.Note, true);
                hit ??= new NoteHit(row.Line, s.Note, true);
            }
        }
        if (hit is not null) return hit;
        return ClusterAt(row, x, ly) is { } c ? new NoteHit(row.Line, ClusterTop(row, c), false) : null;
    }

    private static bool InBand(TimelineRow row, in NoteSpan s, double ly)
    {
        if (s.LaneCount <= 1) return true;
        var (off, h) = NoteBand(row, s);
        return ly >= off && ly < off + h;
    }

    // ================= 簇 (叠成一个图形的 note) =================

    private readonly Dictionary<JudgeLine, (NoteSpan[] Spans, double PxPerMs, double Height, NoteCluster[] Clusters)> _noteClusters =
        new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// note 行的簇 (见 <see cref="NoteClusters"/>), 按开始时间排序。绘制、命中、悬停的 "×N"、轮流选中都用它。
    /// 按 (note 区间, 缩放, 行高) 缓存: 和横向滚动无关。
    /// </summary>
    public NoteCluster[] NoteClustersOf(NoteRow row)
    {
        var spans = NoteSpansOf(row.Line);
        if (_noteClusters.TryGetValue(row.Line, out var c) && ReferenceEquals(c.Spans, spans) && c.PxPerMs == PxPerMs && c.Height == row.Height)
            return c.Clusters;
        var clusters = NoteClusters.Build(spans, row.Height, PxPerMs);
        _noteClusters[row.Line] = (spans, PxPerMs, row.Height, clusters);
        return clusters;
    }

    /// <summary>簇里画在最上面的 note: 选中的 (有几个时取排在最后的), 否则排在最后的。单击命中的就是它。</summary>
    public Note ClusterTop(NoteRow row, NoteCluster cluster)
    {
        var spans = NoteSpansOf(row.Line);
        for (int k = cluster.Members.Length - 1; k >= 0; k--)
            if (Notes.Contains(spans[cluster.Members[k]].Note)) return spans[cluster.Members[k]].Note;
        return spans[cluster.Members[^1]].Note;
    }

    /// <summary>
    /// 行内坐标 (<paramref name="x"/> 视图 x, <paramref name="ly"/> 相对行顶) 处的簇: 指针在簇所在的道里, 横向在菱形 ±6px 以内
    /// (叠放的两个菱形再往右多算错开的那一点)。几个都沾边时取顶上是选中 note 的, 再取最近的。
    /// </summary>
    public NoteCluster? ClusterAt(NoteRow row, double x, double ly)
    {
        var clusters = NoteClustersOf(row);
        int i = NoteClusters.LowerBound(clusters, XToMs(x - NoteHitPx - NoteClusters.StackOffset - 1));
        NoteCluster? best = null;
        bool bestSelected = false;
        double bestDist = double.PositiveInfinity;
        for (; i < clusters.Length; i++)
        {
            var c = clusters[i];
            double cx = MsToX(c.AnchorMs);
            if (cx > x + NoteHitPx + 1) break;
            if (ly < c.BandOffset || ly >= c.BandOffset + c.BandHeight) continue;
            double d = x - cx;
            if (d < -NoteHitPx || d > NoteHitPx + c.StackOffset) continue;
            bool selected = Notes.Contains(ClusterTop(row, c));
            double dist = Math.Abs(d);
            if (best is null || (selected && !bestSelected) || (selected == bestSelected && dist <= bestDist))
            {
                best = c;
                bestSelected = selected;
                bestDist = dist;
            }
        }
        return best;
    }

    /// <summary>
    /// 指针处叠在一起的 note: 指针处的簇 (<see cref="ClusterAt"/>) 里的所有 note, 按时间先后; 不在簇上或不在 note 行上时为空。
    /// 两个以上时视图显示 "×N" (和簇旁边的个数标签是同一个数), Alt+单击 (或再次单击已选中的) 在它们之间轮流选中。
    /// </summary>
    public IReadOnlyList<Note> NotesStackedAt(double x, double y)
    {
        if (RowAtY(y) is not NoteRow row) return [];
        if (ClusterAt(row, x, y + ScrollY - row.Top) is not { } c) return [];
        var spans = NoteSpansOf(row.Line);
        return c.Members.Select(m => spans[m].Note).ToArray();
    }

    /// <summary>Alt+单击叠在一起的 note: 选中上次选中的那个的下一个 (都没选中时选第一个)。</summary>
    private void CycleStackedNotes(IReadOnlyList<Note> stack)
    {
        int last = -1;
        for (int i = 0; i < stack.Count; i++)
            if (Notes.Contains(stack[i])) last = i;
        Notes.Set([stack[(last + 1) % stack.Count]]);
    }

    /// <summary>拖动 note 开始: 冻结所有显示着的 note 行 (和被拖的 note 所在的线) 的分道, 拖动中谁都不换道。</summary>
    private void FreezeNoteLanes()
    {
        var frozen = new Dictionary<JudgeLine, Dictionary<Note, LaneSlot>>(ReferenceEqualityComparer.Instance);
        void Freeze(JudgeLine line)
        {
            if (frozen.ContainsKey(line)) return;
            var map = new Dictionary<Note, LaneSlot>(ReferenceEqualityComparer.Instance);
            foreach (var s in NoteSpansOf(line)) map[s.Note] = new LaneSlot(s.Lane, s.LaneCount);
            frozen[line] = map;
        }
        foreach (var row in Rows.OfType<NoteRow>()) Freeze(row.Line);
        foreach (var (note, _, _) in _noteDrag)
            if (Notes.Locate(note) is { } loc) Freeze(loc.Line);
        _frozenLanes = frozen;
    }

    /// <summary>拖动结束 (松开或取消): 重新分道。</summary>
    private void UnfreezeNoteLanes()
    {
        if (_frozenLanes is null) return;
        _frozenLanes = null;
        _noteSpans.Clear();
    }

    /// <summary>
    /// 按在收起的簇上已经选中的 note 时, 指针处叠在一起的 note: 单击 (没有拖动) 时轮流选中下一个 (同 Alt+单击)。否则为 null。
    /// </summary>
    private IReadOnlyList<Note>? _pressCycleStack;

    /// <summary>按下 note: 选中 (Ctrl 切换、Shift 加选), 准备拖动。</summary>
    private void BeginNotePress(NoteHit hit, double x, double y, bool toggle, bool add)
    {
        if (toggle)
        {
            Notes.Toggle(hit.Note);
            return;
        }
        _pressCycleStack = null;
        if (Notes.Contains(hit.Note) && !hit.Tail && !add && NotesStackedAt(x, y) is { Count: >= 2 } stack)
            _pressCycleStack = stack;
        if (!Notes.Contains(hit.Note))
        {
            if (add) Notes.Add([hit.Note]);
            else Notes.Set([hit.Note]);
        }
        _noteAnchor = hit;
        if (hit.Tail)
        {
            _noteDrag = [(hit.Note, hit.Note.HitTime, hit.Note.HoldEnd)];
            _drag = DragKind.PendingHoldTail;
        }
        else
        {
            _noteDrag = Notes.Items.Select(n => (n, n.HitTime, n.HoldEnd)).ToList();
            _drag = DragKind.PendingNoteDrag;
        }
    }

    private void BeginNoteDrag()
    {
        bool tail = _drag == DragKind.PendingHoldTail;
        _drag = tail ? DragKind.HoldTail : DragKind.NoteDrag;
        FreezeNoteLanes();
        _tx = Session.BeginInteractiveEdit(tail ? "修改 Hold 长度" : "移动 note");
        _snapTargets = CollectSnapTargets(excludeNotes: _noteDrag.Select(d => d.Note).ToHashSet<Note>(ReferenceEqualityComparer.Instance));
    }

    private TimeRef SnapNoteTime(double ms, bool snap) =>
        snap ? Snapper.Snap(ms, Rulers, PxPerMs, Playhead.Ms, targets: _snapTargets) : Snapper.Place(ms, Rulers);

    private void DragNotesTo(double x, bool snap)
    {
        if (_noteAnchor is not { } a) return;
        int grabbed = _noteDrag.FindIndex(d => ReferenceEquals(d.Note, a.Note));
        if (grabbed < 0) return;
        double ms = Rulers.ToMs(_noteDrag[grabbed].Hit) + XToMs(x) - _pressTimeMs;
        // 抓着的 note (或设置为谁近吸谁时离吸附点最近的打击时刻 / Hold 尾) 吸附, 其余等量平移; Hold 尾在打击时刻之后排着
        var items = _noteDrag.Select(d => d.Hit).Concat(_noteDrag.Where(d => d.End is not null).Select(d => d.End!.Value)).ToList();
        var placed = PlaceGroup(items, grabbed, ms, snap);
        var times = new List<(Note Note, TimeRef Hit, TimeRef? End)>(_noteDrag.Count);
        for (int i = 0, end = _noteDrag.Count; i < _noteDrag.Count; i++)
            times.Add((_noteDrag[i].Note, placed[i], _noteDrag[i].End is null ? null : placed[end++]));
        if (times.Any(t => t.Note.HitTime != t.Hit || t.Note.HoldEnd != t.End))
            Session.Execute(new SetNoteTimesCommand(times));
    }

    private void DragHoldTailTo(double x, bool snap)
    {
        if (_noteDrag is not [var d] || d.End is not { } end0) return;
        double ms = Rulers.ToMs(end0) + XToMs(x) - _pressTimeMs;
        var end = SnapNoteTime(ms, snap);
        if (Rulers.ToMs(end) <= Rulers.ToMs(d.Note.HitTime))
        {
            // 最短一个节拍细分
            double beat = Rulers.ToBeat(d.Note.HitTime);
            end = TimeRef.Beat(Snapper.Normalize(beat + 1.0 / Math.Max(1, Snapper.BeatDivision)));
        }
        if (d.Note.HoldEnd != end)
            Session.Execute(new SetNoteTimesCommand([(d.Note, d.Note.HitTime, end)], "修改 Hold 长度"));
    }

    /// <summary>
    /// 单击 (没有拖动) 已选中的 note: 只选它 (同关键帧); 已经只选中它、而它的簇里叠着别的 note 时, 轮流选中下一个。
    /// </summary>
    private void ClickNoteWithoutDrag(InputModifiers mods)
    {
        if (mods.HasFlag(InputModifiers.Shift) || _noteAnchor is not { } a) return;
        if (Notes.Count > 1) Notes.Set([a.Note]);
        else if (_pressCycleStack is { } stack) CycleStackedNotes(stack);
    }

    private void BeginNoteMarquee(bool keep)
    {
        _marqueeNoteBase = keep ? Notes.Items.ToHashSet<Note>(ReferenceEqualityComparer.Instance) : new(ReferenceEqualityComparer.Instance);
        _marqueeTouchedNotes = false;
    }

    /// <summary>
    /// 框选覆盖到 note 行时选中框内的 note (分道时要碰到 note 所在的道, 收起的簇按整行); 没碰到 note 行时不动 note 的选择。
    /// </summary>
    private void UpdateMarqueeNotes(double msA, double msB, double top, double bottom)
    {
        var picked = new HashSet<Note>(_marqueeNoteBase, ReferenceEqualityComparer.Instance);
        bool touched = false;
        foreach (var row in Rows.OfType<NoteRow>())
        {
            if (row.Bottom < top || row.Top > bottom) continue;
            touched = true;
            foreach (var s in NoteSpansOf(row.Line))
            {
                if (s.HitMs < msA || s.HitMs > msB) continue;
                var (off, h) = NoteBand(row, s);
                if (row.Top + off <= bottom && row.Top + off + h >= top) picked.Add(s.Note);
            }
        }
        if (!touched && !_marqueeTouchedNotes) return;
        _marqueeTouchedNotes = true;
        Notes.Set(picked, additive: _marqueeAdditive);
    }

    // ================= note 行的高度 =================

    /// <summary>note 行最高多少像素。最矮是 <see cref="RowHeight"/> (默认)。</summary>
    public const double MaxNoteRowHeight = 400;

    /// <summary>note 行下边缘的抓取范围: 边缘以上 (行内) 多少像素。</summary>
    public const double NoteRowGripInside = 3;

    /// <summary>note 行下边缘的抓取范围: 边缘以下 (下一行) 多少像素。</summary>
    public const double NoteRowGripOutside = 2;

    private JudgeLine? _resizeLine;
    private double _resizeStartHeight;

    /// <summary>
    /// 判定线 note 行的高度 (像素)。存在工程的编辑器元数据里 (<see cref="ProjectMetadata.NoteRowHeights"/>, 按判定线 Id),
    /// 不进撤销栈, 但改完 (拖动结束、双击恢复) 算作未保存的修改, 随工程一起保存。没有记录时为默认的 <see cref="RowHeight"/>。
    /// </summary>
    public double NoteRowHeightOf(JudgeLine line) =>
        Session.Metadata.NoteRowHeights?.TryGetValue(line.Id, out double h) == true && double.IsFinite(h)
            ? Math.Clamp(h, RowHeight, MaxNoteRowHeight)
            : RowHeight;

    /// <summary>设置 note 行的高度 (取整, 限制在 [<see cref="RowHeight"/>, <see cref="MaxNoteRowHeight"/>]; 默认高度不记录)。</summary>
    public void SetNoteRowHeight(JudgeLine line, double height)
    {
        if (!double.IsFinite(height)) return;
        height = Math.Clamp(Math.Round(height), RowHeight, MaxNoteRowHeight);
        if (height == NoteRowHeightOf(line)) return;
        var meta = Session.Metadata;
        if (height == RowHeight)
        {
            meta.NoteRowHeights?.Remove(line.Id);
            if (meta.NoteRowHeights is { Count: 0 }) meta.NoteRowHeights = null;
        }
        else (meta.NoteRowHeights ??= [])[line.Id] = height;
        _rowsDirty = true;
        Invalidate();
    }

    /// <summary>正在拖动下边缘改高度的 note 行所属的判定线 (视图据此高亮那条边); 不在拖动时为 null。</summary>
    public JudgeLine? ResizingNoteRowLine => _drag == DragKind.NoteRowResize ? _resizeLine : null;

    /// <summary>视图 y 处是否是某个 note 行的下边缘 (可以上下拖动改行高, 轨道头和关键帧区域都可以)。</summary>
    public NoteRow? HitTestNoteRowEdge(double y)
    {
        double cy = y + ScrollY;
        foreach (var row in new[] { RowAtY(y), RowAtY(y - NoteRowGripOutside) })
            if (row is NoteRow nr && cy >= nr.Bottom - NoteRowGripInside && cy < nr.Bottom + NoteRowGripOutside) return nr;
        return null;
    }

    /// <summary>按下 note 行的下边缘: 开始拖动改高度; 双击恢复默认高度。</summary>
    private void BeginNoteRowResize(NoteRow row, int clickCount)
    {
        if (clickCount >= 2)
        {
            if (NoteRowHeightOf(row.Line) != RowHeight) Session.MarkViewStateDirty();
            SetNoteRowHeight(row.Line, RowHeight);
            return;
        }
        _resizeLine = row.Line;
        _resizeStartHeight = row.Height;
        _drag = DragKind.NoteRowResize;
        Invalidate();
    }

    /// <summary>拖动 note 行的下边缘: 行高跟着指针 (分道随之实时变化)。</summary>
    private void ResizeNoteRowTo(double y)
    {
        if (_resizeLine is { } line) SetNoteRowHeight(line, _resizeStartHeight + y - _pressY);
    }
}
