using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Presentation.Timeline;

/// <summary>note 行上的一个 note (毫秒已换算好)。<see cref="IsHold"/> 按打击时刻的种类判断。</summary>
public readonly record struct NoteSpan(Note Note, double HitMs, double EndMs, bool IsHold, bool IsFake);

/// <summary>note 行上命中的 note; <see cref="Tail"/> 表示命中的是 Hold 的尾巴 (拖动改长度)。</summary>
public readonly record struct NoteHit(JudgeLine Line, Note Note, bool Tail);

/// <summary>
/// 时间线的 note 行 (同旧版): 列出判定线上的所有 note。单击选中 (Shift 加选, Ctrl 切换), 拖动改打击时间 (选中的一起移动),
/// 拖 Hold 尾巴改长度; 按住 Shift 吸附 (同旧版; 打开"吸附"后反过来); 拖动合并为一步撤销。框选也能选 note。
/// </summary>
public sealed partial class TimelineViewModel
{
    private readonly Dictionary<JudgeLine, NoteSpan[]> _noteSpans = new(ReferenceEqualityComparer.Instance);
    private List<(Note Note, TimeRef Hit, TimeRef? End)> _noteDrag = [];
    private NoteHit? _noteAnchor;
    private HashSet<Note> _marqueeNoteBase = new(ReferenceEqualityComparer.Instance);
    private bool _marqueeTouchedNotes;

    /// <summary>判定线上所有 note 的区间, 按打击时间排序 (谱面修改时清空缓存)。</summary>
    public NoteSpan[] NoteSpansOf(JudgeLine line)
    {
        if (_noteSpans.TryGetValue(line, out var c) && c.Length == line.Notes.Count) return c;
        var spans = line.Notes.Select(n =>
        {
            double hit = Rulers.ToMs(n.HitTime);
            bool hold = n.HoldEnd is not null && n.JudgedKind(Rulers) == NoteKind.Hold;
            double end = hold ? Math.Max(hit, Rulers.ToMs(n.HoldEnd!.Value)) : hit;
            return new NoteSpan(n, hit, end, hold, n.Properties.IsFake.Evaluate(hit, Rulers));
        }).OrderBy(s => s.HitMs).ToArray();
        _noteSpans[line] = spans;
        return spans;
    }

    /// <summary>
    /// note 行上命中的 note: 菱形 ±6px, Hold 尾巴 ±4px (尾巴优先, 方便短 Hold 也能拉长)。重叠时取后画的那个。
    /// </summary>
    public NoteHit? HitTestNote(double x, double y)
    {
        if (RowAtY(y) is not NoteRow row) return null;
        var spans = NoteSpansOf(row.Line);
        for (int i = spans.Length - 1; i >= 0; i--)
        {
            var s = spans[i];
            if (s.IsHold && s.EndMs > s.HitMs && Math.Abs(MsToX(s.EndMs) - x) <= 4 && MsToX(s.EndMs) - MsToX(s.HitMs) > 8)
                return new NoteHit(row.Line, s.Note, true);
        }
        for (int i = spans.Length - 1; i >= 0; i--)
            if (Math.Abs(MsToX(spans[i].HitMs) - x) <= 6) return new NoteHit(row.Line, spans[i].Note, false);
        return null;
    }

    /// <summary>按下 note: 选中 (Ctrl 切换、Shift 加选), 准备拖动。</summary>
    private void BeginNotePress(NoteHit hit, bool toggle, bool add)
    {
        if (toggle)
        {
            Notes.Toggle(hit.Note);
            return;
        }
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
        _tx = Session.BeginInteractiveEdit(tail ? "修改 Hold 长度" : "移动 note");
        _snapTargets = CollectSnapTargets(excludeNotes: _noteDrag.Select(d => d.Note).ToHashSet<Note>(ReferenceEqualityComparer.Instance));
    }

    private TimeRef SnapNoteTime(double ms, bool snap) =>
        snap ? Snapper.Snap(ms, Rulers, PxPerMs, Playhead.Ms, targets: _snapTargets) : Snapper.Place(ms, Rulers);

    private void DragNotesTo(double x, bool snap)
    {
        if (_noteAnchor is not { } a) return;
        var anchor = _noteDrag.FirstOrDefault(d => ReferenceEquals(d.Note, a.Note));
        if (anchor.Note is null) return;
        double ms = Rulers.ToMs(anchor.Hit) + XToMs(x) - _pressTimeMs;
        var anchorTo = SnapNoteTime(ms, snap);
        var times = _noteDrag.Select(d => (d.Note,
            Hit: Snapper.Shift(d.Hit, anchor.Hit, anchorTo, Rulers),
            End: d.End is { } e ? Snapper.Shift(e, anchor.Hit, anchorTo, Rulers) : (TimeRef?)null)).ToList();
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

    /// <summary>单击 (没有拖动) 已选中的 note: 只选它 (同关键帧)。</summary>
    private void ClickNoteWithoutDrag(InputModifiers mods)
    {
        if (mods.HasFlag(InputModifiers.Shift) || _noteAnchor is not { } a) return;
        if (Notes.Count > 1) Notes.Set([a.Note]);
    }

    private void BeginNoteMarquee(bool keep)
    {
        _marqueeNoteBase = keep ? Notes.Items.ToHashSet<Note>(ReferenceEqualityComparer.Instance) : new(ReferenceEqualityComparer.Instance);
        _marqueeTouchedNotes = false;
    }

    /// <summary>框选覆盖到 note 行时选中框内的 note; 没碰到 note 行时不动 note 的选择。</summary>
    private void UpdateMarqueeNotes(double msA, double msB, double top, double bottom)
    {
        var picked = new HashSet<Note>(_marqueeNoteBase, ReferenceEqualityComparer.Instance);
        bool touched = false;
        foreach (var row in Rows.OfType<NoteRow>())
        {
            if (row.Bottom < top || row.Top > bottom) continue;
            touched = true;
            foreach (var s in NoteSpansOf(row.Line))
                if (s.HitMs >= msA && s.HitMs <= msB) picked.Add(s.Note);
        }
        if (!touched && !_marqueeTouchedNotes) return;
        _marqueeTouchedNotes = true;
        Notes.Set(picked);
    }
}
