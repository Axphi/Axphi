using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.Timeline;

/// <summary>图层条上的位置: 主体 (整体移动) 或两端 (修剪入点/出点)。</summary>
public enum LayerBarZone
{
    None,
    Body,
    StartEdge,
    EndEdge,
}

/// <summary>时间线: 图层条 (移动、修剪)、父级、流速模式、拖动时的额外吸附目标。</summary>
public sealed partial class TimelineViewModel
{
    /// <summary>图层条两端可拖动修剪的宽度 (像素, 单侧)。</summary>
    public const double BarEdgeWidth = 6;

    private List<(JudgeLine Line, TimeRef? Start, TimeRef? End)> _layerLines = [];
    private List<(Note Note, TimeRef Hit, TimeRef? End)> _layerNotes = [];
    private JudgeLine? _layerAnchor;
    private JudgeLine? _trimLine;
    private bool _trimStart;
    private double _trimOriginMs;
    private List<TimeRef>? _snapTargets;
    private bool _parentMenuPending;

    /// <summary>父级关联器拖动中: 起点行中心 (内容坐标 y) 与当前指针 (视图坐标)。</summary>
    public (double FromY, double X, double Y)? PickWhip { get; private set; }

    /// <summary>请求视图在判定线行的父级列弹出父级菜单 (<see cref="ParentChoices"/>)。</summary>
    public event EventHandler<LineRow>? ParentMenuRequested;

    // ================= 图层条 =================

    /// <summary>
    /// 图层条在时间线上的可拖动两端 (毫秒)。无限的一端: 入点按 0、出点按合成结尾处理 (拖动后变为有限)。
    /// </summary>
    public (double Start, double End) EdgesOf(JudgeLine line) =>
        (line.Start is { } s ? Rulers.ToMs(s) : 0, line.End is { } e ? Rulers.ToMs(e) : DurationMs);

    public LayerBarZone HitTestLayerBar(LineRow row, double x)
    {
        var (s, e) = SpanOf(row.Line);
        var (es, ee) = EdgesOf(row.Line);
        double ds = Math.Abs(MsToX(es) - x), de = Math.Abs(MsToX(ee) - x);
        bool nearStart = ds <= BarEdgeWidth, nearEnd = de <= BarEdgeWidth;
        if (nearStart && (!nearEnd || ds <= de)) return LayerBarZone.StartEdge;
        if (nearEnd) return LayerBarZone.EndEdge;
        return x >= MsToX(s) && x <= MsToX(e) ? LayerBarZone.Body : LayerBarZone.None;
    }

    /// <summary>按在图层条上: 准备移动或修剪。返回 false 表示没按在图层条上 (或双击主体, 交给原来的展开/折叠)。</summary>
    private bool TryBeginLayerBarDrag(LineRow row, double x, bool add, int clickCount)
    {
        var zone = HitTestLayerBar(row, x);
        if (zone == LayerBarZone.None) return false;
        if (clickCount >= 2)
        {
            if (zone == LayerBarZone.Body) return false;
            ResetLineEdge(row.Line, zone == LayerBarZone.StartEdge);
            return true;
        }

        if (add || !IsSelected(row)) SelectRow(row, false, add);
        if (!add) ClearKeyframeSelection();
        var line = row.Line;
        if (zone == LayerBarZone.Body)
        {
            // 拖动的是选中的判定线之一时整体移动所有选中的判定线
            var lines = IsLineSelected(line) ? SelectedLines.ToList() : [line];
            _layerLines = lines.Select(l => (l, l.Start, l.End)).ToList();
            _layerNotes = lines.SelectMany(l => l.Notes).Select(n => (n, n.HitTime, n.HoldEnd)).ToList();
            _dragItems = lines.SelectMany(AllProperties)
                .SelectMany(p => p.KeyframeList.Select(k => new DragItem(p, k)))
                .ToList();
            _layerAnchor = line;
            _snapTargets = CollectSnapTargets(excludeLines: lines.ToHashSet<JudgeLine>(ReferenceEqualityComparer.Instance));
            _drag = DragKind.PendingLayerMove;
        }
        else
        {
            _trimLine = line;
            _trimStart = zone == LayerBarZone.StartEdge;
            var (es, ee) = EdgesOf(line);
            _trimOriginMs = _trimStart ? es : ee;
            _snapTargets = CollectSnapTargets(excludeEdge: (line, _trimStart));
            _drag = DragKind.PendingTrim;
        }
        return true;
    }

    /// <summary>判定线及其所有 note 的全部可动画属性 (不论当前是否可见)。</summary>
    private static IEnumerable<IAnimatedProperty> AllProperties(JudgeLine line) =>
        PropertyCatalog.Line.Select(d => d.Get(line))
            .Concat(line.Notes.SelectMany(n => PropertyCatalog.Note.Select(d => d.Get(n))));

    /// <summary>
    /// 把被拖动的判定线整体平移到指针处。吸附时按锚点判定线的入点或出点 (取离吸附目标较近的一端);
    /// 两端都无限时按按下处的时刻。其余时间都按 <see cref="Snapper.Shift"/> 等量平移。
    /// </summary>
    private void MoveLayersTo(double x, bool snap)
    {
        if (_layerAnchor is null) return;
        double delta = XToMs(x) - _pressTimeMs;
        var anchor = _layerLines.First(l => ReferenceEquals(l.Line, _layerAnchor));
        TimeRef? anchorStart = anchor.Start, anchorEnd = anchor.End;

        TimeRef anchorFrom = anchorStart ?? anchorEnd ?? Snapper.Place(_pressTimeMs, Rulers);
        TimeRef anchorTo = Snapper.Place(Rulers.ToMs(anchorFrom) + delta, Rulers);
        if (snap)
        {
            double best = double.PositiveInfinity;
            foreach (var edge in new[] { anchorStart, anchorEnd, anchorStart is null && anchorEnd is null ? anchorFrom : (TimeRef?)null })
            {
                if (edge is not { } from) continue;
                if (Snapper.TrySnap(Rulers.ToMs(from) + delta, Rulers, PxPerMs, out var to, out double dist, Playhead.Ms, targets: _snapTargets)
                    && dist < best)
                {
                    best = dist;
                    anchorFrom = from;
                    anchorTo = to;
                }
            }
        }

        TimeRef Shift(TimeRef t) => Snapper.Shift(t, anchorFrom, anchorTo, Rulers);

        var spans = _layerLines.Select(l => (l.Line, l.Start is { } s ? Shift(s) : (TimeRef?)null, l.End is { } e ? Shift(e) : (TimeRef?)null)).ToList();
        var changes = new List<KeyframeChange>();
        foreach (var d in _dragItems)
        {
            var nk = d.Current.WithTime(d.Property.CoerceTime(Shift(d.Original.Time)));
            changes.Add(new KeyframeChange(d.Property, d.Current, nk));
            ReplaceSelected(d.Property, d.Current, nk);
            d.Current = nk;
        }
        var notes = _layerNotes.Select(n => (n.Note, Shift(n.Hit), n.End is { } e ? Shift(e) : (TimeRef?)null)).ToList();

        const string desc = "移动图层";
        Session.Execute(new LineTimingCommand(desc, spans,
            changes.Count > 0 ? new KeyframesCommand(desc, changes, "layer-move") : null,
            notes.Count > 0 ? new SetNoteTimesCommand(notes, desc) : null));
    }

    /// <summary>修剪入点/出点到指针处 (不能越过另一端)。</summary>
    private void TrimTo(double x, bool snap)
    {
        if (_trimLine is not { } line) return;
        double ms = _trimOriginMs + XToMs(x) - _pressTimeMs;
        var to = snap ? Snapper.Snap(ms, Rulers, PxPerMs, Playhead.Ms, targets: _snapTargets) : Snapper.Place(ms, Rulers);

        // 至少留 1 像素
        double minLen = 1 / PxPerMs;
        if (_trimStart && line.End is { } end && Rulers.ToMs(to) > Rulers.ToMs(end) - minLen)
            to = Snapper.Place(Rulers.ToMs(end) - minLen, Rulers, -1);
        if (!_trimStart && line.Start is { } start && Rulers.ToMs(to) < Rulers.ToMs(start) + minLen)
            to = Snapper.Place(Rulers.ToMs(start) + minLen, Rulers, +1);

        SetLineEdge(line, _trimStart, to);
    }

    private void SetLineEdge(JudgeLine line, bool start, TimeRef? value)
    {
        var old = start ? line.Start : line.End;
        if (old == value) return;
        Session.Execute(start
            ? new SetValueCommand<TimeRef?>("修改入点", line, "start", v => line.Start = v, old, value)
            : new SetValueCommand<TimeRef?>("修改出点", line, "end", v => line.End = v, old, value));
    }

    /// <summary>把入点或出点恢复为无限 (从头开始 / 持续到结尾)。</summary>
    public void ResetLineEdge(JudgeLine line, bool start) => SetLineEdge(line, start, null);

    // ================= 修剪 / 移动到游标 (同 AE 的快捷键) =================

    /// <summary>Alt+[: 选中判定线的入点修剪到游标处 (同 AE)。游标在出点或之后的线不改。一步撤销。</summary>
    [RelayCommand]
    private void TrimInToPlayhead() => TrimSelectedToPlayhead(start: true);

    /// <summary>Alt+]: 选中判定线的出点修剪到游标处 (同 AE)。游标在入点或之前的线不改。一步撤销。</summary>
    [RelayCommand]
    private void TrimOutToPlayhead() => TrimSelectedToPlayhead(start: false);

    private void TrimSelectedToPlayhead(bool start)
    {
        var lines = SelectedLines.ToList();
        if (lines.Count == 0) return;
        var to = PlayheadTimeRef();
        double ms = Rulers.ToMs(to);
        using var tx = Session.BeginTransaction(start ? "修剪入点" : "修剪出点");
        foreach (var line in lines)
        {
            var (es, ee) = EdgesOf(line);
            if (start ? ms >= ee : ms <= es) continue; // 不能越过另一端
            SetLineEdge(line, start, to);
        }
        tx.Commit();
    }

    /// <summary>[: 移动选中的判定线, 使入点落在游标处 (同 AE); 关键帧、note 一起平移。入点无限的线按 0 算, 移动后入点变为游标处。</summary>
    [RelayCommand]
    private void MoveInToPlayhead() => MoveSelectedToPlayhead(start: true);

    /// <summary>]: 移动选中的判定线, 使出点落在游标处 (同 AE); 出点无限的线按合成结尾算, 移动后出点变为游标处。</summary>
    [RelayCommand]
    private void MoveOutToPlayhead() => MoveSelectedToPlayhead(start: false);

    private void MoveSelectedToPlayhead(bool start)
    {
        var lines = SelectedLines.ToList();
        if (lines.Count == 0) return;
        var to = PlayheadTimeRef();
        const string desc = "移动图层";
        using var tx = Session.BeginTransaction(desc);
        foreach (var line in lines)
        {
            var from = (start ? line.Start : line.End) ?? Snapper.Place(start ? 0 : DurationMs, Rulers);
            if (Math.Abs(Rulers.ToMs(from) - Rulers.ToMs(to)) < 1e-9) continue;
            TimeRef Shift(TimeRef t) => Snapper.Shift(t, from, to, Rulers);

            // 被移动的那一端无限时变为游标处; 另一端无限时仍然无限
            TimeRef? newStart = line.Start is { } s ? Shift(s) : start ? to : null;
            TimeRef? newEnd = line.End is { } e ? Shift(e) : start ? null : to;
            var changes = new List<KeyframeChange>();
            foreach (var p in AllProperties(line))
                foreach (var k in p.KeyframeList.ToList())
                {
                    var nk = k.WithTime(p.CoerceTime(Shift(k.Time)));
                    changes.Add(new KeyframeChange(p, k, nk));
                    ReplaceSelected(p, k, nk);
                }
            var notes = line.Notes.Select(n => (n, Shift(n.HitTime), n.HoldEnd is { } he ? Shift(he) : (TimeRef?)null)).ToList();
            Session.Execute(new LineTimingCommand(desc, [(line, newStart, newEnd)],
                changes.Count > 0 ? new KeyframesCommand(desc, changes) : null,
                notes.Count > 0 ? new SetNoteTimesCommand(notes, desc) : null));
        }
        tx.Commit();
    }

    // ================= 吸附目标 =================

    /// <summary>
    /// 拖动时的额外吸附目标: 可见属性行上的关键帧, 可见判定线的 note (打击时间与 Hold 结束) 和入点/出点,
    /// 以及 BPM 关键帧和拍号点 (谱面级的节奏点, 音频行折叠、看不到这两行时也吸附, 同以前它们总是显示时一样)。
    /// 排除: <paramref name="excludeKeyframes"/> (按引用)、<paramref name="excludeLines"/> 的全部内容、<paramref name="excludeEdge"/> 指定的那一端。
    /// </summary>
    internal List<TimeRef> CollectSnapTargets(IReadOnlySet<IKeyframe>? excludeKeyframes = null,
        IReadOnlySet<JudgeLine>? excludeLines = null, (JudgeLine Line, bool Start)? excludeEdge = null,
        IReadOnlySet<Note>? excludeNotes = null)
    {
        var list = new List<TimeRef>();
        foreach (var k in Chart.TempoProperty.KeyframeList)
            if (excludeKeyframes?.Contains(k) != true) list.Add(k.Time);
        foreach (var m in Meters.Points) list.Add(TimeRef.Beat(m.Beat));
        foreach (var row in Rows)
        {
            switch (row)
            {
                case PropertyRow { Owner: null }:
                    break; // BPM: 上面已经加过
                case PropertyRow p when excludeLines?.Contains(p.Owner!) != true:
                    foreach (var k in p.Property.KeyframeList)
                        if (excludeKeyframes?.Contains(k) != true) list.Add(k.Time);
                    break;
                case LineRow l when excludeLines?.Contains(l.Line) != true:
                    var line = l.Line;
                    bool skipStart = excludeEdge is { } x1 && ReferenceEquals(x1.Line, line) && x1.Start;
                    bool skipEnd = excludeEdge is { } x2 && ReferenceEquals(x2.Line, line) && !x2.Start;
                    if (line.Start is { } s && !skipStart) list.Add(s);
                    if (line.End is { } e && !skipEnd) list.Add(e);
                    foreach (var n in line.Notes)
                    {
                        if (excludeNotes?.Contains(n) == true) continue;
                        list.Add(n.HitTime);
                        if (n.HoldEnd is { } he && n.JudgedKind(Rulers) == NoteKind.Hold) list.Add(he);
                    }
                    break;
            }
        }
        return list;
    }

    // ================= 父级 =================

    /// <summary>视图 y 处的行所属的判定线 (判定线行、它的属性行、note 行)。</summary>
    public JudgeLine? LineAtY(double y) => RowAtY(y) switch
    {
        LineRow l => l.Line,
        PropertyRow { Owner: { } o } => o,
        ExpressionRow { PropertyRow.Owner: { } eo } => eo,
        NoteRow n => n.Line,
        _ => null,
    };

    /// <summary>设为父级后是否成环 (包括设为自己)。</summary>
    public bool CanSetParent(JudgeLine line, JudgeLine? parent)
    {
        if (parent is null) return true;
        var seen = new HashSet<string>();
        for (var p = parent; p is not null; p = p.ParentId is { } id ? Chart.FindLine(id) : null)
        {
            if (p.Id == line.Id || !seen.Add(p.Id)) return false;
        }
        return true;
    }

    /// <summary>设置父判定线 (null 为无)。会成环时忽略, 返回 false。</summary>
    public bool SetParent(JudgeLine line, JudgeLine? parent)
    {
        if (!CanSetParent(line, parent)) return false;
        string? id = parent?.Id;
        if (line.ParentId == id) return true;
        Session.Execute(new SetValueCommand<string?>("设置父级", line, "parent", v => line.ParentId = v, line.ParentId, id));
        return true;
    }

    /// <summary>父级显示名 ("无" 或父判定线的名字)。</summary>
    public string ParentName(JudgeLine line) =>
        line.ParentId is { } id && Chart.FindLine(id) is { } p ? (string.IsNullOrEmpty(p.Name) ? "判定线" : p.Name) : "无";

    /// <summary>父级菜单: "无" + 其他判定线 (会成环的禁用), 当前父级打勾。</summary>
    public IReadOnlyList<TimelineAction> ParentChoices(JudgeLine line)
    {
        var list = new List<TimelineAction> { new("无", () => SetParent(line, null), true, line.ParentId is null) };
        foreach (var other in Chart.Lines)
        {
            if (ReferenceEquals(other, line)) continue;
            var target = other;
            list.Add(new(string.IsNullOrEmpty(other.Name) ? "判定线" : other.Name, () => SetParent(line, target),
                CanSetParent(line, other), line.ParentId == other.Id));
        }
        return list;
    }

    // ================= 流速模式 =================

    /// <summary>判定线的速度属性行 (轨道头上显示流速模式开关)。</summary>
    public static bool IsSpeedModeRow(PropertyRow row) => row is { Id: "speed", Owner: not null, NoteOwner: null };

    public static string SpeedModeName(SpeedMode mode) => mode == SpeedMode.Integral ? "积分" : "实时";

    /// <summary>切换判定线的流速模式 (积分 / 实时)。</summary>
    public void ToggleSpeedMode(JudgeLine line)
    {
        var next = line.SpeedMode == SpeedMode.Integral ? SpeedMode.Realtime : SpeedMode.Integral;
        Session.Execute(new SetValueCommand<SpeedMode>("切换流速模式", line, "speedMode", v => line.SpeedMode = v, line.SpeedMode, next));
    }
}
