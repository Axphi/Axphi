using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Editing;

/// <summary>
/// 编辑器里选中了什么 (单例服务; 时间线、预览、判定线编辑区、缓动面板、剪贴板、主窗口共用):
/// 关键帧、图层 / 线组、属性 (轨道头上单击属性名)、拍号点、尺子道里的尺子, 以及 note (<see cref="NoteSelection"/>)。
/// <list type="bullet">
/// <item>关键帧是不可变记录, 改值、时间、缓动都换成新对象: 撤销栈里的命令每次生效 (执行、撤销、重做、回滚), 都按命令列出的
/// 旧 → 新 (<see cref="KeyframeReplacements"/>) 把选中的关键帧换过去, 撤销时换回来。改关键帧的地方不用自己管选择,
/// 撤销 / 重做后选中的仍是对应的关键帧。</item>
/// <item>谱面变了以后去掉已经不在谱面里的东西 (删除、撤销添加之后)。</item>
/// <item>note 和关键帧是同等的选择对象: 不按修饰键选中新的 note 时取消选中关键帧, 反之亦然 (见 <see cref="DropNotesForNewKeyframes"/>)。</item>
/// <item>选了别的东西 (<see cref="NotifyChanged"/>、选中 note) 时取消尺子的选中: Delete / X 删的是新选中的东西。</item>
/// </list>
/// 公开的修改方法一次改完并发出 <see cref="Changed"/>; internal 的集合 (<see cref="KeyframeSet"/> 等) 给时间线的手势逐个修改,
/// 不发通知, 改完由调用方调用 <see cref="NotifyChanged"/>。
/// </summary>
public sealed class SelectionService
{
    private readonly DocumentSession _session;
    private readonly HashSet<KeyframeRef> _keyframes = [];
    private readonly HashSet<TrackNode> _nodes = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<IAnimatedProperty> _properties = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<TimeRef> _meters = [];
    private HashSet<Note> _knownNotes = new(ReferenceEqualityComparer.Instance);
    private RulerId? _ruler;

    /// <summary>正在框选关键帧和 note: 这时选中新的 note 不取消选中关键帧 (见 <see cref="SelectNotesAlongsideKeyframes"/>)。</summary>
    private bool _mixed;

    public SelectionService(DocumentSession session, NoteSelection notes)
    {
        _session = session;
        Notes = notes;
        session.CommandApplied += (_, e) => RemapKeyframes(e.Command, e.Direction);
        session.ChartChanged += (_, _) => Prune();
        session.DocumentReplaced += (_, _) => Reset();
        notes.Changed += (_, e) =>
        {
            if (notes.Count > 0) SelectRuler(null);
            DropKeyframesForNewNotes(e is NoteSelectionChangedEventArgs { IsAdditive: true });
        };
    }

    private Chart Chart => _session.Chart;

    /// <summary>选中的 note (预览、判定线编辑区、时间线共用)。</summary>
    public NoteSelection Notes { get; }

    /// <summary>选择变了 (不含 note 的, 那个看 <see cref="NoteSelection.Changed"/>; 不含尺子的, 看 <see cref="RulerChanged"/>)。</summary>
    public event EventHandler? Changed;

    /// <summary>一批修改之后发出 <see cref="Changed"/> (同时取消尺子的选中: 选了别的东西)。</summary>
    public void NotifyChanged()
    {
        SelectRuler(null);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // ================= 关键帧 =================

    public IReadOnlyCollection<KeyframeRef> Keyframes => _keyframes;

    public bool IsSelected(KeyframeRef k) => _keyframes.Contains(k);

    /// <summary>选中的关键帧 (时间线的手势直接修改, 不发通知)。</summary>
    internal HashSet<KeyframeRef> KeyframeSet => _keyframes;

    /// <summary>只选中这些关键帧 (粘贴关键帧之后等); 拍号点 (和关键帧一起选择) 取消选中。</summary>
    public void SelectKeyframes(IEnumerable<KeyframeRef> keyframes)
    {
        _keyframes.Clear();
        _meters.Clear();
        _keyframes.UnionWith(keyframes);
        NotifyChanged();
    }

    /// <summary>取消选中所有关键帧 (连同拍号点, 它们和关键帧一起选择)。</summary>
    public void ClearKeyframes()
    {
        if (_keyframes.Count == 0 && _meters.Count == 0) return;
        _keyframes.Clear();
        _meters.Clear();
        NotifyChanged();
    }

    /// <summary>命令生效后把选中的关键帧换成对应的新关键帧 (撤销时换回旧的)。不发通知 (之后的 <see cref="DocumentSession.ChartChanged"/> 让大家刷新)。</summary>
    private void RemapKeyframes(IUndoableCommand command, HistoryDirection direction)
    {
        if (_keyframes.Count == 0) return;
        foreach (var (property, from, to) in KeyframeReplacements.Of(command, direction))
            if (_keyframes.Remove(new KeyframeRef(property, from)))
                _keyframes.Add(new KeyframeRef(property, to));
    }

    // ================= 拍号点 =================

    /// <summary>选中的拍号点 (按时刻记: 整理后同一时刻只有一个拍号点)。和关键帧一起选择、一起删除。</summary>
    public IReadOnlyCollection<TimeRef> MeterPoints => _meters;

    /// <summary>选中的拍号点 (时间线的手势直接修改, 不发通知)。</summary>
    internal HashSet<TimeRef> MeterSet => _meters;

    // ================= 图层 =================

    /// <summary>选中的图层 / 线组。</summary>
    public IReadOnlyCollection<TrackNode> Nodes => _nodes;

    public bool IsSelected(TrackNode node) => _nodes.Contains(node);

    /// <summary>选中的图层 / 线组 (时间线的手势直接修改, 不发通知)。</summary>
    internal HashSet<TrackNode> NodeSet => _nodes;

    /// <summary>Shift 范围选择的起点 (最近一次单独点选或加选的图层 / 线组)。</summary>
    public TrackNode? RangeAnchor { get; internal set; }

    /// <summary>选中的判定线 (时间线、预览共用的图层选择), 按判定线列表顺序; 包括折叠在线组里的。</summary>
    public IEnumerable<JudgeLine> Lines =>
        Chart.Lines.Where(l => Chart.Layout.FindTrack(l.Id) is { } t && _nodes.Contains(t));

    /// <summary>选中的判定线, 按时间线上的叠放顺序 (从上到下)。粘贴多个图层的关键帧时按这个顺序对应。</summary>
    public IReadOnlyList<JudgeLine> LinesInStackOrder() =>
        Chart.Layout.Descendants().OfType<LineTrack>().Where(_nodes.Contains)
            .Select(t => Chart.FindLine(t.LineId)).OfType<JudgeLine>().ToList();

    public bool IsLineSelected(JudgeLine line) =>
        Chart.Layout.FindTrack(line.Id) is { } t && _nodes.Contains(t);

    /// <summary>选中的节点里, 祖先没被选中的那些 (按显示顺序)。</summary>
    public List<TrackNode> TopLevelNodes()
    {
        var ordered = Chart.Layout.Descendants().Where(_nodes.Contains).ToList();
        return ordered.Where(n => !Ancestors(n).Any(_nodes.Contains)).ToList();
    }

    internal static IEnumerable<TrackNode> Ancestors(TrackNode n)
    {
        for (var p = n.Parent; p is not null; p = p.Parent) yield return p;
    }

    /// <summary>选中判定线 (预览里点击)。<paramref name="toggle"/> 为 true 时切换它的选中状态, 否则只选它 (连同取消选中属性)。</summary>
    public void SelectLine(JudgeLine line, bool toggle)
    {
        if (Chart.Layout.FindTrack(line.Id) is not { } track) return;
        if (toggle)
        {
            if (!_nodes.Remove(track)) _nodes.Add(track);
        }
        else
        {
            if (_nodes.Count == 1 && _nodes.Contains(track) && _properties.Count == 0) return;
            _nodes.Clear();
            _nodes.Add(track);
            _properties.Clear();
        }
        RangeAnchor = track;
        NotifyChanged();
    }

    /// <summary>只选中这些判定线 (粘贴关键帧之后: 关键帧所在的图层)。不改关键帧和属性的选择。</summary>
    public void SelectLayersOf(IEnumerable<JudgeLine> lines)
    {
        _nodes.Clear();
        SelectOwnerLayers(lines, []);
        NotifyChanged();
    }

    /// <summary>只选中这些图层/线组 (粘贴、复制图层、新建之后)。</summary>
    public void SelectNodes(IEnumerable<TrackNode> nodes)
    {
        _nodes.Clear();
        RangeAnchor = null;
        foreach (var n in nodes)
        {
            _nodes.Add(n);
            RangeAnchor = n;
        }
        NotifyChanged();
    }

    /// <summary>取消选中图层 (连同属性)。</summary>
    public void ClearLayers()
    {
        if (_nodes.Count == 0 && _properties.Count == 0) return;
        _nodes.Clear();
        _properties.Clear();
        NotifyChanged();
    }

    /// <summary>
    /// 选中关键帧时也选中它们所在的图层 (同 AE): 图层选择 = <paramref name="baseNodes"/> ∪ 这些判定线; 范围选择的起点是最后一条。
    /// 一条都不在谱面里时什么都不改。不发通知 (调用方随后统一发)。
    /// </summary>
    internal void SelectOwnerLayers(IEnumerable<JudgeLine> lines, IReadOnlyCollection<TrackNode> baseNodes)
    {
        var tracks = lines.Select(l => Chart.Layout.FindTrack(l.Id)).OfType<TrackNode>().ToList();
        if (tracks.Count == 0) return;
        _nodes.Clear();
        _nodes.UnionWith(baseNodes);
        _nodes.UnionWith(tracks);
        RangeAnchor = tracks[^1];
    }

    // ================= 属性 =================

    /// <summary>选中的属性 (轨道头上单击属性名): 粘贴关键帧时优先粘到这里。</summary>
    public IReadOnlyCollection<IAnimatedProperty> Properties => _properties;

    public bool IsSelected(IAnimatedProperty property) => _properties.Contains(property);

    /// <summary>选中的属性 (时间线的手势直接修改, 不发通知)。</summary>
    internal HashSet<IAnimatedProperty> PropertySet => _properties;

    /// <summary>
    /// 单击属性名 (同 AE): 选中这个属性和它的全部关键帧, 连同所在的图层 (<paramref name="owner"/>; note 的属性、BPM 为 null)。
    /// <paramref name="toggle"/> (Ctrl/Shift) 时加选或取消。粘贴关键帧时选中的属性优先作为目标 (见 ClipboardController)。
    /// </summary>
    public void SelectProperty(IAnimatedProperty property, JudgeLine? owner, bool toggle)
    {
        bool on = !toggle || !_properties.Contains(property);
        if (!toggle)
        {
            _properties.Clear();
            _keyframes.Clear();
            _meters.Clear();
        }
        if (on)
        {
            _properties.Add(property);
            foreach (var k in property.KeyframeList) _keyframes.Add(new KeyframeRef(property, k));
            if (owner is not null) SelectOwnerLayers([owner], toggle ? _nodes.ToList() : []);
            if (!toggle) DropNotesForNewKeyframes();
        }
        else
        {
            _properties.Remove(property);
            _keyframes.RemoveWhere(k => ReferenceEquals(k.Property, property));
        }
        NotifyChanged();
    }

    // ================= 尺子 =================

    /// <summary>尺子道里选中的尺子 (可以是母尺; 没有时为 null)。只是视图状态。</summary>
    public RulerId? Ruler => _ruler is { } id && Chart.Rulers.Contains(id) ? id : null;

    /// <summary>选中的尺子变了。</summary>
    public event EventHandler? RulerChanged;

    /// <summary>选中一把尺子 (null 取消选中; 毫秒尺不能选)。</summary>
    public void SelectRuler(RulerId? id)
    {
        if (id == RulerId.Time) id = null;
        if (_ruler == id) return;
        _ruler = id;
        RulerChanged?.Invoke(this, EventArgs.Empty);
    }

    // ================= note 和关键帧 =================

    /// <summary>
    /// note 和关键帧是同等的选择对象 (复制、剪切、删除一起处理两者), 和别的软件里选择多个对象一样:
    /// 不按修饰键选中新的 note (单击、框选、放置; 预览、判定线编辑区、时间线的 note 行) 时取消选中关键帧
    /// (选中的 note 自己的属性上的除外); 按着 Ctrl / Shift 加选 (<paramref name="additive"/>) 时关键帧保留。
    /// 时间线上的框选同时框到关键帧和 note 时两者都保留 (<see cref="SelectNotesAlongsideKeyframes"/>); 只是去掉了 note (撤销、取消选中) 时也不动。
    /// 反过来见 <see cref="DropNotesForNewKeyframes"/>。
    /// </summary>
    private void DropKeyframesForNewNotes(bool additive)
    {
        var now = Notes.Items.ToHashSet<Note>(ReferenceEqualityComparer.Instance);
        bool added = now.Any(n => !_knownNotes.Contains(n));
        _knownNotes = now;
        if (!added || additive || _mixed || _keyframes.Count == 0) return;
        var own = now.SelectMany(n => PropertyCatalog.Note.Select(d => d.Get(n)))
            .ToHashSet<IAnimatedProperty>(ReferenceEqualityComparer.Instance);
        if (_keyframes.RemoveWhere(k => !own.Contains(k.Property)) > 0) NotifyChanged();
    }

    /// <summary>
    /// 不按修饰键选中关键帧 (单击关键帧、单击属性名) 时取消选中 note, 同 <see cref="DropKeyframesForNewNotes"/> 反过来。
    /// 选中的关键帧所在属性的 note (只选中一个 note 时它的属性显示在时间线上) 保留, 否则它的属性行会消失。
    /// </summary>
    internal void DropNotesForNewKeyframes()
    {
        if (Notes.Count == 0) return;
        var owners = KeyframeOwnerNotes();
        var keep = Notes.Items.Where(owners.Contains).ToList();
        if (keep.Count != Notes.Count) Notes.Set(keep, additive: true);
    }

    /// <summary>框选同时框到关键帧和 note: 换成这些 note, 不取消选中关键帧。</summary>
    internal void SelectNotesAlongsideKeyframes(IEnumerable<Note> notes, bool additive)
    {
        _mixed = true;
        try { Notes.Set(notes, additive); }
        finally { _mixed = false; }
    }

    /// <summary>选中的关键帧所在属性属于的那些 note (选中的 note 里的)。</summary>
    private HashSet<Note> KeyframeOwnerNotes()
    {
        var owners = new HashSet<Note>(ReferenceEqualityComparer.Instance);
        if (_keyframes.Count == 0 || Notes.Count == 0) return owners;
        var props = _keyframes.Select(k => k.Property).ToHashSet(ReferenceEqualityComparer.Instance);
        foreach (var n in Notes.Items)
            if (PropertyCatalog.Note.Any(d => props.Contains(d.Get(n)))) owners.Add(n);
        return owners;
    }

    /// <summary>
    /// 复制、剪切、删除时作为对象处理的 note (连同所在判定线): 选中的 note, 但不包括选中的关键帧所在属性的 note
    /// (那时 note 只是关键帧的主人, 要处理的是它属性上的关键帧, 不是整个 note)。
    /// </summary>
    public List<(JudgeLine Line, Note Note)> ItemNotes()
    {
        var owners = KeyframeOwnerNotes();
        return Notes.WithLines().Where(x => !owners.Contains(x.Note)).ToList();
    }

    // ================= 清理 =================

    /// <summary>删掉指向已不存在对象的选择 (撤销、删除之后); 有变化时发通知。选中的尺子不在了就取消。</summary>
    private void Prune()
    {
        bool changed = _keyframes.RemoveWhere(k => k.Property.IndexOfKeyframe(k.Keyframe) < 0) > 0;
        changed |= _meters.RemoveWhere(t => Chart.Meters.IndexOf(t) < 0) > 0;
        var alive = Chart.Layout.Descendants().ToHashSet(ReferenceEqualityComparer.Instance);
        changed |= _nodes.RemoveWhere(n => !alive.Contains(n)) > 0;
        if (_properties.Count > 0) changed |= _properties.RemoveWhere(p => !IsLiveProperty(p)) > 0;
        if (changed) NotifyChanged();
        if (_ruler is { } sel && !Chart.Rulers.Contains(sel)) SelectRuler(null);
    }

    /// <summary>属性还在谱面里 (判定线、note 被删除后它们的属性就不在了)。</summary>
    private bool IsLiveProperty(IAnimatedProperty prop)
    {
        if (ReferenceEquals(prop, Chart.TempoProperty)) return true;
        foreach (var line in Chart.Lines)
        {
            foreach (var d in PropertyCatalog.Line)
                if (ReferenceEquals(d.Get(line), prop)) return true;
            foreach (var n in line.Notes)
                foreach (var d in PropertyCatalog.Note)
                    if (ReferenceEquals(d.Get(n), prop)) return true;
        }
        return false;
    }

    /// <summary>换了工程: 全部清空 (不发通知, 换工程时大家都会刷新)。</summary>
    private void Reset()
    {
        _keyframes.Clear();
        _meters.Clear();
        _nodes.Clear();
        _properties.Clear();
        _ruler = null;
    }
}
