using System.Text.Json;
using System.Text.Json.Serialization;
using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Core.IO;

/// <summary>剪贴板内容的种类。</summary>
public enum ClipboardKind
{
    /// <summary>整条判定线 (连同 note 和线组结构)。</summary>
    Layers,

    /// <summary>若干属性上的关键帧。</summary>
    Keyframes,

    /// <summary>若干 note。</summary>
    Notes,

    /// <summary>关键帧和 note 一起 (同时选中了两者): 时间都相对其中最早的一个, 粘贴后保持彼此的相对时间。</summary>
    Mixed,
}

/// <summary>关键帧所属对象的种类。</summary>
public enum KeyframeOwnerKind
{
    /// <summary>谱面级属性 (BPM)。</summary>
    Chart,
    Line,
    Note,
}

/// <summary>要复制的一个关键帧及其来源 (哪个对象的哪个属性)。</summary>
public readonly record struct KeyframeSource(
    KeyframeOwnerKind Owner, string? LineId, string? NoteId, string PropertyId, IAnimatedProperty Property, IKeyframe Keyframe);

/// <summary>
/// 剪贴板里的一个关键帧。时间是相对最早一个被复制关键帧的偏移, 同时记毫秒和拍:
/// 原来在节拍类尺子上 (<see cref="UseBeat"/>) 的按拍粘贴, 换到 BPM 不同的工程里仍然对齐节拍; 否则按毫秒。
/// </summary>
public sealed record ClipKeyframe(double DeltaMs, double DeltaBeat, bool UseBeat, object Value, Easing Easing)
{
    /// <summary>双向关键帧的进入值 (见 <see cref="Keyframe{T}.InValue"/>); 普通关键帧为 null。</summary>
    public object? InValue { get; init; }

    /// <summary>离开值的表达式 (关键帧表达式); 常量为 null。</summary>
    public string? ValueExpression { get; init; }

    /// <summary>双向关键帧进入值的表达式; 常量为 null。</summary>
    public string? InValueExpression { get; init; }

    public TempoBasis TempoBasis { get; init; }

    /// <summary>BPM 关键帧的曲线等分数 (从 BPM 复制的才有); 其他关键帧为 null。</summary>
    public int? TempoSteps { get; init; }

    /// <summary>BPM 关键帧的采样方式 (null = 积分相等, 否则下和 → 上和的比例), 只在 <see cref="TempoSteps"/> 不为 null 时有意义。</summary>
    public double? TempoBlend { get; init; }

    /// <summary>以 (<paramref name="anchorMs"/>, <paramref name="anchorBeat"/>) 为起点放置。</summary>
    public TimeRef Place(double anchorMs, double anchorBeat) =>
        UseBeat ? TimeRef.Beat(anchorBeat + DeltaBeat) : TimeRef.Ms(anchorMs + DeltaMs);
}

/// <summary>剪贴板里一个属性上的关键帧 (按时间排序)。</summary>
public sealed record ClipKeyframeTrack(
    KeyframeOwnerKind Owner, string? LineId, string? NoteId, string PropertyId, Type ValueType, IReadOnlyList<ClipKeyframe> Keyframes);

/// <summary>粘贴出来的图层结构: 判定线或线组。</summary>
public abstract record ClipLayerNode;

public sealed record ClipLineNode(JudgeLine Line) : ClipLayerNode;

public sealed record ClipGroupNode(string Name, bool IsExpanded, IReadOnlyList<ClipLayerNode> Children) : ClipLayerNode;

/// <summary>
/// 复制粘贴的数据: 序列化为 JSON 文本放进系统剪贴板, 因此可以在不同进程 (多开的窗口、不同工程) 之间复制。
/// 判定线、note、关键帧和缓动的写法与工程文件 (<see cref="ChartMapper"/>) 完全一致。
/// <list type="bullet">
/// <item>图层: 判定线原样保存, 附带源工程的时间系统 (BPM + 尺子)。粘贴时换新 Id; 父级只在复制的判定线之间保留;
/// 引用派生尺子的时间若目标工程里没有定义相同的尺子, 换成同一时刻的 B0 (节拍类) 或 T0 (毫秒类)。</item>
/// <item>关键帧: 相对最早一个关键帧的偏移 (见 <see cref="ClipKeyframe"/>)。</item>
/// <item>note: 所有时间 (打击、Hold 结束、属性关键帧) 写成相对最早打击时间的偏移,
/// <c>B0:x</c> 表示 x 拍, <c>T0:x</c> 表示 x 毫秒。</item>
/// <item>关键帧和 note 一起: 两者的时间都相对其中最早的一个 (关键帧的时刻、note 的打击时间)。</item>
/// </list>
/// </summary>
public sealed class ClipboardPayload
{
    /// <summary>格式标识, 写在 JSON 的第一个字段, 用来认出剪贴板里的文本是不是 Axphi 的数据。</summary>
    public const string FormatId = "axphi-clipboard";

    public const int CurrentVersion = 1;

    private readonly string _json;
    private readonly ClipboardDto _dto;
    private RulerGraph? _sourceTime;

    private ClipboardPayload(ClipboardDto dto)
    {
        _dto = dto;
        _json = JsonSerializer.Serialize(dto, ClipboardJsonContext.Default.ClipboardDto);
    }

    private ClipboardPayload(ClipboardDto dto, string json)
    {
        _dto = dto;
        _json = json;
    }

    public ClipboardKind Kind => _dto.Kind;

    /// <summary>判定线数 / 关键帧数 / note 数 (关键帧和 note 一起时为两者之和)。</summary>
    public int Count => _dto.Kind switch
    {
        ClipboardKind.Layers => _dto.Lines?.Count ?? 0,
        ClipboardKind.Keyframes => _dto.Tracks?.Sum(t => t.KeyframeCount) ?? 0,
        ClipboardKind.Notes => _dto.Notes?.Count ?? 0,
        ClipboardKind.Mixed => (_dto.Tracks?.Sum(t => t.KeyframeCount) ?? 0) + (_dto.Notes?.Count ?? 0),
        _ => 0,
    };

    /// <summary>含有关键帧 (<see cref="ClipboardKind.Keyframes"/> 或 <see cref="ClipboardKind.Mixed"/>)。</summary>
    public bool HasKeyframes => Kind is ClipboardKind.Keyframes or ClipboardKind.Mixed;

    /// <summary>含有 note (<see cref="ClipboardKind.Notes"/> 或 <see cref="ClipboardKind.Mixed"/>)。</summary>
    public bool HasNotes => Kind is ClipboardKind.Notes or ClipboardKind.Mixed;

    public string Serialize() => _json;

    // ================= 复制 =================

    /// <summary>复制图层。<paramref name="nodes"/> 是选中的顶层节点 (线组连同里面的全部内容)。</summary>
    public static ClipboardPayload FromLayers(Chart chart, IEnumerable<TrackNode> nodes)
    {
        var layout = new List<LayoutNodeDto>();
        var lines = new List<LineDto>();
        var seen = new HashSet<string>();
        foreach (var node in nodes)
        {
            IEnumerable<LineTrack> tracks = node switch
            {
                LineGroup g => g.Descendants().OfType<LineTrack>(),
                LineTrack t => [t],
                _ => [],
            };
            bool any = node is LineGroup;
            foreach (var track in tracks)
            {
                if (chart.FindLine(track.LineId) is not { } line || !seen.Add(line.Id)) continue;
                lines.Add(ChartMapper.ToDto(line));
                any = true;
            }
            if (any) layout.Add(ChartMapper.ToDto(node));
        }
        return new ClipboardPayload(new ClipboardDto
        {
            Kind = ClipboardKind.Layers,
            Tempo = ChartMapper.ToDto(chart.Tempo),
            Rulers = ChartMapper.ToDto(chart.Rulers),
            Lines = lines,
            Layout = layout,
        });
    }

    /// <summary>复制关键帧。时间相对其中最早的一个。</summary>
    public static ClipboardPayload FromKeyframes(Chart chart, IEnumerable<KeyframeSource> keyframes)
    {
        var list = keyframes.ToList();
        var (anchorMs, anchorBeat) = Earliest(chart, list.Select(k => k.Keyframe.Time));
        var (tracks, layers) = KeyframeDtos(chart, list, anchorMs, anchorBeat);
        return new ClipboardPayload(new ClipboardDto { Kind = ClipboardKind.Keyframes, Tracks = tracks, Layers = layers });
    }

    /// <summary>
    /// 复制关键帧和 note (同时选中了两者)。只有一种时同 <see cref="FromKeyframes"/> / <see cref="FromNotes"/>;
    /// 两种都有时 (<see cref="ClipboardKind.Mixed"/>) 时间都相对其中最早的一个 (关键帧的时刻、note 的打击时间),
    /// 粘贴时最早的落在游标上, 关键帧和 note 之间的相对时间不变。
    /// </summary>
    public static ClipboardPayload FromItems(Chart chart, IEnumerable<KeyframeSource> keyframes, IEnumerable<Note> notes)
    {
        var kfs = keyframes.ToList();
        var ns = notes.ToList();
        if (ns.Count == 0) return FromKeyframes(chart, kfs);
        if (kfs.Count == 0) return FromNotes(chart, ns);
        var (anchorMs, anchorBeat) = Earliest(chart, kfs.Select(k => k.Keyframe.Time).Concat(ns.Select(n => n.HitTime)));
        var (tracks, layers) = KeyframeDtos(chart, kfs, anchorMs, anchorBeat);
        return new ClipboardPayload(new ClipboardDto
        {
            Kind = ClipboardKind.Mixed, Tracks = tracks, Layers = layers, Notes = NoteDtos(chart, ns, anchorMs, anchorBeat),
        });
    }

    /// <summary>最早的时刻 (毫秒和拍); 没有时为 0。</summary>
    private static (double Ms, double Beat) Earliest(Chart chart, IEnumerable<TimeRef> times)
    {
        var time = chart.Rulers;
        var list = times.ToList();
        if (list.Count == 0) return (0, 0);
        var first = list.MinBy(time.ToMs);
        return (time.ToMs(first), time.ToBeat(first));
    }

    /// <summary>关键帧 → 按属性分组的 DTO (时间相对锚点), 以及来源判定线 (按叠放顺序)。</summary>
    private static (List<KeyframeTrackDto> Tracks, List<string> Layers) KeyframeDtos(
        Chart chart, List<KeyframeSource> list, double anchorMs, double anchorBeat)
    {
        var time = chart.Rulers;
        var tracks = new List<KeyframeTrackDto>();
        foreach (var group in list.GroupBy(k => (k.Owner, k.LineId, k.NoteId, k.PropertyId)))
        {
            var dto = new KeyframeTrackDto
            {
                Owner = group.Key.Owner, Line = group.Key.LineId, Note = group.Key.NoteId, Property = group.Key.PropertyId,
            };
            foreach (var k in group.OrderBy(k => time.ToMs(k.Keyframe.Time)))
            {
                var t = k.Keyframe.Time;
                double dMs = time.ToMs(t) - anchorMs, dBeat = time.ToBeat(t) - anchorBeat;
                bool beat = IsBeatLike(chart, t);
                var e = k.Keyframe.Easing is LinearEasing ? null : k.Keyframe.Easing;
                string? expr = k.Keyframe.ValueExpression, inExpr = k.Keyframe.InValueExpression;
                switch (k.Keyframe.BoxedValue)
                {
                    case Vec2 v:
                        (dto.Vec2 ??= []).Add(new() { DMs = dMs, DBeat = dBeat, Beat = beat, V = v, In = (Vec2?)k.Keyframe.BoxedInValue, E = e, Expr = expr, InExpr = inExpr });
                        break;
                    case double v when k.Keyframe is TempoKeyframe tk:
                        // BPM: 曲线设置跟着走 (缓动写在 E 里, 定格也写出)
                        (dto.Number ??= []).Add(new() { DMs = dMs, DBeat = dBeat, Beat = beat, V = v, E = e, Steps = tk.Steps, Blend = tk.Blend, Basis = tk.Basis });
                        break;
                    case double v:
                        (dto.Number ??= []).Add(new() { DMs = dMs, DBeat = dBeat, Beat = beat, V = v, In = (double?)k.Keyframe.BoxedInValue, E = e, Expr = expr, InExpr = inExpr });
                        break;
                    case NoteKind v: (dto.Kind ??= []).Add(new() { DMs = dMs, DBeat = dBeat, Beat = beat, V = v, E = e }); break;
                    case bool v: (dto.Bool ??= []).Add(new() { DMs = dMs, DBeat = dBeat, Beat = beat, V = v, E = e }); break;
                    default: throw new NotSupportedException($"不支持复制 {k.Keyframe.BoxedValue.GetType().Name} 类型的关键帧。");
                }
            }
            tracks.Add(dto);
        }

        // 来源判定线按时间线上的叠放顺序 (从上到下) 记下来: 粘贴到多个图层时按这个顺序对应
        var lineIds = list.Where(k => k.Owner == KeyframeOwnerKind.Line && k.LineId is not null).Select(k => k.LineId!).ToHashSet();
        var layers = chart.Layout.Descendants().OfType<LineTrack>().Select(t => t.LineId).Where(lineIds.Remove).ToList();
        layers.AddRange(lineIds.Order(StringComparer.Ordinal)); // 不在布局里的 (不应出现) 放到最后
        return (tracks, layers);
    }

    /// <summary>复制 note。所有时间相对最早的打击时间。</summary>
    public static ClipboardPayload FromNotes(Chart chart, IEnumerable<Note> notes)
    {
        var list = notes.ToList();
        var (anchorMs, anchorBeat) = Earliest(chart, list.Select(n => n.HitTime));
        return new ClipboardPayload(new ClipboardDto { Kind = ClipboardKind.Notes, Notes = NoteDtos(chart, list, anchorMs, anchorBeat) });
    }

    /// <summary>note → DTO, 按打击时间排序, 所有时间 (打击、Hold 结束、属性关键帧) 相对锚点。</summary>
    private static List<NoteDto> NoteDtos(Chart chart, IEnumerable<Note> notes, double anchorMs, double anchorBeat)
    {
        var time = chart.Rulers;
        TimeRef Relative(TimeRef t) => IsBeatLike(chart, t)
            ? TimeRef.Beat(time.ToBeat(t) - anchorBeat)
            : TimeRef.Ms(time.ToMs(t) - anchorMs);

        return notes.OrderBy(n => time.ToMs(n.HitTime)).Select(n =>
        {
            var dto = ChartMapper.ToDto(n);
            MapTimes(dto, Relative);
            return dto;
        }).ToList();
    }

    /// <summary>B0, 或在拍空间等分的派生尺子。</summary>
    private static bool IsBeatLike(Chart chart, TimeRef t) =>
        t.Ruler == RulerId.Beat || (!t.Ruler.IsRoot && chart.Rulers.Find(t.Ruler) is { Domain: RulerDomain.Beat });

    // ================= 读取 =================

    /// <summary>剪贴板文本是否像是 Axphi 的数据 (只看开头, 不完整解析)。</summary>
    public static bool LooksLikePayload(string? text) =>
        text is not null && text.AsSpan().TrimStart().StartsWith("{") && text.Contains(FormatId, StringComparison.Ordinal);

    /// <summary>解析剪贴板文本。不是 Axphi 的数据、版本过新或数据损坏时返回 null。</summary>
    public static ClipboardPayload? TryParse(string? text)
    {
        if (!LooksLikePayload(text)) return null;
        try
        {
            var dto = JsonSerializer.Deserialize(text!, ClipboardJsonContext.Default.ClipboardDto);
            if (dto is null || dto.Format != FormatId || dto.Version > CurrentVersion) return null;
            bool valid = dto.Kind switch
            {
                ClipboardKind.Layers => dto.Lines is not null,
                ClipboardKind.Keyframes => dto.Tracks is not null,
                ClipboardKind.Notes => dto.Notes is not null,
                ClipboardKind.Mixed => dto.Tracks is not null && dto.Notes is not null,
                _ => false,
            };
            if (!valid) return null;
            var payload = new ClipboardPayload(dto, text!);
            if (dto.Kind == ClipboardKind.Layers) payload.SourceTime(); // 尺子损坏时在这里就发现
            return payload;
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// 生成要粘贴的判定线 (新的 Id), 保持复制时的线组结构。
    /// 父级: 指向同一批复制的判定线的改成新 Id; 其他的丢掉, 除非 <paramref name="keepExternalParents"/>
    /// 且目标谱面里有这条线 (原地复制图层时用)。
    /// </summary>
    public IReadOnlyList<ClipLayerNode> InstantiateLayers(Chart target, bool keepExternalParents = false)
    {
        if (Kind != ClipboardKind.Layers) return [];
        var dto = Clone();
        var mapTime = LayerTimeMapper(target);

        var newIds = new Dictionary<string, string>();
        foreach (var l in dto.Lines!) newIds.TryAdd(l.Id, NewId());

        var lines = new Dictionary<string, JudgeLine>();
        foreach (var l in dto.Lines!)
        {
            if (lines.ContainsKey(l.Id)) continue;
            MapTimes(l, mapTime);
            var line = ChartMapper.FromDto(l);
            line.Id = newIds[l.Id];
            line.ParentId = l.Parent is null ? null
                : newIds.TryGetValue(l.Parent, out var p) ? p
                : keepExternalParents && target.FindLine(l.Parent) is not null ? l.Parent
                : null;
            foreach (var n in line.Notes) n.Id = NewId();
            lines[l.Id] = line;
        }

        var used = new HashSet<string>();
        ClipLayerNode? Build(LayoutNodeDto node)
        {
            if (node.Line is { } id)
                return lines.TryGetValue(id, out var line) && used.Add(id) ? new ClipLineNode(line) : null;
            var children = (node.Children ?? []).Select(Build).OfType<ClipLayerNode>().ToList();
            return new ClipGroupNode(node.Name ?? string.Empty, node.Expanded ?? true, children);
        }
        var result = (dto.Layout ?? []).Select(Build).OfType<ClipLayerNode>().ToList();
        foreach (var (id, line) in lines)
            if (used.Add(id)) result.Add(new ClipLineNode(line)); // 布局里漏掉的放到最后
        return result;
    }

    /// <summary>
    /// 复制关键帧时来源判定线 (判定线属性上的关键帧所在的线) 的 Id, 按复制时时间线上的叠放顺序 (从上到下)。
    /// 旧版本的剪贴板数据没有记录顺序, 按关键帧分组出现的顺序。
    /// </summary>
    public IReadOnlyList<string> KeyframeSourceLayers
    {
        get
        {
            if (!HasKeyframes) return [];
            var fromTracks = _dto.Tracks!.Where(t => t.Owner == KeyframeOwnerKind.Line && t.Line is not null).Select(t => t.Line!).Distinct().ToList();
            if (_dto.Layers is not { } layers) return fromTracks;
            var ordered = layers.Where(fromTracks.Contains).Distinct().ToList();
            ordered.AddRange(fromTracks.Where(id => !ordered.Contains(id)));
            return ordered;
        }
    }

    /// <summary>剪贴板里的关键帧, 按属性分组。</summary>
    public IReadOnlyList<ClipKeyframeTrack> GetKeyframeTracks()
    {
        if (!HasKeyframes) return [];
        return _dto.Tracks!.Select(t =>
        {
            var (type, kfs) = t switch
            {
                { Vec2: { } l } => (typeof(Vec2), Convert(l)),
                { Number: { } l } => (typeof(double), Convert(l)),
                { Kind: { } l } => (typeof(NoteKind), Convert(l)),
                { Bool: { } l } => (typeof(bool), Convert(l)),
                _ => (typeof(object), new List<ClipKeyframe>()),
            };
            return new ClipKeyframeTrack(t.Owner, t.Line, t.Note, t.Property, type, kfs);
        }).Where(t => t.Keyframes.Count > 0).ToList();

        static List<ClipKeyframe> Convert<T>(List<ClipKeyframeDto<T>> list) where T : struct =>
            list.Select(k => new ClipKeyframe(k.DMs, k.DBeat, k.Beat, k.V, k.E ?? Easing.Linear)
            {
                InValue = k.In is { } i ? i : null,
                ValueExpression = KeyframeExpressions.Normalize(k.Expr),
                InValueExpression = k.In is null ? null : KeyframeExpressions.Normalize(k.InExpr),
                TempoSteps = k.Steps,
                TempoBasis = k.Basis ?? TempoBasis.Beat,
                TempoBlend = k.Steps is null ? null : k.Blend,
            }).ToList();
    }

    /// <summary>生成要粘贴的 note (新的 Id), 最早的一个落在 <paramref name="anchor"/> 上。</summary>
    public IReadOnlyList<Note> InstantiateNotes(ITimeResolver target, TimeRef anchor)
    {
        if (!HasNotes) return [];
        double anchorMs = target.ToMs(anchor), anchorBeat = target.ToBeat(anchor);
        return Clone().Notes!.Select(dto =>
        {
            MapTimes(dto, t => PlaceRelative(t, anchorMs, anchorBeat));
            var note = ChartMapper.FromDto(dto);
            note.Id = NewId();
            return note;
        }).ToList();
    }

    /// <summary>相对时间 (<c>B0:拍</c> / <c>T0:毫秒</c>) → 以锚点为起点的绝对时间。</summary>
    public static TimeRef PlaceRelative(TimeRef relative, double anchorMs, double anchorBeat) =>
        relative.Ruler == RulerId.Beat ? TimeRef.Beat(anchorBeat + relative.Local) : TimeRef.Ms(anchorMs + relative.Local);

    private static string NewId() => Guid.NewGuid().ToString("N");

    /// <summary>每次粘贴都从文本重新解析一份, 粘贴出来的对象互不共享。</summary>
    private ClipboardDto Clone() =>
        JsonSerializer.Deserialize(_json, ClipboardJsonContext.Default.ClipboardDto)
        ?? throw new InvalidDataException("剪贴板数据损坏。");

    /// <summary>源工程的时间系统 (只有图层数据带着)。</summary>
    private RulerGraph SourceTime()
    {
        if (_sourceTime is not null) return _sourceTime;
        var tempo = new TempoMap(_dto.Tempo?.InitialBpm ?? 120);
        tempo.SetKeyframes((_dto.Tempo?.Keyframes ?? []).Select(ChartMapper.FromDto));
        var graph = new RulerGraph(tempo);
        ChartMapper.LoadRulers(graph, _dto.Rulers ?? []);
        return _sourceTime = graph;
    }

    /// <summary>
    /// 图层里的时间换到目标工程: 根尺子原样保留; 派生尺子在目标工程里有同样定义 (连同它依赖的尺子) 时保留,
    /// 否则按源工程解析成同一时刻的 B0 (节拍类尺子) 或 T0 (毫秒类尺子)。
    /// </summary>
    private Func<TimeRef, TimeRef> LayerTimeMapper(Chart target)
    {
        var source = SourceTime();
        var compatible = new Dictionary<RulerId, bool>();

        bool IsCompatible(RulerId id, int depth)
        {
            if (id.IsRoot) return true;
            if (compatible.TryGetValue(id, out var c)) return c;
            bool ok = depth < 64
                      && source.Find(id) is { } s && target.Rulers.Find(id) is { } t && t.SameDefinition(s)
                      && IsCompatible(s.Start.Ruler, depth + 1) && IsCompatible(s.End.Ruler, depth + 1);
            compatible[id] = ok;
            return ok;
        }

        return t =>
        {
            if (IsCompatible(t.Ruler, 0)) return t;
            return source.Find(t.Ruler) is { Domain: RulerDomain.Time }
                ? TimeRef.Ms(source.ToMs(t))
                : TimeRef.Beat(source.ToBeat(t));
        };
    }

    // ---------------- 遍历 DTO 里的时间 ----------------

    private static void MapTimes(LineDto line, Func<TimeRef, TimeRef> map)
    {
        if (line.Start is { } s) line.Start = map(s);
        if (line.End is { } e) line.End = map(e);
        var p = line.Props;
        MapTimes(p.Anchor, map);
        MapTimes(p.Position, map);
        MapTimes(p.Scale, map);
        MapTimes(p.Rotation, map);
        MapTimes(p.Opacity, map);
        MapTimes(p.Speed, map);
        foreach (var n in line.Notes) MapTimes(n, map);
    }

    private static void MapTimes(NoteDto note, Func<TimeRef, TimeRef> map)
    {
        note.Hit = map(note.Hit);
        if (note.HoldEnd is { } h) note.HoldEnd = map(h);
        var p = note.Props;
        MapTimes(p.Kind, map);
        MapTimes(p.Anchor, map);
        MapTimes(p.Position, map);
        MapTimes(p.Scale, map);
        MapTimes(p.Rotation, map);
        MapTimes(p.Opacity, map);
        MapTimes(p.Speed, map);
        MapTimes(p.IsFake, map);
    }

    private static void MapTimes<T>(PropertyDto<T>? p, Func<TimeRef, TimeRef> map) where T : struct
    {
        if (p?.Kf is null) return;
        foreach (var k in p.Kf) k.T = map(k.T);
    }
}

// ---------------- 剪贴板 DTO ----------------

internal sealed class ClipboardDto
{
    /// <summary>格式标识, 放在第一个字段。</summary>
    public string Format { get; set; } = ClipboardPayload.FormatId;
    public int Version { get; set; } = ClipboardPayload.CurrentVersion;
    public ClipboardKind Kind { get; set; }

    // 图层: 源工程的时间系统 + 判定线 + 线组结构
    public TempoDto? Tempo { get; set; }
    public List<RulerDto>? Rulers { get; set; }
    public List<LineDto>? Lines { get; set; }
    public List<LayoutNodeDto>? Layout { get; set; }

    // 关键帧 (关键帧和 note 一起时 Tracks 和 Notes 都有, 时间相对同一个锚点)
    public List<KeyframeTrackDto>? Tracks { get; set; }

    /// <summary>关键帧的来源判定线 Id, 按复制时的叠放顺序 (从上到下)。可省略 (旧数据), 旧版本读取时忽略。</summary>
    public List<string>? Layers { get; set; }

    // note (时间为相对值)
    public List<NoteDto>? Notes { get; set; }
}

/// <summary>一个属性上的关键帧。按值类型只有一个列表非空。</summary>
internal sealed class KeyframeTrackDto
{
    public KeyframeOwnerKind Owner { get; set; }
    public string? Line { get; set; }
    public string? Note { get; set; }
    public string Property { get; set; } = string.Empty;
    public List<ClipKeyframeDto<Vec2>>? Vec2 { get; set; }
    public List<ClipKeyframeDto<double>>? Number { get; set; }
    public List<ClipKeyframeDto<NoteKind>>? Kind { get; set; }
    public List<ClipKeyframeDto<bool>>? Bool { get; set; }

    [JsonIgnore]
    public int KeyframeCount => (Vec2?.Count ?? 0) + (Number?.Count ?? 0) + (Kind?.Count ?? 0) + (Bool?.Count ?? 0);
}

/// <summary>相对时间的关键帧: 毫秒偏移、拍偏移, 以及粘贴时按拍 (<see cref="Beat"/>) 还是按毫秒放置。</summary>
internal sealed class ClipKeyframeDto<T> where T : struct
{
    public double DMs { get; set; }
    public double DBeat { get; set; }
    public bool Beat { get; set; }
    public T V { get; set; }

    /// <summary>双向关键帧的进入值; 省略表示普通关键帧。</summary>
    public T? In { get; set; }

    /// <summary>缓动; 省略表示线性。</summary>
    public Easing? E { get; set; }

    /// <summary>离开值的表达式; 省略表示常量。</summary>
    public string? Expr { get; set; }

    /// <summary>进入值的表达式; 省略表示常量。</summary>
    public string? InExpr { get; set; }

    /// <summary>BPM 关键帧的曲线等分数; 只有 BPM 关键帧写出。</summary>
    public int? Steps { get; set; }
    public TempoBasis? Basis { get; set; }

    /// <summary>BPM 关键帧的采样方式: 省略表示积分相等, 否则下和 (0) → 上和 (1) 的比例。</summary>
    public double? Blend { get; set; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true,
    Converters = [typeof(TimeRefJsonConverter), typeof(Vec2JsonConverter), typeof(EasingJsonConverter)])]
[JsonSerializable(typeof(ClipboardDto))]
internal sealed partial class ClipboardJsonContext : JsonSerializerContext;
