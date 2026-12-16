using Axphi.Core.History;
using Axphi.Core.Timing;

namespace Axphi.Core.Editing;

/// <summary>替换拍号表 (添加 / 修改 / 删除拍号点都走这里: 记下整张表的前后两份)。拍号不影响毫秒时间, 只影响小节分组。</summary>
public sealed class SetMetersCommand(MeterMap meters, IEnumerable<MeterPoint> newPoints, string description) : IUndoableCommand
{
    private readonly IReadOnlyList<MeterPoint> _old = meters.Points.ToList();
    private readonly IReadOnlyList<MeterPoint> _new = MeterMap.Normalize(newPoints);

    public string Description { get; } = description;

    /// <summary>整理后的新拍号表。</summary>
    public IReadOnlyList<MeterPoint> NewPoints => _new;

    /// <summary>执行后拍号表是否真的会变。</summary>
    public bool ChangesAnything => !_new.SequenceEqual(_old);

    public void Execute() => meters.SetPoints(_new);

    public void Undo() => meters.SetPoints(_old);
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

/// <summary>删除一把没被任何东西引用的派生尺子 (调用方先检查, 见 <see cref="Model.Chart.TryRemoveRuler"/>)。撤销时重新加回 (排在最后)。</summary>
public sealed class RemoveRulerCommand(RulerGraph graph, Ruler ruler, string description = "删除尺子") : IUndoableCommand
{
    public string Description { get; } = description;

    public void Execute()
    {
        if (!graph.TryRemove(ruler.Id, out var by))
            throw new InvalidOperationException($"尺子 {ruler.Id} 不能删除" + (by.Count > 0 ? $": 被 {string.Join("、", by)} 引用。" : "。"));
    }

    public void Undo() => graph.Add(ruler);
}
