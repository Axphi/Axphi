using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Services;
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

    /// <summary>吸附目标里的工作区端点和合成结尾 (拖动它们自己时排除)。</summary>
    [Flags]
    internal enum SnapEdges
    {
        None = 0,
        WorkAreaStart = 1,
        WorkAreaEnd = 2,
        CompositionEnd = 4,
    }

    /// <summary>
    /// 拖动时的额外吸附目标 (去重): 所有判定线 (包括折叠的、线组里的) 的全部关键帧 —— 属性行折叠、按 U / P 等只显示了部分属性时也算,
    /// note 属性的关键帧, 所有判定线的 note (打击时间与 Hold 结束) 和入点/出点, BPM 关键帧和拍号点 (谱面级的节奏点)、
    /// 不在最小单位上的小节线 (拍号点放在连音尺的刻度上之后, 后面的小节线不在网格上, 见 <see cref="OffGridBarLines"/>),
    /// 以及工作区两端和合成结尾 (它们彼此吸附, 游标也吸附它们)。
    /// 排除: <paramref name="excludeKeyframes"/> (按引用)、<paramref name="excludeLines"/> 的全部内容、<paramref name="excludeEdge"/> 指定的那一端、
    /// <paramref name="excludeNotes"/>、<paramref name="excludeEdges"/> (正在拖动的工作区端点 / 合成结尾)、
    /// <paramref name="excludeTimes"/> (每个扣掉一个目标, 例如正在拖动的拍号点)。
    /// <para>
    /// 谱面里的目标按谱面修改缓存 (<see cref="SnapTimeCounts"/>, 每个时刻有几个目标), 拖动开始时只按排除项扣掉计数:
    /// 大谱面 (十几万个关键帧和 note) 每次按下不用重新扫描。
    /// </para>
    /// </summary>
    internal List<TimeRef> CollectSnapTargets(IReadOnlySet<IKeyframe>? excludeKeyframes = null,
        IReadOnlySet<JudgeLine>? excludeLines = null, (JudgeLine Line, bool Start)? excludeEdge = null,
        IReadOnlySet<Note>? excludeNotes = null, SnapEdges excludeEdges = SnapEdges.None, IReadOnlyCollection<TimeRef>? excludeTimes = null)
    {
        var counts = SnapTimeCounts();
        Dictionary<TimeRef, int>? removed = null;
        void Remove(TimeRef t)
        {
            removed ??= [];
            removed[t] = removed.GetValueOrDefault(t) + 1;
        }

        if (excludeKeyframes is not null)
            foreach (var k in excludeKeyframes) Remove(k.Time);
        if (excludeLines is not null)
            foreach (var line in excludeLines) ForEachSnapTime(line, Remove);
        if (excludeEdge is var (edgeLine, isStart) && (isStart ? edgeLine.Start : edgeLine.End) is { } edgeTime) Remove(edgeTime);
        if (excludeNotes is not null)
            foreach (var n in excludeNotes) ForEachNoteTime(n, Remove);
        if (excludeTimes is not null)
            foreach (var t in excludeTimes) Remove(t);

        var list = new List<TimeRef>(counts.Count + 3);
        foreach (var (time, count) in counts)
            if (removed is null || count > removed.GetValueOrDefault(time)) list.Add(time);

        // 工作区两端、合成结尾 (没设置的端点就是合成开头 / 结尾, 网格和合成结尾已经包括了)
        var meta = Session.Metadata;
        void AddEdge(TimeRef t)
        {
            if (Rulers.Contains(t.Ruler) && !counts.ContainsKey(t) && !list.Contains(t)) list.Add(t);
        }
        if (!excludeEdges.HasFlag(SnapEdges.WorkAreaStart) && meta.WorkAreaStart is { } ws) AddEdge(ws);
        if (!excludeEdges.HasFlag(SnapEdges.WorkAreaEnd) && meta.WorkAreaEnd is { } we) AddEdge(we);
        if (!excludeEdges.HasFlag(SnapEdges.CompositionEnd)) AddEdge(Chart.Duration);
        return list;
    }

    /// <summary>谱面里的吸附目标: 时刻 → 有几个目标在这一时刻 (按谱面修改失效)。</summary>
    private (Dictionary<TimeRef, int> Counts, bool Illegal)? _snapCache;

    private Dictionary<TimeRef, int> SnapTimeCounts()
    {
        bool illegal = Chart.IsIllegalMode;
        if (_snapCache is { } c && c.Illegal == illegal) return c.Counts;
        var counts = new Dictionary<TimeRef, int>();
        void Add(TimeRef t) => counts[t] = counts.GetValueOrDefault(t) + 1;
        foreach (var k in Chart.TempoProperty.KeyframeList) Add(k.Time);
        foreach (var m in Meters.Points) Add(m.Time);
        foreach (var b in OffGridBarLines()) Add(b);
        foreach (var line in Chart.Lines) ForEachSnapTime(line, Add);
        _snapCache = (counts, illegal);
        return counts;
    }

    /// <summary>一条判定线上的全部吸附目标: 属性关键帧 (合法模式下隐藏的属性除外)、入点/出点、note 和 note 属性的关键帧。</summary>
    private void ForEachSnapTime(JudgeLine line, Action<TimeRef> add)
    {
        bool illegal = Chart.IsIllegalMode;
        foreach (var d in PropertyCatalog.Line)
            if (illegal || !d.IsIllegal)
                foreach (var k in d.Get(line).KeyframeList) add(k.Time);
        if (line.Start is { } s) add(s);
        if (line.End is { } e) add(e);
        foreach (var n in line.Notes)
        {
            ForEachNoteTime(n, add);
            foreach (var d in PropertyCatalog.Note)
            {
                if (!illegal && d.IsIllegal) continue;
                var prop = d.Get(n);
                if (prop.IsAnimated)
                    foreach (var k in prop.KeyframeList) add(k.Time);
            }
        }
    }

    /// <summary>note 的打击时间和 Hold 结束。</summary>
    private void ForEachNoteTime(Note n, Action<TimeRef> add)
    {
        add(n.HitTime);
        if (n.HoldEnd is { } he && n.JudgedKind(Rulers) == NoteKind.Hold) add(he);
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

    /// <summary>
    /// 设置父判定线 (null 为无)。会成环时忽略, 返回 false。
    /// 按设置 (<see cref="UserPreferences.ParentingBehavior"/>) 保持线在画面上不动或保留数值; <paramref name="invertPreference"/>
    /// (按住 Shift) 时反过来 (同 AE)。
    /// </summary>
    public bool SetParent(JudgeLine line, JudgeLine? parent, bool invertPreference = false)
    {
        if (!CanSetParent(line, parent)) return false;
        SetParents([line], parent, invertPreference);
        return true;
    }

    /// <summary>
    /// 把几条判定线的父级都设为 <paramref name="parent"/> (一步撤销)。父级自己、会成环的线、父级已经是它的线跳过。
    /// 保持位置时按游标时刻换算位置、缩放、旋转 (见 <see cref="ParentConversion"/>), 有无法完全保持的情况时发出
    /// <see cref="ParentWarningRaised"/>。返回改了几条线。
    /// </summary>
    public int SetParents(IEnumerable<JudgeLine> lines, JudgeLine? parent, bool invertPreference = false)
    {
        string? id = parent?.Id;
        var targets = lines.Distinct().Where(l => !ReferenceEquals(l, parent) && l.ParentId != id && CanSetParent(l, parent)).ToList();
        if (targets.Count == 0) return 0;
        bool keep = (Preferences.ParentingBehavior == ParentingBehavior.KeepPlacement) != invertPreference;
        var warnings = new List<string>();
        int changed = 0;
        using var tx = Session.BeginTransaction("设置父级");
        foreach (var line in targets)
        {
            // 前面的线换了父级不会让这条成环 (只会在它们本身之间), 稳妥起见再查一次
            if (!CanSetParent(line, parent)) continue;
            changed++;
            if (!keep)
            {
                Session.Execute(new SetParentCommand(line, id));
                continue;
            }
            // 依次换算: 每条线换父级时画面都不动, 所以后面的线看到的仍是原来的画面
            var plan = ParentConversion.Plan(Chart, line, id, Playhead.Ms);
            var reselect = plan.New is { } n
                ? LineTransformState.KeyframePairs(line, plan.Old, n).Where(x => IsSelected(new KeyframeRef(x.Property, x.From))).ToList()
                : [];
            Session.Execute(new SetParentCommand(line, id, plan.Old, plan.New));
            foreach (var (prop, _, to) in reselect) _selectedKeyframes.Add(new KeyframeRef(prop, to));
            string name = string.IsNullOrEmpty(line.Name) ? "判定线" : line.Name;
            warnings.AddRange(plan.Warnings.Select(w => $"{name}: {w}"));
        }
        tx.Commit();
        if (warnings.Count > 0)
        {
            LastParentWarning = "设置父级时无法完全保持位置:\n" + string.Join("\n", warnings);
            RaiseParentWarning(LastParentWarning);
        }
        else LastParentWarning = null;
        return changed;
    }

    /// <summary>最近一次设置父级的提示 (没有提示时为 null)。</summary>
    public string? LastParentWarning { get; private set; }

    /// <summary>
    /// 设置父级 (或删除父级时换算子线) 时无法完全保持位置 (属性表达式、关键帧表达式、锚点动画等), 请求视图提示用户。
    /// </summary>
    public event EventHandler<string>? ParentWarningRaised;

    private void RaiseParentWarning(string message) => ParentWarningRaised?.Invoke(this, message);

    /// <summary>
    /// 父级菜单里选择时是否按住了 Shift (视图在菜单项被点击前设置, 用一次就清掉): 按住时与设置相反 (同 AE)。
    /// </summary>
    public bool ParentMenuShift { get; set; }

    /// <summary>父级显示名 ("无" 或父判定线的名字)。</summary>
    public string ParentName(JudgeLine line) =>
        line.ParentId is { } id && Chart.FindLine(id) is { } p ? (string.IsNullOrEmpty(p.Name) ? "判定线" : p.Name) : "无";

    /// <summary>设置父级时作用的判定线 (同 AE): 这条线是选中的线之一时是所有选中的线, 否则只是它。</summary>
    private List<JudgeLine> ParentTargets(JudgeLine line) => IsLineSelected(line) ? SelectedLines.ToList() : [line];

    /// <summary>父级菜单: "无" + 其他判定线 (会成环的禁用), 当前父级打勾。选中多条线时对所有选中的线生效。</summary>
    public IReadOnlyList<TimelineAction> ParentChoices(JudgeLine line)
    {
        void Choose(JudgeLine? parent)
        {
            bool shift = ParentMenuShift;
            ParentMenuShift = false;
            SetParents(ParentTargets(line), parent, shift);
        }
        var list = new List<TimelineAction> { new("无", () => Choose(null), true, line.ParentId is null) };
        foreach (var other in Chart.Lines)
        {
            if (ReferenceEquals(other, line)) continue;
            var target = other;
            list.Add(new(string.IsNullOrEmpty(other.Name) ? "判定线" : other.Name, () => Choose(target),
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

    // ================= Hold 尾部 (实时模式) =================

    /// <summary>速度行上显示 Hold 尾部开关: 只在实时模式 (积分模式下 Hold 的长度本来就不随流速变化)。</summary>
    public static bool ShowsHoldTail(PropertyRow row) => IsSpeedModeRow(row) && row.Owner!.SpeedMode == SpeedMode.Realtime;

    /// <summary>开关上的文字。</summary>
    public static string HoldTailName(HoldTailMode mode) => mode == HoldTailMode.Varying ? "尾变化" : "尾不变";

    /// <summary>开关的提示 (说明两种设置, 当前是哪一种)。</summary>
    public static string HoldTailTooltip(HoldTailMode mode) =>
        (mode == HoldTailMode.Varying ? "Hold 尾部: 变化 (单击改成不变)" : "Hold 尾部: 不变 (单击改成变化)") + "\n"
        + "不变: Hold 的长度在被打到之前固定不变 (= 从被打到到结束这段时间里线速的累积), 按住时剩下的部分按当前线速消耗, 结束时正好消耗完。和导出的官谱一模一样。\n"
        + "变化: Hold 的长度跟着当前流速一起伸缩。官谱做不到, 导出官谱时会提示, 并按\"不变\"导出。";

    /// <summary>切换判定线的 Hold 尾部 (不变 / 变化)。</summary>
    public void ToggleHoldTail(JudgeLine line)
    {
        var next = line.HoldTail == HoldTailMode.Varying ? HoldTailMode.Fixed : HoldTailMode.Varying;
        Session.Execute(new SetValueCommand<HoldTailMode>("切换 Hold 尾部", line, "holdTail", v => line.HoldTail = v, line.HoldTail, next));
    }
}
