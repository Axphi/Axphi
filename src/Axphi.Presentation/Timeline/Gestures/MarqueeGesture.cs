using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Input;

namespace Axphi.Presentation.Timeline.Gestures;

/// <summary>
/// 关键帧区域空白处拖出的框选 (同 AE): 起点固定在内容坐标 (时刻 + 内容 y) 上, 另一角跟着指针;
/// 框选中滚动 (滚轮、自动滚动、缩放) 时框随内容伸缩, 画出来的框始终就是选中的范围。
/// 选中框里的关键帧 (连同所在图层)、拍号点和 note; Ctrl / Shift 时加在按下时的选择上。
/// 不按修饰键单击 (按下后没有拖动) 空白处: 松开时取消选中图层 (同 AE; 关键帧和 note 在按下时已经取消)。
/// </summary>
internal sealed class MarqueeGesture : TimelineGesture
{
    private readonly double _anchorMs, _anchorY;
    private readonly HashSet<KeyframeRef> _keyframeBase;
    private readonly HashSet<TimeRef> _meterBase;
    private readonly List<TrackNode> _nodeBase;
    private readonly HashSet<Note> _noteBase;
    private readonly bool _additive;
    private bool _touchedNotes;
    private double _x, _y;

    /// <param name="additive">Ctrl / Shift: 加在按下时的选择上 (在清掉选择之前构造)。</param>
    public MarqueeGesture(TimelineViewModel timeline, bool additive, double pressX, double pressY)
        : base(timeline, TimelineSurface.Graph, pressX, pressY)
    {
        var selection = timeline.Selection;
        _additive = additive;
        _keyframeBase = additive ? [.. selection.Keyframes] : [];
        _meterBase = additive ? [.. selection.MeterPoints] : [];
        _nodeBase = [.. selection.Nodes];
        _noteBase = additive ? timeline.Notes.Items.ToHashSet<Note>(ReferenceEqualityComparer.Instance) : new(ReferenceEqualityComparer.Instance);
        _anchorMs = timeline.XToMs(pressX);
        _anchorY = pressY + timeline.ScrollY;
        _x = pressX;
        _y = pressY;
    }

    public override bool FollowsPointer => true;

    public override bool ScrollsVertically => true;

    public override bool RepositionsOnModifiers => false;

    /// <summary>框 (视图坐标)。</summary>
    public (double X0, double Y0, double X1, double Y1) Rect => (T.MsToX(_anchorMs), _anchorY - T.ScrollY, _x, _y);

    /// <summary>指针离开按下处超过这么多像素才算拖动 (框选); 没超过就松开算单击。</summary>
    private const double ClickSlop = 3;

    private bool _dragged;

    public override void Move(double x, double y, InputModifiers mods)
    {
        _x = x;
        _y = y;
        if (Math.Abs(x - PressX) > ClickSlop || Math.Abs(y - PressY) > ClickSlop) _dragged = true;
        UpdateSelection();
        T.Invalidate();
    }

    public override void Release(double x, double y, InputModifiers mods)
    {
        if (!_dragged && !_additive) T.DeselectAll();
    }

    /// <summary>框选范围 (内容坐标): 时刻区间和内容 y 区间。由固定的起点和指针当前位置算出。</summary>
    private (double MsA, double MsB, double Top, double Bottom) ContentRect()
    {
        double ms = T.XToMs(_x), cy = _y + T.ScrollY;
        return (Math.Min(_anchorMs, ms), Math.Max(_anchorMs, ms), Math.Min(_anchorY, cy), Math.Max(_anchorY, cy));
    }

    private void UpdateSelection()
    {
        var selection = T.Selection;
        var (msA, msB, top, bottom) = ContentRect();
        const double reach = TimelineViewModel.MarqueeKeyframeReach;
        double reachMs = reach / T.PxPerMs;
        selection.KeyframeSet.Clear();
        selection.KeyframeSet.UnionWith(_keyframeBase);
        var owners = new HashSet<JudgeLine>(ReferenceEqualityComparer.Instance);
        foreach (var row in T.Rows.OfType<PropertyRow>())
        {
            // 关键帧画在行的中线上: 框碰到菱形 (中心 ± 半径) 才算
            double cy = row.Top + row.Height / 2;
            if (cy + reach < top || cy - reach > bottom) continue;
            var (kfs, times) = T.KeyframesOf(row);
            for (int i = 0; i < times.Count; i++)
            {
                if (times[i] < msA - reachMs || times[i] > msB + reachMs) continue;
                selection.KeyframeSet.Add(new KeyframeRef(row.Property, kfs[i]));
                if (row.Owner is { } o) owners.Add(o);
            }
        }
        // 框到的关键帧所在的图层也选中 (同 AE); 一个都没框到时保持按下时的图层选择
        selection.NodeSet.Clear();
        selection.NodeSet.UnionWith(_nodeBase);
        if (owners.Count > 0) selection.SelectOwnerLayers(owners, _additive ? _nodeBase : []);
        UpdateMeters(msA, msB, top, bottom);
        selection.NotifyChanged();
        UpdateNotes(msA, msB, top, bottom);
    }

    /// <summary>框选时把范围内的拍号点也选上 (拍号行在框选的纵向范围内时)。</summary>
    private void UpdateMeters(double msA, double msB, double top, double bottom)
    {
        var set = T.Selection.MeterSet;
        set.Clear();
        set.UnionWith(_meterBase);
        if (T.Rows.OfType<MeterRow>().FirstOrDefault() is not { } row || row.Bottom < top || row.Top > bottom) return;
        var points = T.Meters.Points;
        for (int i = 0; i < points.Count; i++)
        {
            double ms = T.MeterMs(i);
            if (ms >= msA && ms <= msB) set.Add(points[i].Time);
        }
    }

    /// <summary>
    /// 框选覆盖到 note 行时选中框内的 note (分道时要碰到 note 所在的道, 收起的簇按整行); 没碰到 note 行时不动 note 的选择。
    /// </summary>
    private void UpdateNotes(double msA, double msB, double top, double bottom)
    {
        var picked = new HashSet<Note>(_noteBase, ReferenceEqualityComparer.Instance);
        bool touched = false;
        foreach (var row in T.Rows.OfType<NoteRow>())
        {
            if (row.Bottom < top || row.Top > bottom) continue;
            touched = true;
            foreach (var s in T.NoteSpansOf(row.Line))
            {
                if (s.HitMs < msA || s.HitMs > msB) continue;
                var (off, h) = TimelineViewModel.NoteBand(row, s);
                if (row.Top + off <= bottom && row.Top + off + h >= top) picked.Add(s.Note);
            }
        }
        if (!touched && !_touchedNotes) return;
        _touchedNotes = true;
        T.Selection.SelectNotesAlongsideKeyframes(picked, _additive); // 框到的关键帧保留
    }
}
