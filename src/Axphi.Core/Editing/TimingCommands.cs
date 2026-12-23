using Axphi.Core.History;
using Axphi.Core.Timing;

namespace Axphi.Core.Editing;

/// <summary>
/// 替换拍号表 (添加 / 修改 / 删除 / 拖动拍号点都走这里: 记下整张表的前后两份)。拍号不影响毫秒时间, 只影响小节分组。
/// 拖动时事务里连续的同名修改合并成一步。
/// </summary>
public sealed class SetMetersCommand(MeterMap meters, IEnumerable<MeterPoint> newPoints, string description) : IUndoableCommand
{
    private readonly MeterMap _meters = meters;
    private readonly IReadOnlyList<MeterPoint> _old = meters.Points.ToList();
    private IReadOnlyList<MeterPoint> _new = meters.Normalize(newPoints);

    public string Description { get; } = description;

    /// <summary>整理后的新拍号表。</summary>
    public IReadOnlyList<MeterPoint> NewPoints => _new;

    /// <summary>执行后拍号表是否真的会变。</summary>
    public bool ChangesAnything => !_new.SequenceEqual(_old);

    public void Execute() => _meters.SetPoints(_new);

    public void Undo() => _meters.SetPoints(_old);

    public bool TryMerge(IUndoableCommand next)
    {
        if (next is not SetMetersCommand m || !ReferenceEquals(m._meters, _meters) || m.Description != Description) return false;
        _new = m._new;
        return true;
    }
}

/// <summary>添加一组派生尺子 (例如"把这段变成 N 连音")。撤销时按相反顺序删掉。</summary>
public sealed class AddRulersCommand(RulerGraph graph, IReadOnlyList<Ruler> rulers, string description) : IUndoableCommand
{
    public string Description { get; } = description;

    public IReadOnlyList<Ruler> Rulers { get; } = rulers;

    public void Execute()
    {
        foreach (var r in Rulers) graph.Add(r);
    }

    public void Undo()
    {
        for (int i = Rulers.Count - 1; i >= 0; i--) graph.TryRemove(Rulers[i].Id, out _);
    }
}

/// <summary>
/// 删除一把谱面里没有东西用到的派生尺子 (调用方先检查, 见 <see cref="Model.Chart.RulerInUse"/>)。撤销时重新加回 (排在最后)。
/// 给了 <paramref name="metadata"/> 时一并处理工程元数据里的引用 (它们不挡删除, 见 <see cref="Model.ProjectTimeRefs.InMetadata"/>):
/// 落在这把尺子上的工作区端点改挂到拍子上的同一时刻 (<see cref="RulerGraph.ToRootRef"/>), 它不再是显示尺 (清掉元数据里对它的引用; 它的标识不会再给新尺子, 见 <see cref="RulerGraph.NextFreeId"/>);
/// 撤销时都换回来。不给的话这些引用会指向不存在的尺子。
/// </summary>
public sealed class RemoveRulerCommand(RulerGraph graph, Ruler ruler, string description = "删除尺子", Model.ProjectMetadata? metadata = null)
    : IUndoableCommand
{
    private Action? _restoreMetadata;
    private List<string>? _oldDisplayRulers;

    public string Description { get; } = description;

    public void Execute()
    {
        // 先按删除前的尺子算出同一时刻
        var rebound = metadata is null ? [] : Model.ProjectTimeRefs.InMetadata(metadata).Distinct()
            .Where(t => t.Ruler == ruler.Id).ToDictionary(t => t, graph.ToRootRef);
        if (!graph.TryRemove(ruler.Id, out var by))
            throw new InvalidOperationException($"尺子 {ruler.Id} 不能删除" + (by.Count > 0 ? $": 被 {string.Join("、", by)} 引用。" : "。"));
        if (metadata is null) return;
        _restoreMetadata = Model.ProjectTimeRefs.RewriteMetadata(metadata, t => rebound.GetValueOrDefault(t, t));
        _oldDisplayRulers = metadata.DisplayRulers?.ToList();
        if (metadata.DisplayRulers is { } shown && shown.RemoveAll(v => v == ruler.Id.Value) > 0 && shown.Count == 0) metadata.DisplayRulers = null;
    }

    public void Undo()
    {
        graph.Add(ruler);
        _restoreMetadata?.Invoke();
        if (metadata is not null) metadata.DisplayRulers = _oldDisplayRulers?.ToList();
    }
}

/// <summary>
/// 修改一把派生尺子的定义 (起止、等分数), 一步撤销。用到这把尺子的时间 (谱面里的, 见 <see cref="Model.ProjectTimeRefs.InChart"/>;
/// 别的尺子的端点; 给了 <c>metadata</c> 时还有工作区两端) 都保持原来的位置不动: 新尺子上恰好有刻度的, 换成新尺子上的那个刻度
/// (仍挂在这把尺子上); 没有的 (等分数变了对不上, 或者范围缩小后落在尺子外面) 改为挂在拍子 (B0) 上的同一位置 (BPM 为 0 的冻结中改为毫秒)。
/// </summary>
public sealed class EditRulerCommand : IUndoableCommand
{
    private readonly RulerGraph _graph;
    private readonly Ruler _old;
    private readonly Ruler _new;
    private readonly List<(Ruler Old, Ruler New)> _dependents = [];
    private readonly ChartTimeRefRewrite _rewrite;

    public EditRulerCommand(Model.Chart chart, Ruler newDefinition, string description, Model.ProjectMetadata? metadata = null)
    {
        _graph = chart.Rulers;
        _old = _graph.Find(newDefinition.Id) ?? throw new InvalidOperationException($"尺子 {newDefinition.Id} 不存在。");
        if (_old.IsRoot) throw new InvalidOperationException("根尺子不能修改。");
        if (_graph.Validate(newDefinition) is { } error) throw new InvalidOperationException(error);
        _new = newDefinition;
        Description = description;
        var id = _old.Id;

        // 先按旧定义解析出所有用到它的时间, 再换上新定义求新的写法 (最后换回去)
        var all = Model.ProjectTimeRefs.InChart(chart)
            .Concat(_graph.Rulers.Where(r => !r.IsRoot && r.Id != id).SelectMany(r => new[] { r.Start, r.End }));
        if (metadata is not null) all = all.Concat(Model.ProjectTimeRefs.InMetadata(metadata));
        var refs = all.Where(t => t.Ruler == id).ToHashSet();

        var old = refs.ToDictionary(t => t, t => (Ms: _graph.ToMs(t), Beat: _graph.ToBeat(t)));
        var map = new Dictionary<TimeRef, TimeRef>();
        _graph.Replace(_new);
        try
        {
            foreach (var (t, (ms, beat)) in old) map[t] = Rebase(t, ms, beat);
        }
        finally
        {
            _graph.Replace(_old);
        }
        TimeRef Map(TimeRef t) => t.Ruler == id && map.TryGetValue(t, out var v) ? v : t;

        foreach (var r in _graph.Rulers)
        {
            if (r.IsRoot || r.Id == id || (r.Start.Ruler != id && r.End.Ruler != id)) continue;
            _dependents.Add((r, r with { Start = Map(r.Start), End = Map(r.End) }));
        }
        _rewrite = new ChartTimeRefRewrite(chart, Map, description, metadata);
        MovedReferences = map.Count(kv => kv.Value.Ruler != id);
    }

    /// <summary>
    /// 一个时间在新定义下的写法 (位置不变): 原来在刻度上的, 新尺子上同一位置也有刻度 (且在范围内) 时用那个刻度;
    /// 原来是尺子上的小数位置的, 在范围内时仍用尺子上的小数位置; 否则换成 B0 的拍 (冻结中换成 T0 的毫秒)。
    /// 只在构造时调用 (这时图里暂时换成了新定义)。
    /// </summary>
    private TimeRef Rebase(TimeRef t, double ms, double beat)
    {
        double n = _graph.MaxLocal(_new.Id);
        if (double.IsFinite(ms))
        {
            double local = _graph.ToLocal(_new.Id, ms);
            double rounded = Math.Round(local);
            if (t.IsOnTick)
            {
                if (Math.Abs(local - rounded) < 1e-6 && rounded >= 0 && rounded <= n) return new TimeRef(_new.Id, rounded);
            }
            else if (local >= 0 && local <= n) return new TimeRef(_new.Id, local);
        }
        if (double.IsFinite(beat) && Math.Abs(_graph.ToMs(TimeRef.Beat(beat)) - ms) < 0.01) return TimeRef.Beat(beat);
        return TimeRef.Ms(ms);
    }

    public string Description { get; }

    public Ruler OldDefinition => _old;

    public Ruler NewDefinition => _new;

    /// <summary>因为新尺子上没有对应刻度而改挂到拍子 (或毫秒) 上的时间个数 (位置都不变)。</summary>
    public int MovedReferences { get; }

    /// <summary>新定义和旧定义是否不同。</summary>
    public bool ChangesAnything => !_old.SameDefinition(_new) || _old.Name != _new.Name;

    public void Execute()
    {
        _graph.Replace(_new);
        foreach (var (_, d) in _dependents) _graph.Replace(d);
        _rewrite.Execute();
    }

    public void Undo()
    {
        foreach (var (d, _) in _dependents) _graph.Replace(d);
        _graph.Replace(_old);
        // 拍号点按尺子解析: 换回旧定义之后再放回
        _rewrite.Undo();
    }
}

/// <summary>
/// 把谱面里 (和给了 <c>metadata</c> 时工程元数据里) 的时间引用 (见 <see cref="Model.ProjectTimeRefs"/>) 按一个映射换掉, 可以换回来:
/// 合成时长、拍号点、判定线入点 / 出点、note 的时刻和 Hold 尾、所有动画属性 (含 BPM) 的关键帧, 工作区两端。谱面里的在构造时求好;
/// 元数据 (不进撤销栈的编辑器状态) 执行时可能已经和构造时不同, 执行时再按映射换 (不认识的原样保留)。
/// 修改尺子 (<see cref="EditRulerCommand"/>)、删除尺子 (<see cref="RemoveRulersCommand"/>) 用它; 尺子本身由调用方处理。
/// </summary>
public sealed class ChartTimeRefRewrite
{
    private readonly Model.Chart _chart;
    private readonly List<(Model.JudgeLine Line, TimeRef? Start, TimeRef? End, TimeRef? NewStart, TimeRef? NewEnd)> _lines = [];
    private readonly TimeRef _oldDuration;
    private readonly TimeRef _newDuration;
    private readonly KeyframesCommand? _keyframes;
    private readonly SetNoteTimesCommand? _notes;
    private readonly IReadOnlyList<MeterPoint>? _oldMeters;
    private readonly IReadOnlyList<MeterPoint>? _newMeters;
    private readonly Model.ProjectMetadata? _metadata;
    private readonly Func<TimeRef, TimeRef> _mapMetadata;
    private Action? _restoreMetadata;

    public ChartTimeRefRewrite(Model.Chart chart, Func<TimeRef, TimeRef> map, string description, Model.ProjectMetadata? metadata = null,
        Func<TimeRef, TimeRef>? mapMetadata = null)
    {
        _chart = chart;
        _metadata = metadata;
        _mapMetadata = mapMetadata ?? map;
        TimeRef? MapN(TimeRef? t) => t is { } v ? map(v) : null;

        _oldDuration = chart.Duration;
        _newDuration = map(chart.Duration);
        var keyframes = new List<KeyframeChange>();
        var notes = new List<(Model.Note, TimeRef, TimeRef?)>();
        foreach (var p in Model.ProjectTimeRefs.AnimatedProperties(chart))
            foreach (var k in p.KeyframeList)
                if (map(k.Time) is var t && t != k.Time) keyframes.Add(new KeyframeChange(p, k, k.WithTime(t)));
        foreach (var line in chart.Lines)
        {
            if (MapN(line.Start) != line.Start || MapN(line.End) != line.End)
                _lines.Add((line, line.Start, line.End, MapN(line.Start), MapN(line.End)));
            foreach (var note in line.Notes)
                if (map(note.HitTime) != note.HitTime || MapN(note.HoldEnd) != note.HoldEnd)
                    notes.Add((note, map(note.HitTime), MapN(note.HoldEnd)));
        }
        if (keyframes.Count > 0) _keyframes = new KeyframesCommand(description, keyframes);
        if (notes.Count > 0) _notes = new SetNoteTimesCommand(notes, description);
        var meters = chart.Meters.Points.ToList();
        int meterChanges = meters.Count(m => map(m.Time) != m.Time);
        if (meterChanges > 0)
        {
            _oldMeters = meters;
            _newMeters = meters.Select(m => m with { Time = map(m.Time) }).ToList();
        }
        int metadataChanges = metadata is null ? 0 : Model.ProjectTimeRefs.InMetadata(metadata).Count(t => _mapMetadata(t) != t);
        Keyframes = keyframes.Count;
        Notes = notes.Count;
        Items = keyframes.Count + notes.Count + meterChanges + _lines.Count + (_newDuration != _oldDuration ? 1 : 0) + metadataChanges;
    }

    /// <summary>换掉的关键帧个数 (含 BPM 关键帧)。</summary>
    public int Keyframes { get; }

    /// <summary>换掉时刻 (或 Hold 尾) 的 note 个数。</summary>
    public int Notes { get; }

    /// <summary>
    /// 换掉的东西的个数: 关键帧、note、拍号点、判定线 (入点 / 出点)、合成时长、工作区的端点 (构造时的元数据) 各算一个。
    /// </summary>
    public int Items { get; }

    public void Execute()
    {
        foreach (var (line, _, _, s, e) in _lines)
        {
            line.Start = s;
            line.End = e;
        }
        _chart.Duration = _newDuration;
        _keyframes?.Execute();
        _notes?.Execute();
        if (_newMeters is not null) _chart.Meters.SetPoints(_newMeters);
        if (_metadata is not null) _restoreMetadata = Model.ProjectTimeRefs.RewriteMetadata(_metadata, _mapMetadata);
    }

    public void Undo()
    {
        _restoreMetadata?.Invoke();
        _restoreMetadata = null;
        _notes?.Undo();
        _keyframes?.Undo();
        _chart.Duration = _oldDuration;
        foreach (var (line, s, e, _, _) in _lines)
        {
            line.Start = s;
            line.End = e;
        }
        if (_oldMeters is not null) _chart.Meters.SetPoints(_oldMeters);
    }
}

/// <summary>按落点统计去向。Hold 的头尾可能分属两把尺，有多个同级匹配的位置计入母尺。</summary>
public readonly record struct ReboundPositions(int Divided, int Root, int Ambiguous);

/// <summary>
/// 删除一把派生尺子和 (直接或间接) 挂在它上面的所有尺子, 一步撤销。谱面上的时间按设置改挂到同一时刻的刻度，
/// 无匹配或有歧义时回到母尺。工作区两端只回到母尺。删除的尺子不再是显示尺。
/// 撤销时尺子按原来的标识放回原来的位置 (添加顺序), 显示尺的选择和改挂的时间都换回原样。
/// </summary>
public sealed class RemoveRulersCommand : IUndoableCommand
{
    private readonly RulerGraph _graph;
    private readonly Model.ProjectMetadata? _metadata;
    private readonly Stack<(int Index, Ruler Ruler)> _removed = [];
    private readonly ChartTimeRefRewrite _rewrite;
    private List<string>? _oldDisplayRulers;

    public RemoveRulersCommand(Model.Chart chart, RulerId id, string description = "删除尺子", Model.ProjectMetadata? metadata = null,
        RulerRebindMode mode = RulerRebindMode.AnyDivided)
    {
        _graph = chart.Rulers;
        _metadata = metadata;
        Description = description;
        if (id.IsRoot || _graph.Find(id) is null) throw new InvalidOperationException($"尺子 {id} 不能删除。");
        Removed = _graph.GetDependents(id).Prepend(id).ToArray();
        var ids = Removed.ToHashSet();

        // 同一原引用只找一次。撤销、重做沿用本次选择，不再根据当前偏好重新选尺。
        var rebinding = new RulerRebinding(_graph, ids, mode);
        var map = new Dictionary<TimeRef, (TimeRef Target, bool Ambiguous)>();
        var offTick = new HashSet<object>();
        bool unresolved = false;
        int divided = 0, root = 0, ambiguous = 0;
        foreach (var site in Model.ProjectTimeRefs.SitesInChart(chart))
        {
            if (!ids.Contains(site.Time.Ruler)) continue;
            if (!map.TryGetValue(site.Time, out var result))
                map[site.Time] = result = rebinding.Resolve(site.Time);
            if (result.Ambiguous) ambiguous++;
            Count(site, result.Target);
        }

        if (metadata is not null)
            foreach (var site in Model.ProjectTimeRefs.SitesInMetadata(metadata))
                if (ids.Contains(site.Time.Ruler)) Count(site, RebindWorkArea(site.Time));

        _rewrite = new ChartTimeRefRewrite(chart, t => map.TryGetValue(t, out var r) ? r.Target : t, description, metadata, RebindWorkArea);
        Positions = new(divided, root, ambiguous);
        OffTick = offTick.Count;
        if (unresolved) Blocker = "有落点在冻结后，无法确定毫秒位置。请先在毫秒尺上设置 BPM 恢复点，再删除尺子。";

        void Count(Model.TimeRefSite site, TimeRef target)
        {
            if (!double.IsFinite(target.Local)) unresolved = true;
            if (target.Ruler.IsRoot) root++;
            else divided++;
            // 离格按对象数，和 Rebound 一致。Hold 两端或判定线两端都离格只计一次。
            if (!TimeTicks.IsOnTick(target, _graph))
                offTick.Add(site.Keyframe ?? site.Note ?? site.Line ?? (object)(site.Kind, site.Index));
        }
    }

    public string Description { get; }

    /// <summary>第一把是选中的尺子，其后是按依赖顺序排列的子尺。</summary>
    public IReadOnlyList<RulerId> Removed { get; }

    /// <summary>改挂的对象数 (所有种类, 见 <see cref="ChartTimeRefRewrite.Items"/>)。</summary>
    public int Rebound => _rewrite.Items;

    public ReboundPositions Positions { get; }

    /// <summary>例如自由尺起点在无限冻结之后，偏移量既无法换成拍，也没有可保存的毫秒位置。</summary>
    public string? Blocker { get; }

    /// <summary>
    /// 改挂后不在母尺刻度上的东西的个数 (例如三连音的刻度改挂成小数拍; 见 <see cref="TimeTicks.IsOnTick"/>; 数法同 <see cref="Rebound"/>):
    /// 时间不变, 但会作为警告显示在问题栏里。
    /// </summary>
    public int OffTick { get; }

    private TimeRef RebindWorkArea(TimeRef t) => Removed.Contains(t.Ruler) ? _graph.ToRootRef(t) : t;

    public void Execute()
    {
        if (Blocker is not null) throw new InvalidOperationException(Blocker);
        _rewrite.Execute();
        // 先删子尺。记录每一步删除前的位置，撤销时逆序插回，恢复原来的显示顺序。
        for (int i = Removed.Count - 1; i >= 0; i--)
        {
            var id = Removed[i];
            _removed.Push((_graph.IndexOf(id), _graph.Find(id)!));
            if (!_graph.TryRemove(id, out var by))
                throw new InvalidOperationException($"尺子 {id} 不能删除: 被 {string.Join("、", by)} 引用。");
        }
        if (_metadata is null) return;
        _oldDisplayRulers = _metadata.DisplayRulers?.ToList();
        if (_metadata.DisplayRulers is { } shown && shown.RemoveAll(v => Removed.Any(r => r.Value == v)) > 0 && shown.Count == 0)
            _metadata.DisplayRulers = null;
    }

    public void Undo()
    {
        while (_removed.TryPop(out var item)) _graph.Insert(item.Index, item.Ruler);
        _rewrite.Undo();
        if (_metadata is not null) _metadata.DisplayRulers = _oldDisplayRulers?.ToList();
    }
}

/// <summary>
/// 在尺子道里移动尺子 (整体移动落点、拖一端; 见 <see cref="RulerEdits.Shifted"/>、<see cref="RulerEdits.EndpointMoved"/>): 换掉它
/// (和改名的挂在它上面的尺子, 见 <see cref="RulerEdits.MoveChanges"/>) 的定义, 一步撤销。等分数不变, 挂在它刻度上的东西引用的是刻度,
/// 跟着移动, 不用改。拖动时事务里连续的同一把尺子的移动合并成一步 (保留最早的旧定义)。
/// </summary>
public sealed class MoveRulerCommand(RulerGraph graph, IReadOnlyList<(Ruler Old, Ruler New)> changes, string description) : IUndoableCommand
{
    private readonly RulerGraph _graph = graph;
    private readonly List<(Ruler Old, Ruler New)> _changes = changes.ToList();

    public string Description { get; } = description;

    public void Execute()
    {
        foreach (var (_, n) in _changes) _graph.Replace(n);
    }

    public void Undo()
    {
        for (int i = _changes.Count - 1; i >= 0; i--) _graph.Replace(_changes[i].Old);
    }

    public bool TryMerge(IUndoableCommand next)
    {
        if (next is not MoveRulerCommand m || !ReferenceEquals(m._graph, _graph) || m.Description != Description
            || m._changes.Count == 0 || _changes.Count == 0 || m._changes[0].New.Id != _changes[0].New.Id) return false;
        foreach (var (o, n) in m._changes)
        {
            int at = _changes.FindIndex(c => c.Old.Id == n.Id);
            if (at >= 0) _changes[at] = (_changes[at].Old, n);
            else _changes.Add((o, n));
        }
        return true;
    }
}

/// <summary>替换整张 BPM 表 (初始 BPM + 全部 BPM 关键帧), 例如应用 BPM 分析的结果。撤销时原样放回原来的关键帧。</summary>
public sealed class SetTempoCommand(TempoMap tempo, double initialBpm, IEnumerable<TempoKeyframe> keyframes, string description) : IUndoableCommand
{
    private readonly double _oldInitial = tempo.InitialBpm;
    private readonly IReadOnlyList<TempoKeyframe> _old = tempo.Keyframes.ToList();
    private readonly IReadOnlyList<TempoKeyframe> _new = keyframes.ToList();

    public string Description { get; } = description;

    public void Execute()
    {
        tempo.InitialBpm = initialBpm;
        tempo.SetKeyframes(_new);
    }

    public void Undo()
    {
        tempo.InitialBpm = _oldInitial;
        tempo.SetKeyframes(_old, preserveOrder: true);
    }
}
