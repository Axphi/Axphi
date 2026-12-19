using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Input;

namespace Axphi.Presentation.Timeline.Gestures;

/// <summary>
/// 拖动 note 行上的 note: 拖 note 改打击时间 (选中的一起移动, 抓着的吸附), 或拖 Hold 的尾巴改长度 (最短一个节拍细分)。一步撤销。
/// 拖动期间所有显示着的 note 行的分道保持拖动开始时的样子, 结束后重新分道。
/// 没拖动就松开 (不是尾巴): 单击已选中的 note → 只选它; 已经只选中它、而它的簇里叠着别的 note 时轮流选中下一个。
/// </summary>
internal sealed class NoteDragGesture : TimelineGesture
{
    private readonly NoteHit _anchor;
    private readonly List<(Note Note, TimeRef Hit, TimeRef? End)> _notes;
    /// <summary>按在收起的簇上已经选中的 note 时, 指针处叠在一起的 note (单击时轮流选中); 否则为 null。</summary>
    private readonly IReadOnlyList<Note>? _cycleStack;
    private bool _started;
    private Transaction? _tx;

    public NoteDragGesture(TimelineViewModel timeline, NoteHit anchor, List<(Note Note, TimeRef Hit, TimeRef? End)> notes,
        IReadOnlyList<Note>? cycleStack, double pressX, double pressY)
        : base(timeline, TimelineSurface.Graph, pressX, pressY)
    {
        _anchor = anchor;
        _notes = notes;
        _cycleStack = cycleStack;
    }

    private bool Tail => _anchor.Tail;

    public override bool FollowsPointer => _started;

    public override void Move(double x, double y, InputModifiers mods)
    {
        if (!_started)
        {
            if (!PastThresholdX(x)) return;
            _started = true;
            T.FreezeNoteLanes(_notes.Select(d => d.Note));
            _tx = T.Session.BeginInteractiveEdit(Tail ? "修改 Hold 长度" : "移动 note");
            SnapTargets = T.CollectSnapTargets(excludeNotes: _notes.Select(d => d.Note).ToHashSet<Note>(ReferenceEqualityComparer.Instance));
        }
        bool snap = T.Snapper.ShouldSnap(mods);
        if (Tail) DragTailTo(x, snap);
        else DragTo(x, snap);
    }

    public override void Release(double x, double y, InputModifiers mods)
    {
        if (_started)
        {
            _tx?.Commit();
            return;
        }
        if (Tail || mods.HasFlag(InputModifiers.Shift)) return;
        var selection = T.Notes;
        if (selection.Count > 1) selection.Set([_anchor.Note]);
        else if (_cycleStack is { } stack) T.CycleStackedNotes(stack);
    }

    public override void Cancel() => _tx?.Rollback();

    protected override void OnFinished() => T.UnfreezeNoteLanes();

    private void DragTo(double x, bool snap)
    {
        int grabbed = _notes.FindIndex(d => ReferenceEquals(d.Note, _anchor.Note));
        if (grabbed < 0) return;
        double ms = T.Rulers.ToMs(_notes[grabbed].Hit) + T.XToMs(x) - PressTimeMs;
        // 抓着的 note (或设置为谁近吸谁时离吸附点最近的打击时刻 / Hold 尾) 吸附, 其余等量平移; Hold 尾在打击时刻之后排着
        var items = _notes.Select(d => d.Hit).Concat(_notes.Where(d => d.End is not null).Select(d => d.End!.Value)).ToList();
        var placed = T.PlaceGroup(items, grabbed, ms, snap, SnapTargets);
        var times = new List<(Note Note, TimeRef Hit, TimeRef? End)>(_notes.Count);
        for (int i = 0, end = _notes.Count; i < _notes.Count; i++)
            times.Add((_notes[i].Note, placed[i], _notes[i].End is null ? null : placed[end++]));
        if (times.Any(t => !T.CanPlaceAnimation(t.Hit, t.End))) return;
        if (times.Any(t => t.Note.HitTime != t.Hit || t.Note.HoldEnd != t.End))
            T.Session.Execute(new SetNoteTimesCommand(times));
    }

    private void DragTailTo(double x, bool snap)
    {
        if (_notes is not [var d] || d.End is not { } end0) return;
        var rulers = T.Rulers;
        double ms = rulers.ToMs(end0) + T.XToMs(x) - PressTimeMs;
        // 最短一个节拍细分
        var end = TimePlacement.ClampHoldEnd(d.Note.HitTime, T.PlaceTime(ms, snap, SnapTargets), rulers, T.Snapper.BeatDivision);
        if (d.Note.HoldEnd != end && T.CanPlaceAnimation(end))
            T.Session.Execute(new SetNoteTimesCommand([(d.Note, d.Note.HitTime, end)], "修改 Hold 长度"));
    }
}

/// <summary>
/// 拖动 note 行的下边缘改行高 (轨道头和关键帧区域都可以): 行高跟着指针 (分道随之实时变化)。
/// 不进撤销栈; 结束时高度真的变了才算未保存的修改。取消时恢复原来的高度。和时间无关: 播放时时间轴照常跟着游标滚动。
/// </summary>
internal sealed class NoteRowResizeGesture : TimelineGesture
{
    private readonly double _startHeight;

    public NoteRowResizeGesture(TimelineViewModel timeline, NoteRow row, double pressY)
        : base(timeline, TimelineSurface.Header | TimelineSurface.Graph, 0, pressY)
    {
        Line = row.Line;
        _startHeight = row.Height;
    }

    /// <summary>正在改高度的 note 行所属的判定线。</summary>
    public JudgeLine Line { get; }

    public override bool PausesPlaybackFollow => false;

    public override void Move(double x, double y, InputModifiers mods) => T.SetNoteRowHeight(Line, _startHeight + y - PressY);

    public override void Cancel() => T.SetNoteRowHeight(Line, _startHeight);

    /// <summary>松开: 高度真的变了才算修改 (取消时已经恢复原来的高度)。</summary>
    public override void Release(double x, double y, InputModifiers mods)
    {
        if (T.NoteRowHeightOf(Line) != _startHeight) T.Session.MarkViewStateDirty();
    }
}
