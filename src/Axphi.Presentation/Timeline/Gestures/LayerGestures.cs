using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Input;

namespace Axphi.Presentation.Timeline.Gestures;

/// <summary>
/// 拖动图层条的主体: 整体移动判定线 (拖的是选中的线之一时所有选中的线一起), 关键帧、note 跟着平移, 一步撤销。
/// 吸附时按锚点判定线的入点或出点 (取离吸附目标较近的一端, 见 <see cref="GroupTimeDrag.PlaceEdges"/>); 两端都跟随工程时按按下处的时刻。
/// 跟随工程的一端 (没设置, 见 <see cref="TimelineViewModel.EdgesOf"/>) 不动, 仍然跟随工程: 线在求值里照旧从头到尾都在, 只是内容平移。
/// </summary>
internal sealed class LayerMoveGesture : TimelineGesture
{
    private readonly List<(JudgeLine Line, TimeRef? Start, TimeRef? End)> _lines;
    private readonly List<(Note Note, TimeRef Hit, TimeRef? End)> _notes;
    private readonly List<DragItem> _items;
    private readonly JudgeLine _anchor;
    private bool _started;
    private Transaction? _tx;

    public LayerMoveGesture(TimelineViewModel timeline, IReadOnlyList<JudgeLine> lines, JudgeLine anchor, double pressX, double pressY)
        : base(timeline, TimelineSurface.Graph, pressX, pressY)
    {
        _lines = lines.Select(l => (l, l.Start, l.End)).ToList();
        _notes = lines.SelectMany(l => l.Notes).Select(n => (n, n.HitTime, n.HoldEnd)).ToList();
        _items = lines.SelectMany(TimelineViewModel.AllProperties)
            .SelectMany(p => p.KeyframeList.Select(k => new DragItem(p, k)))
            .ToList();
        _anchor = anchor;
        SnapTargets = timeline.CollectSnapTargets(excludeLines: lines.ToHashSet<JudgeLine>(ReferenceEqualityComparer.Instance));
    }

    public override bool FollowsPointer => _started;

    public override void Move(double x, double y, InputModifiers mods)
    {
        if (!_started)
        {
            if (!PastThresholdX(x)) return;
            _started = true;
            _tx = T.Session.BeginInteractiveEdit("移动图层");
        }
        MoveTo(x, T.Snapper.ShouldSnap(mods));
    }

    public override void Release(double x, double y, InputModifiers mods)
    {
        if (_started) _tx?.Commit();
    }

    public override void Cancel() => _tx?.Rollback();

    private void MoveTo(double x, bool snap)
    {
        var rulers = T.Rulers;
        double delta = T.XToMs(x) - PressTimeMs;
        var anchor = _lines.First(l => ReferenceEquals(l.Line, _anchor));
        // 两端都跟随工程时按按下处的时刻
        TimeRef[] edges = anchor is { Start: { } s0, End: { } e0 } ? [s0, e0] : [anchor.Start ?? anchor.End ?? T.Snapper.Place(PressTimeMs, rulers)];
        var (anchorFrom, anchorTo) = GroupTimeDrag.PlaceEdges(T.Snapper, rulers, edges, delta, snap, T.DragSnapOptions(SnapTargets));

        TimeRef Shift(TimeRef t) => TimePlacement.Shift(t, anchorFrom, anchorTo, rulers);

        var spans = _lines.Select(l => (l.Line, l.Start is { } s ? Shift(s) : (TimeRef?)null, l.End is { } e ? Shift(e) : (TimeRef?)null)).ToList();
        var changes = new List<KeyframeChange>();
        foreach (var d in _items)
        {
            var nk = d.Current.WithTime(d.Property.CoerceTime(Shift(d.Original.Time)));
            changes.Add(new KeyframeChange(d.Property, d.Current, nk));
        }
        var notes = _notes.Select(n => (n.Note, Shift(n.Hit), n.End is { } e ? Shift(e) : (TimeRef?)null)).ToList();

        if (changes.Any(c => !T.CanPlaceAnimation(c.New!.Time)) || notes.Any(n => !T.CanPlaceAnimation(n.Item2, n.Item3))) return;
        for (int i = 0; i < changes.Count; i++) _items[i].Current = changes[i].New!;

        const string desc = "移动图层";
        T.Session.Execute(new LineTimingCommand(desc, spans,
            changes.Count > 0 ? new KeyframesCommand(desc, changes, "layer-move") : null,
            notes.Count > 0 ? new SetNoteTimesCommand(notes, desc) : null));
    }
}

/// <summary>拖动图层条的一端: 修剪入点 / 出点 (不能越过另一端, 至少留 1 像素), 吸附同关键帧, 一步撤销。</summary>
internal sealed class LayerTrimGesture : TimelineGesture
{
    private readonly JudgeLine _line;
    private readonly bool _start;
    private readonly double _originMs;
    private bool _started;
    private Transaction? _tx;

    public LayerTrimGesture(TimelineViewModel timeline, JudgeLine line, bool start, double pressX, double pressY)
        : base(timeline, TimelineSurface.Graph, pressX, pressY)
    {
        _line = line;
        _start = start;
        var (es, ee) = timeline.EdgesOf(line);
        _originMs = start ? es : ee;
        SnapTargets = timeline.CollectSnapTargets(excludeEdge: (line, start));
    }

    public override bool FollowsPointer => _started;

    public override void Move(double x, double y, InputModifiers mods)
    {
        if (!_started)
        {
            if (!PastThresholdX(x)) return;
            _started = true;
            _tx = T.Session.BeginInteractiveEdit(_start ? "修改入点" : "修改出点");
        }
        TrimTo(x, T.Snapper.ShouldSnap(mods));
    }

    public override void Release(double x, double y, InputModifiers mods)
    {
        if (_started) _tx?.Commit();
    }

    public override void Cancel() => _tx?.Rollback();

    private void TrimTo(double x, bool snap)
    {
        var rulers = T.Rulers;
        double ms = _originMs + T.XToMs(x) - PressTimeMs;
        var to = T.PlaceTime(ms, snap, SnapTargets);

        // 至少留 1 像素 (另一端跟随工程时按 0 / 工程结尾)
        double minLen = 1 / T.PxPerMs;
        var (es, ee) = T.EdgesOf(_line);
        if (_start && rulers.ToMs(to) > ee - minLen)
            to = T.Snapper.Place(ee - minLen, rulers, -1);
        if (!_start && rulers.ToMs(to) < es + minLen)
            to = T.Snapper.Place(es + minLen, rulers, +1);

        T.SetLineEdge(_line, _start, to);
    }
}
