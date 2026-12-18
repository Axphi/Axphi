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
    private readonly Model.Chart _chart;
    private readonly Ruler _old;
    private readonly Ruler _new;
    private readonly List<(Ruler Old, Ruler New)> _dependents = [];
    private readonly List<(Model.JudgeLine Line, TimeRef? Start, TimeRef? End, TimeRef? NewStart, TimeRef? NewEnd)> _lines = [];
    private readonly TimeRef _oldDuration;
    private readonly TimeRef _newDuration;
    private readonly KeyframesCommand? _keyframes;
    private readonly SetNoteTimesCommand? _notes;
    private readonly IReadOnlyList<MeterPoint>? _oldMeters;
    private readonly IReadOnlyList<MeterPoint>? _newMeters;
    private readonly Model.ProjectMetadata? _metadata;
    private readonly Func<TimeRef, TimeRef> _map;
    private Action? _restoreMetadata;

    public EditRulerCommand(Model.Chart chart, Ruler newDefinition, string description, Model.ProjectMetadata? metadata = null)
    {
        _metadata = metadata;
        _chart = chart;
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
        TimeRef Map(TimeRef t) => t.Ruler == id ? map[t] : t;
        TimeRef? MapN(TimeRef? t) => t is { } v ? Map(v) : null;
        // 元数据 (不进撤销栈的编辑器状态) 执行时可能已经和构造时不同: 不认识的引用原样保留
        _map = t => t.Ruler == id && map.TryGetValue(t, out var v) ? v : t;

        _oldDuration = chart.Duration;
        _newDuration = Map(chart.Duration);
        foreach (var r in _graph.Rulers)
        {
            if (r.IsRoot || r.Id == id || (r.Start.Ruler != id && r.End.Ruler != id)) continue;
            _dependents.Add((r, r with { Start = Map(r.Start), End = Map(r.End) }));
        }

        var keyframes = new List<KeyframeChange>();
        var notes = new List<(Model.Note, TimeRef, TimeRef?)>();
        void Keys(Animation.IAnimatedProperty p)
        {
            foreach (var k in p.KeyframeList)
                if (k.Time.Ruler == id && Map(k.Time) != k.Time) keyframes.Add(new KeyframeChange(p, k, k.WithTime(Map(k.Time))));
        }
        foreach (var p in Model.ProjectTimeRefs.AnimatedProperties(chart)) Keys(p);
        foreach (var line in chart.Lines)
        {
            if (line.Start?.Ruler == id || line.End?.Ruler == id)
                _lines.Add((line, line.Start, line.End, MapN(line.Start), MapN(line.End)));
            foreach (var note in line.Notes)
                if (note.HitTime.Ruler == id || note.HoldEnd?.Ruler == id)
                    notes.Add((note, Map(note.HitTime), MapN(note.HoldEnd)));
        }
        if (keyframes.Count > 0) _keyframes = new KeyframesCommand(description, keyframes);
        if (chart.Meters.Points.Any(m => m.Time.Ruler == id))
        {
            _oldMeters = chart.Meters.Points.ToList();
            _newMeters = _oldMeters.Select(m => m with { Time = Map(m.Time) }).ToList();
        }
        if (notes.Count > 0) _notes = new SetNoteTimesCommand(notes, description);
        MovedReferences = map.Count(kv => kv.Value.Ruler != id);
    }

    /// <summary>
    /// 一个时间在新定义下的写法 (位置不变): 原来在刻度上的, 新尺子上同一位置也有刻度 (且在范围内) 时用那个刻度;
    /// 原来是尺子上的小数位置的, 在范围内时仍用尺子上的小数位置; 否则换成 B0 的拍 (冻结中换成 T0 的毫秒)。
    /// </summary>
    private TimeRef Rebase(TimeRef t, double ms, double beat)
    {
        int n = _new.Segments;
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
        foreach (var (line, _, _, s, e) in _lines)
        {
            line.Start = s;
            line.End = e;
        }
        _chart.Duration = _newDuration;
        _keyframes?.Execute();
        _notes?.Execute();
        if (_newMeters is not null) _chart.Meters.SetPoints(_newMeters);
        if (_metadata is not null) _restoreMetadata = Model.ProjectTimeRefs.RewriteMetadata(_metadata, _map);
    }

    public void Undo()
    {
        _restoreMetadata?.Invoke();
        _notes?.Undo();
        _keyframes?.Undo();
        _chart.Duration = _oldDuration;
        foreach (var (line, s, e, _, _) in _lines)
        {
            line.Start = s;
            line.End = e;
        }
        foreach (var (d, _) in _dependents) _graph.Replace(d);
        _graph.Replace(_old);
        // 拍号点按尺子解析: 换回旧定义之后再放回
        if (_oldMeters is not null) _chart.Meters.SetPoints(_oldMeters);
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
        tempo.SetKeyframes(_old);
    }
}
