using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.Timing;
using Axphi.Presentation.Input;
using Axphi.Presentation.Services;

namespace Axphi.Presentation.Timeline.Gestures;

/// <summary>
/// 按下拍号行上的拍号点之后: 拖动选中的拍号点 (第 0 拍的除外)。按下的是第 0 拍的拍号点时不能拖。
/// 拖动同关键帧: 吸附看工具条的"吸附"开关 (Shift 反转), 吸附目标同关键帧 (网格、连音尺、关键帧、note、其他拍号点、游标……);
/// 不吸附时落到这一时刻生效的尺子的刻度上。拖到别的拍号点上时代替它 (同关键帧)。拖不到第 0 拍及以前。一步撤销。
/// 没拖动的拍号点保持拖动开始时的小节号和小节内的位置 (见 <see cref="MeterMap.Rearrange"/>), 拖动时就跟着移动。
/// 松开: 拖动过时游标跟到锚点的新位置 (按下时游标移到了它上面); 没拖动且按下时已和别的一起选中就只选它。
/// </summary>
internal sealed class MeterDragGesture : TimelineGesture
{
    private const string Description = "移动拍号点";

    /// <summary>拖动开始时的全部拍号点。</summary>
    private readonly IReadOnlyList<MeterPoint> _base;

    /// <summary>被拖动的拍号点 (选中的, 第 0 拍的除外)。</summary>
    private readonly List<MeterPoint> _items;

    private readonly MeterPoint? _anchor;
    private readonly double _anchorMs;

    /// <summary>按下的拍号点的时刻。</summary>
    private readonly TimeRef _pressTime;

    /// <summary>拖动时不跟着动的那部分选择 (第 0 拍的拍号点)。</summary>
    private readonly List<TimeRef> _keptSelection;

    /// <summary>松开时游标移到锚点的新位置。</summary>
    private readonly bool _movesPlayhead;

    /// <summary>没有拖动就松开时只选按下的那个。</summary>
    private readonly bool _collapse;

    /// <summary>锚点现在拖到的时刻。</summary>
    private TimeRef? _anchorTo;

    private bool _started;
    private Transaction? _tx;

    public MeterDragGesture(TimelineViewModel timeline, int index, bool collapseOnClick, bool movePlayhead, double pressX, double pressY)
        : base(timeline, TimelineSurface.Graph, pressX, pressY)
    {
        var points = timeline.Meters.Points;
        var selected = timeline.Selection.MeterPoints;
        _collapse = collapseOnClick;
        _movesPlayhead = movePlayhead;
        _base = points.ToList();
        _items = points.Where((p, i) => i > 0 && selected.Contains(p.Time)).ToList();
        _keptSelection = selected.Where(t => !_items.Any(p => p.Time == t)).ToList();
        _anchor = index > 0 ? points[index] : null;
        _pressTime = points[index].Time;
        _anchorMs = timeline.MeterMs(index);
    }

    public override void Move(double x, double y, InputModifiers mods)
    {
        if (!_started)
        {
            if (!PastThresholdX(x) || _anchor is null) return;
            Begin();
        }
        DragTo(x, T.Snapper.ShouldSnap(mods));
    }

    public override void Release(double x, double y, InputModifiers mods)
    {
        if (_started)
        {
            _tx?.Commit();
            if (_movesPlayhead && _anchorTo is { } to) T.Playhead.Ms = T.Grid.ClampTime(T.Rulers.ToMs(to));
        }
        else if (_collapse)
        {
            T.SelectOnlyMeter(_pressTime);
        }
    }

    /// <summary>取消: 选择放回拖动前的拍号点, 回滚。</summary>
    public override void Cancel()
    {
        if (_started)
        {
            var set = T.Selection.MeterSet;
            set.Clear();
            set.UnionWith(_keptSelection);
            set.UnionWith(_items.Select(p => p.Time));
        }
        _tx?.Rollback();
    }

    private void Begin()
    {
        _started = true;
        _tx = T.Session.BeginInteractiveEdit(Description);
        // 排除拖动的拍号点自己, 以及会跟着它们移动的小节线和拍号点 (第一个拖动的点之后的)
        var rulers = T.Rulers;
        var meters = T.Meters;
        double first = _items.Min(p => rulers.ToBeat(p.Time));
        var following = _base.Select((p, i) => (p, i)).Where(x => x.i > 0 && meters.BeatOf(x.i) > first + MeterMap.Epsilon).Select(x => x.p.Time);
        var exclude = _items.Select(p => p.Time).Concat(following)
            .Concat(T.OffGridBarLines().Where(t => t.Local > first - MeterMap.Epsilon)).ToList();
        SnapTargets = T.CollectSnapTargets(excludeTimes: exclude);
    }

    /// <summary>
    /// 拖到 <paramref name="x"/>: 从拖动开始时的拍号表算起 (经过别的拍号点时不会把它吃掉);
    /// 别的拍号点保持拖动开始时的小节号和小节内的位置 (拖动时就跟着移动)。
    /// </summary>
    private void DragTo(double x, bool snap)
    {
        if (_anchor is not { } anchor || _items.Count == 0) return;
        var rulers = T.Rulers;
        double ms = _anchorMs + T.XToMs(x) - PressTimeMs;
        // 抓着的吸附, 其余等量平移 (见 GroupTimeDrag)
        var times = _items.Select(p => p.Time).ToList();
        int grabbed = _items.FindIndex(p => ReferenceEquals(p, anchor));
        if (grabbed < 0)
        {
            // 按下的没有一起拖 (没选中): 仍按它算平移
            times.Add(anchor.Time);
            grabbed = times.Count - 1;
        }
        var placed = T.PlaceGroup(times, grabbed, ms, snap, SnapTargets, GroupDragSnap.Grabbed);
        var anchorTo = placed[grabbed];
        var moved = new List<MeterPoint>(_items.Count);
        for (int i = 0; i < _items.Count; i++)
        {
            // 第 0 拍是全曲的基础拍号: 拖不到它上面及以前
            if (!(rulers.ToBeat(placed[i]) > MeterMap.Epsilon)) return;
            moved.Add(_items[i] with { Time = placed[i] });
        }
        // 拖动的放在自己的时刻 (落到别的拍号点上时代替它), 别的拍号点跟着小节
        var meters = T.Meters;
        var points = meters.Rearrange(_items, moved, before: _base);
        var cmd = new SetMetersCommand(meters, points, Description);
        if (cmd.ChangesAnything) T.Session.Execute(cmd);
        _anchorTo = anchorTo;
        var selection = T.Selection;
        selection.MeterSet.Clear();
        selection.MeterSet.UnionWith(_keptSelection);
        selection.MeterSet.UnionWith(moved.Select(p => p.Time));
        selection.NotifyChanged();
    }
}
