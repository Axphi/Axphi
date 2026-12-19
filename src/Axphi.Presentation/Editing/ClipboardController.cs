using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.IO;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.LineEditor;
using Axphi.Presentation.Services;
using Axphi.Presentation.Timeline;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.Editing;

/// <summary>
/// 复制、剪切、粘贴、重复图层 (Ctrl+D)。数据经系统剪贴板以 JSON 文本传递 (<see cref="ClipboardPayload"/>),
/// 所以可以在多开的窗口 (不同进程、不同工程) 之间复制。
/// <para>复制什么: 选中的关键帧和 note (两者同等, 可以一起选中、一起复制), 都没选时复制选中的图层 (与删除的优先级一致)。
/// 不按修饰键选中 note 会取消选中关键帧, 反之亦然 (见 <see cref="SelectionService"/>), 所以不会留下旧的另一种选择;
/// 选中的关键帧在某个选中的 note 自己的属性上时, 那个 note 只算关键帧的主人, 不作为 note 复制 (见 <see cref="SelectionService.ItemNotes"/>)。</para>
/// <para>粘贴到哪:</para>
/// <list type="bullet">
/// <item>图层: 换新 Id, 插在选中项之后, 粘贴后选中它们。</item>
/// <item>关键帧 (同 AE): 最早的一个落在游标上, 其余保持相对时间; 放进目标图层的同名属性 (同一时刻已有关键帧则替换);
/// BPM 关键帧放回 BPM 图层。从多个图层复制的按图层对应, 规则见 <see cref="MapSourceLayers"/>; 选中了属性时优先粘到选中的属性上。</item>
/// <item>note: 放到判定线编辑区正在编辑的判定线 (或时间线上唯一选中的判定线) 上, 最早的一个落在游标上, 粘贴后选中它们。</item>
/// <item>关键帧和 note 一起: 两者中最早的一个落在游标上, 彼此的相对时间不变; 关键帧和 note 各按上面的规则放 (同一步撤销)。</item>
/// </list>
/// 每次粘贴是一步撤销。
/// </summary>
public sealed partial class ClipboardController
{
    /// <summary>粘贴关键帧时, 与已有关键帧相差不超过这么多毫秒视为同一时刻 (替换它)。</summary>
    private const double SameTimeToleranceMs = 0.5;

    private readonly IClipboardService _clipboard;

    public ClipboardController(DocumentSession session, TimeGrid grid, SelectionService selection, TimelineViewModel timeline, NoteSelection notes,
        LineEditorViewModel lineEditor, IClipboardService clipboard)
    {
        Session = session;
        Grid = grid;
        Selection = selection;
        Timeline = timeline;
        Notes = notes;
        LineEditor = lineEditor;
        _clipboard = clipboard;
        selection.Changed += (_, _) => NotifyCanExecute();
        notes.Changed += (_, _) => NotifyCanExecute();
    }

    public DocumentSession Session { get; }

    /// <summary>时间网格: 粘贴到游标处时取游标处的时刻。</summary>
    public TimeGrid Grid { get; }

    /// <summary>选中的关键帧、图层、属性 (复制什么、粘贴到哪, 粘贴后选中什么)。</summary>
    public SelectionService Selection { get; }

    /// <summary>时间线: 新图层的插入位置、删除图层、展开粘贴到的属性。</summary>
    public TimelineViewModel Timeline { get; }
    public NoteSelection Notes { get; }
    public LineEditorViewModel LineEditor { get; }
    private Chart Chart => Session.Chart;
    private RulerGraph Rulers => Chart.Rulers;

    private void NotifyCanExecute()
    {
        CopyCommand.NotifyCanExecuteChanged();
        CutCommand.NotifyCanExecuteChanged();
        DuplicateCommand.NotifyCanExecuteChanged();
    }

    private bool HasSelection() => Notes.Count > 0 || Selection.Keyframes.Count > 0 || Selection.Nodes.Count > 0;

    private bool HasLayerSelection() => Selection.Nodes.Count > 0;

    // ================= 命令 =================

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task Copy()
    {
        if (CreatePayload() is { } payload) await _clipboard.SetTextAsync(payload.Serialize());
    }

    /// <summary>剪切 = 复制 + 删除 (一步撤销)。剪贴板写入失败时不删除。</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task Cut()
    {
        if (CreatePayload() is not { } payload) return;
        if (!await _clipboard.SetTextAsync(payload.Serialize())) return;
        DeleteCopied(payload.Kind);
    }

    [RelayCommand]
    private async Task Paste()
    {
        var text = await _clipboard.GetTextAsync();
        if (ClipboardPayload.TryParse(text) is { } payload) Paste(payload);
    }

    /// <summary>
    /// 重复图层: 复制选中的图层并插在它们之后 (不经过剪贴板, 父级保持不变)。
    /// 副本 (连同重复的线组里的判定线) 按 <see cref="NextDuplicateName"/> 重新编号。
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasLayerSelection))]
    private void Duplicate()
    {
        var nodes = Selection.TopLevelNodes();
        if (nodes.Count == 0) return;
        PasteLayers(ClipboardPayload.FromLayers(Chart, nodes), "重复图层", keepExternalParents: true, renumber: true);
    }

    /// <summary>
    /// 重复出来的图层的名字: 名字拆成 "前缀 + 末尾的数字", 取现有名字里前缀相同的最大数字 + 1
    /// (没有末尾数字的算 0; 前缀为空即纯数字的名字, 同新建判定线的编号)。
    /// 例: "24" → "25" (已有 25~30 时 → "31"); "aaaa" → "aaaa1", 再重复 "aaaa" → "aaaa2"; "空对象线 3" → "空对象线 4"。
    /// 原来的数字有前导 0 时保持位数 ("007" → "008")。
    /// </summary>
    public static string NextDuplicateName(string name, IEnumerable<string> existing)
    {
        var (prefix, digits) = SplitTrailingNumber(name);
        var max = System.Numerics.BigInteger.Zero;
        foreach (var other in existing)
        {
            var (p, d) = SplitTrailingNumber(other);
            if (p != prefix || d.Length == 0) continue;
            var n = System.Numerics.BigInteger.Parse(d, System.Globalization.CultureInfo.InvariantCulture);
            if (n > max) max = n;
        }
        string next = (max + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (digits.Length > 1 && digits[0] == '0') next = next.PadLeft(digits.Length, '0');
        return prefix + next;
    }

    /// <summary>名字拆成前缀和末尾的数字 (ASCII 0~9; 没有数字时为空)。</summary>
    private static (string Prefix, string Digits) SplitTrailingNumber(string name)
    {
        int i = name.Length;
        while (i > 0 && char.IsAsciiDigit(name[i - 1])) i--;
        return (name[..i], name[i..]);
    }

    /// <summary>给重复出来的判定线和线组重新编号 (同一次重复的多个副本编号各不相同)。</summary>
    private IReadOnlyList<ClipLayerNode> Renumber(IReadOnlyList<ClipLayerNode> nodes)
    {
        var lineNames = Chart.Lines.Select(l => l.Name).ToList();
        var groupNames = Chart.Layout.Descendants().OfType<LineGroup>().Select(g => g.Name).ToList();
        ClipLayerNode Visit(ClipLayerNode node)
        {
            switch (node)
            {
                case ClipLineNode l:
                    l.Line.Name = NextDuplicateName(l.Line.Name, lineNames);
                    lineNames.Add(l.Line.Name);
                    return l;
                case ClipGroupNode g:
                    string name = NextDuplicateName(g.Name, groupNames);
                    groupNames.Add(name);
                    return g with { Name = name, Children = g.Children.Select(Visit).ToList() };
                default:
                    return node;
            }
        }
        return nodes.Select(Visit).ToList();
    }

    // ================= 复制 =================

    /// <summary>按选择生成剪贴板数据: 关键帧和 note (一起), 都没选时图层。什么都没选时返回 null。</summary>
    public ClipboardPayload? CreatePayload()
    {
        var notes = Selection.ItemNotes();
        if (Selection.Keyframes.Count > 0 || notes.Count > 0)
            return ClipboardPayload.FromItems(Chart, KeyframeSources(Selection.Keyframes), notes.Select(x => x.Note));
        var nodes = Selection.TopLevelNodes();
        return nodes.Count > 0 ? ClipboardPayload.FromLayers(Chart, nodes) : null;
    }

    /// <summary>找出每个选中关键帧属于哪个对象的哪个属性。</summary>
    private List<KeyframeSource> KeyframeSources(IEnumerable<KeyframeRef> keyframes)
    {
        var owners = new Dictionary<IAnimatedProperty, (KeyframeOwnerKind Kind, string? Line, string? Note, string Id)>(ReferenceEqualityComparer.Instance)
        {
            [Chart.TempoProperty] = (KeyframeOwnerKind.Chart, null, null, TimelineViewModel.BpmRowId),
        };
        foreach (var line in Chart.Lines)
        {
            foreach (var d in PropertyCatalog.Line) owners[d.Get(line)] = (KeyframeOwnerKind.Line, line.Id, null, d.Id);
            foreach (var note in line.Notes)
                foreach (var d in PropertyCatalog.Note) owners[d.Get(note)] = (KeyframeOwnerKind.Note, line.Id, note.Id, d.Id);
        }

        var result = new List<KeyframeSource>();
        foreach (var k in keyframes)
            if (owners.TryGetValue(k.Property, out var o))
                result.Add(new KeyframeSource(o.Kind, o.Line, o.Note, o.Id, k.Property, k.Keyframe));
        return result;
    }

    /// <summary>剪切的后半: 删除刚复制的东西。</summary>
    private void DeleteCopied(ClipboardKind kind)
    {
        switch (kind)
        {
            case ClipboardKind.Notes or ClipboardKind.Keyframes or ClipboardKind.Mixed:
            {
                var keyframes = Selection.Keyframes.ToList();
                var notes = Selection.ItemNotes();
                string description = kind switch
                {
                    ClipboardKind.Notes => "剪切 note",
                    ClipboardKind.Keyframes => "剪切关键帧",
                    _ => "剪切关键帧和 note",
                };
                // 先改选择
                if (keyframes.Count > 0) Selection.ClearKeyframes();
                if (notes.Count > 0)
                {
                    var removed = notes.Select(x => x.Note).ToHashSet<Note>(ReferenceEqualityComparer.Instance);
                    Notes.Set(Notes.Items.Where(n => !removed.Contains(n)).ToList(), additive: true);
                }
                using var tx = Session.BeginTransaction(description); // 一步撤销
                if (keyframes.Count > 0)
                    Session.Execute(new KeyframesCommand(description, keyframes.Select(k => new KeyframeChange(k.Property, k.Keyframe, null))));
                if (notes.Count > 0) Session.Execute(new RemoveNotesCommand(notes));
                tx.Commit();
                break;
            }
            case ClipboardKind.Layers:
            {
                using var tx = Session.BeginTransaction("剪切图层");
                if (Timeline.DeleteSelectionCommand.CanExecute(null)) Timeline.DeleteSelectionCommand.Execute(null);
                tx.Commit();
                break;
            }
        }
    }

    // ================= 粘贴 =================

    /// <summary>粘贴 (同步部分, 便于测试)。返回是否粘贴了东西。</summary>
    public bool Paste(ClipboardPayload payload) => payload.Kind switch
    {
        ClipboardKind.Layers => PasteLayers(payload, "粘贴图层", keepExternalParents: false),
        ClipboardKind.Keyframes => PasteKeyframes(payload),
        ClipboardKind.Notes => PasteNotes(payload),
        ClipboardKind.Mixed => PasteMixed(payload),
        _ => false,
    };

    /// <summary>
    /// 关键帧和 note 一起粘贴 (一步撤销): 游标是同一个锚点, 所以两者的相对时间不变。
    /// 先粘关键帧 (note 属性上的关键帧粘到粘贴前选中的 note 上), 再粘 note; 粘贴后选中新的关键帧和 note。
    /// </summary>
    private bool PasteMixed(ClipboardPayload payload)
    {
        IReadOnlyList<KeyframeRef> keyframes = [];
        IReadOnlyList<JudgeLine> layers = [];
        IReadOnlyList<Note> notes = [];
        using (var tx = Session.BeginTransaction("粘贴关键帧和 note"))
        {
            if (PlaceKeyframes(payload, "粘贴关键帧") is { } k) (keyframes, layers) = k;
            if (PlaceNotes(payload) is { } n) notes = n;
            tx.Commit();
        }
        if (keyframes.Count == 0 && notes.Count == 0) return false;
        Notes.Set(notes); // 换成新的选择: 时间线会取消选中旧的关键帧, 下面再选中新的
        Selection.SelectKeyframes(keyframes);
        if (layers.Count > 0) Selection.SelectLayersOf(layers);
        return true;
    }

    private bool PasteLayers(ClipboardPayload payload, string description, bool keepExternalParents, bool renumber = false)
    {
        var nodes = payload.InstantiateLayers(Chart, keepExternalParents);
        bool Fits(ClipLayerNode node) => node switch
        {
            ClipLineNode l => l.Line.Notes.All(n => Timeline.CanPlaceAnimation(n.HitTime, n.HoldEnd))
                && TimelineViewModel.AllProperties(l.Line).All(p => p.KeyframeList.All(k => Timeline.CanPlaceAnimation(k.Time))),
            ClipGroupNode g => g.Children.All(Fits),
            _ => true,
        };
        if (nodes.Count == 0 || Chart.Tempo.Freezes.Count > 0 && !nodes.All(Fits)) return false;
        if (renumber) nodes = Renumber(nodes);
        var (parent, index) = Timeline.InsertionPoint();
        var added = new List<TrackNode>();

        using (var tx = Session.BeginTransaction(description))
        {
            foreach (var node in nodes)
                if (Insert(node, parent, index) is { } n)
                {
                    added.Add(n);
                    index++;
                }
            tx.Commit();
        }

        Selection.SelectNodes(added);
        return added.Count > 0;
    }

    /// <summary>把一个图层节点 (连同子节点) 插到 <paramref name="parent"/> 的 <paramref name="index"/> 处, 返回布局里的节点。</summary>
    private TrackNode? Insert(ClipLayerNode node, LineGroup parent, int index)
    {
        switch (node)
        {
            case ClipLineNode l:
                Session.Execute(new AddLineCommand(Chart, l.Line, parent, index));
                return Chart.Layout.FindTrack(l.Line.Id);
            case ClipGroupNode g:
                var group = new LineGroup { Name = g.Name, IsExpanded = g.IsExpanded };
                Session.Execute(new AddGroupCommand(parent, group, index));
                int i = 0;
                foreach (var c in g.Children)
                    if (Insert(c, group, i) is not null) i++;
                return group;
            default:
                return null;
        }
    }

    private bool PasteKeyframes(ClipboardPayload payload)
    {
        if (PlaceKeyframes(payload, "粘贴关键帧") is not var (keyframes, layers)) return false;
        Selection.SelectKeyframes(keyframes);
        // 粘贴后的关键帧所在的图层也选中 (同 AE 选中关键帧即选中图层)
        if (layers.Count > 0) Selection.SelectLayersOf(layers);
        return true;
    }

    /// <summary>
    /// 放下剪贴板里的关键帧 (一条命令), 返回放下的关键帧和它们所在的判定线; 没有可放的返回 null。不改选择 (除了取消选中关键帧)。
    /// </summary>
    private (IReadOnlyList<KeyframeRef> Keyframes, IReadOnlyList<JudgeLine> Layers)? PlaceKeyframes(ClipboardPayload payload, string description)
    {
        var tracks = payload.GetKeyframeTracks();
        if (tracks.Count == 0) return null;

        var anchor = Grid.PlayheadTimeRef();
        double anchorMs = Rulers.ToMs(anchor), anchorBeat = Rulers.ToBeat(anchor);

        // 同一属性上: 已有关键帧的时刻, 以及本次粘贴已放下的关键帧 (后来的覆盖先来的)
        var changes = new List<KeyframeChange>();
        var existing = new Dictionary<IAnimatedProperty, List<(double Ms, IKeyframe Keyframe)>>(ReferenceEqualityComparer.Instance);
        var pastedAt = new Dictionary<IAnimatedProperty, List<(double Ms, int Change)>>(ReferenceEqualityComparer.Instance);
        var expand = new List<(JudgeLine Line, string PropertyId)>();

        var noteOwners = tracks.Where(t => t.Owner == KeyframeOwnerKind.Note)
            .Select(t => (t.Owner, t.LineId, t.NoteId)).Distinct().ToList();
        var layerMap = MapSourceLayers(payload.KeyframeSourceLayers);
        var selectedTargets = SelectedPropertyTargets(tracks);

        foreach (var track in tracks)
        {
            var targets = selectedTargets ?? TargetProperties(track, noteOwners, layerMap);
            foreach (var (prop, line, propId) in targets)
            {
                if (prop.ValueType != track.ValueType) continue;
                if (!existing.TryGetValue(prop, out var olds))
                {
                    var (kfs, times) = prop.ResolveSorted(Rulers);
                    existing[prop] = olds = kfs.Select((k, i) => (times[i], k)).ToList();
                    pastedAt[prop] = [];
                }
                var pasted = pastedAt[prop];

                foreach (var kf in track.Keyframes)
                {
                    var time = prop.CoerceTime(kf.Place(anchorMs, anchorBeat));
                    double ms = Rulers.ToMs(time);
                    // 值和缓动按目标属性的约束 (不透明度 0~1; 合法模式下判定线缩放只能 ±1、定格)
                    bool illegal = Session.Chart.IsIllegalMode;
                    var nk = PropertyRules.CreateKeyframe(prop, illegal, time, kf.Value, kf.Easing);
                    // BPM 关键帧: 曲线设置 (缓动、等分数、采样方式) 原样带过来 (新建的 BPM 关键帧默认定格)
                    if (nk is TempoKeyframe tk && kf.TempoSteps is { } steps)
                        nk = tk with { Easing = kf.Easing, Steps = steps, Blend = kf.TempoBlend, Basis = kf.TempoBasis };
                    if (kf.InValue is { } inValue && prop.SupportsSplitKeyframes) nk = nk.WithInValue(PropertyRules.Constrain(prop, illegal, inValue));
                    // 关键帧表达式跟着值槽走 (目标属性不支持时丢掉)
                    if (prop.SupportsKeyframeExpressions)
                        nk = nk.WithExpression(false, kf.ValueExpression).WithExpression(true, kf.InValueExpression);

                    int p = pasted.FindIndex(x => Math.Abs(x.Ms - ms) <= SameTimeToleranceMs);
                    if (p >= 0)
                    {
                        int ci = pasted[p].Change;
                        changes[ci] = changes[ci] with { New = nk };
                        continue;
                    }
                    int o = olds.FindIndex(x => Math.Abs(x.Ms - ms) <= SameTimeToleranceMs);
                    var old = o >= 0 ? olds[o].Keyframe : null;
                    if (o >= 0) olds.RemoveAt(o);
                    pasted.Add((ms, changes.Count));
                    changes.Add(new KeyframeChange(prop, old, nk));
                }
                if (line is not null) expand.Add((line, propId));
            }
        }
        if (changes.Count == 0) return null;

        if (changes.Any(c => c.Property is not TempoProperty && !Timeline.CanPlaceAnimation(c.New!.Time))) return null;
        Selection.ClearKeyframes(); // 被替换的关键帧可能正被选中
        Session.Execute(new KeyframesCommand(description, changes)); // 一步撤销
        foreach (var (line, propId) in expand) Timeline.ExpandLine(line, propId);
        return (changes.Select(c => new KeyframeRef(c.Property, c.New!)).ToList(), expand.Select(x => x.Line).Distinct().ToList());
    }

    /// <summary>
    /// 选中的属性优先 (同 AE "要粘到别的属性上, 先选中那个属性"): 剪贴板里只有一个属性的关键帧 (不是 BPM),
    /// 且选中了属性时, 粘到每个值类型相同的选中属性上 (属性名可以不同)。否则返回 null, 按图层对应。
    /// </summary>
    private List<(IAnimatedProperty Property, JudgeLine? Line, string PropertyId)>? SelectedPropertyTargets(IReadOnlyList<ClipKeyframeTrack> tracks)
    {
        if (tracks.Count != 1 || tracks[0].Owner == KeyframeOwnerKind.Chart || Selection.Properties.Count == 0) return null;
        var result = new List<(IAnimatedProperty, JudgeLine?, string)>();
        foreach (var prop in Selection.Properties)
        {
            if (ReferenceEquals(prop, Chart.TempoProperty) || prop.ValueType != tracks[0].ValueType) continue;
            if (LocateProperty(prop) is { } loc) result.Add((prop, loc.Line, loc.PropertyId));
        }
        return result.Count > 0 ? result : null;
    }

    /// <summary>属性所在的判定线 (note 属性为 null) 和属性 Id; 不在谱面里时返回 null。</summary>
    private (JudgeLine? Line, string PropertyId)? LocateProperty(IAnimatedProperty prop)
    {
        foreach (var line in Chart.Lines)
        {
            foreach (var d in PropertyCatalog.Line)
                if (ReferenceEquals(d.Get(line), prop)) return (line, d.Id);
            foreach (var n in line.Notes)
                foreach (var d in PropertyCatalog.Note)
                    if (ReferenceEquals(d.Get(n), prop)) return (null, d.Id);
        }
        return null;
    }

    /// <summary>
    /// 从多个图层复制的关键帧粘到哪些图层 (来源判定线 Id → 目标判定线)。<paramref name="sources"/> 按复制时的叠放顺序,
    /// 目标是选中的判定线, 按现在的叠放顺序 (从上到下):
    /// <list type="bullet">
    /// <item>来源图层都在选中的图层里 (例如复制后没改选择): 各自粘回自己的属性。</item>
    /// <item>只从一个图层复制: 粘到每个选中的图层。</item>
    /// <item>否则按叠放顺序一一对应: 第 i 个来源 → 第 i 个选中的图层; 选中的少时多出来的来源不粘, 选中的多时多出来的图层不粘。</item>
    /// <item>没选图层: 来源判定线还在本工程里就粘回去; 都不在时 (别的工程复制来的) 第一个来源粘到判定线编辑区正在编辑的线上。</item>
    /// </list>
    /// </summary>
    private Dictionary<string, List<JudgeLine>> MapSourceLayers(IReadOnlyList<string> sources)
    {
        var map = new Dictionary<string, List<JudgeLine>>();
        if (sources.Count == 0) return map;
        var targets = Selection.LinesInStackOrder();
        if (targets.Count == 0)
        {
            foreach (var id in sources)
                if (Chart.FindLine(id) is { } own) map[id] = [own];
            if (map.Count == 0 && LineEditor.ActiveLine is { } active && Chart.FindLine(active.Id) is not null)
                map[sources[0]] = [active];
            return map;
        }
        if (sources.All(id => targets.Any(t => t.Id == id)))
        {
            foreach (var id in sources) map[id] = [targets.First(t => t.Id == id)];
            return map;
        }
        if (sources.Count == 1)
        {
            map[sources[0]] = targets.ToList();
            return map;
        }
        for (int i = 0; i < Math.Min(sources.Count, targets.Count); i++) map[sources[i]] = [targets[i]];
        return map;
    }

    /// <summary>
    /// 关键帧要粘到哪些属性上 (以及属性所在的判定线和属性 Id, 用于展开)。
    /// <list type="bullet">
    /// <item>BPM: BPM 图层。</item>
    /// <item>判定线的属性: 按 <paramref name="layerMap"/> 对应到目标判定线的同名属性。</item>
    /// <item>来自 note 且选中了 note: 选中 note 的同名属性 (只有一个来源或一个 note 时全都粘上; 否则按 Id, 对不上按顺序)。</item>
    /// </list>
    /// </summary>
    private IEnumerable<(IAnimatedProperty Property, JudgeLine? Line, string PropertyId)> TargetProperties(
        ClipKeyframeTrack track, List<(KeyframeOwnerKind Owner, string? LineId, string? NoteId)> noteOwners,
        Dictionary<string, List<JudgeLine>> layerMap)
    {
        if (track.Owner == KeyframeOwnerKind.Chart)
        {
            yield return (Chart.TempoProperty, null, track.PropertyId);
            yield break;
        }

        if (track.Owner == KeyframeOwnerKind.Note)
        {
            if (Notes.Count == 0) yield break;
            int index = noteOwners.IndexOf((track.Owner, track.LineId, track.NoteId));
            var notes = Notes.WithLines()
                .OrderBy(x => Rulers.ToMs(x.Note.HitTime)).ToList();
            foreach (var (_, note) in Pick(notes, x => x.Note.Id, track.NoteId, index, noteOwners.Count == 1))
                if (FindProperty(PropertyCatalog.Note, note, track.PropertyId) is { } p)
                    yield return (p, null, track.PropertyId);
            yield break;
        }

        if (track.LineId is null || !layerMap.TryGetValue(track.LineId, out var lines)) yield break;
        foreach (var line in lines)
            if (FindProperty(PropertyCatalog.Line, line, track.PropertyId) is { } p)
                yield return (p, line, track.PropertyId);
    }

    /// <summary>从候选目标里挑: 只有一个来源或一个候选时全选; 否则按 Id 对应, 对不上按顺序。</summary>
    private static IEnumerable<T> Pick<T>(List<T> candidates, Func<T, string> id, string? sourceId, int index, bool single)
    {
        if (single || candidates.Count == 1) return candidates;
        var byId = candidates.Where(c => id(c) == sourceId).Take(1).ToList();
        if (byId.Count > 0) return byId;
        return index >= 0 && index < candidates.Count ? [candidates[index]] : [];
    }

    private static IAnimatedProperty? FindProperty<T>(IReadOnlyList<PropertyDescriptor<T>> catalog, T owner, string id) =>
        catalog.FirstOrDefault(d => d.Id == id)?.Get(owner);

    private bool PasteNotes(ClipboardPayload payload)
    {
        if (PlaceNotes(payload) is not { } notes) return false;
        Notes.Set(notes);
        return true;
    }

    /// <summary>
    /// 放下剪贴板里的 note (一条命令): 判定线编辑区正在编辑的判定线, 没有时时间线上唯一选中的判定线; 最早的落在游标上。
    /// 没有目标或没有 note 时返回 null。不改选择。
    /// </summary>
    private IReadOnlyList<Note>? PlaceNotes(ClipboardPayload payload)
    {
        var line = LineEditor.ActiveLine;
        if (line is null || Chart.FindLine(line.Id) is null)
        {
            var selected = Selection.Lines.Take(2).ToList();
            line = selected.Count == 1 ? selected[0] : null;
        }
        if (line is null) return null;

        var notes = payload.InstantiateNotes(Rulers, Grid.PlayheadTimeRef());
        if (notes.Count == 0 || notes.Any(n => !Timeline.CanPlaceAnimation(n.HitTime, n.HoldEnd)
            || PropertyCatalog.Note.SelectMany(d => d.Get(n).KeyframeList).Any(k => !Timeline.CanPlaceAnimation(k.Time)))) return null;
        Session.Execute(new AddNotesCommand(notes.Select(n => (line, n)).ToList(), "粘贴 note"));
        return notes;
    }
}
