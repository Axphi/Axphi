namespace Axphi.Core.Timing;

/// <summary>删除尺子后，哪些等分尺可以接收原来的落点。所有模式都保持时刻不变。</summary>
public enum RulerRebindMode
{
    AnyDivided,
    Ancestors,
    RootOnly,
}

/// <summary>在删除前的尺子图上找重合的刻度。直接上级优先，再沿两端逐层往上找。</summary>
internal sealed class RulerRebinding(RulerGraph graph, IReadOnlySet<RulerId> removed, RulerRebindMode mode)
{
    private readonly Dictionary<RulerId, Ruler[][]> _levels = [];
    private Ruler[]? _others;

    public (TimeRef Target, bool Ambiguous) Resolve(TimeRef time)
    {
        var root = graph.ToRootRef(time);
        if (mode == RulerRebindMode.RootOnly || root.Ruler != RulerId.Beat
            || graph.Find(time.Ruler) is not { Domain: RulerDomain.Beat, IsFree: false } from)
            return (root, false);

        double ms = graph.ToMs(time);
        if (!double.IsFinite(ms)) return (root, false);
        if (!_levels.TryGetValue(from.Id, out var levels))
            _levels[from.Id] = levels = Ancestors(from).ToArray();
        foreach (var level in levels)
            if (Match(level) is { } result) return result;

        // 没有原来的联动可保留时，母尺有刻度就不新建联动。显示尺的覆盖顺序不参与选择。
        if (mode == RulerRebindMode.AnyDivided && !TimeTicks.IsOnTick(root, graph))
        {
            _others ??= graph.Rulers.Where(r => r.Visible && r.SnapEnabled && Usable(r)).ToArray();
            if (Match(_others) is { } result) return result;
        }
        return (root, false);

        (TimeRef Target, bool Ambiguous)? Match(Ruler[] candidates)
        {
            TimeRef? match = null;
            foreach (var r in candidates)
            {
                double local = graph.ToLocal(r.Id, ms);
                double tick = Math.Round(local);
                if (tick < 0 || tick > r.Segments || !(Math.Abs(local - tick) < TimeTicks.Tolerance)) continue;
                var target = new TimeRef(r.Id, tick);
                // 冻结两端的拍数相同，必须核对最终写入的刻度实际在哪一毫秒。
                if (!(Math.Abs(graph.ToMs(target) - ms) < 0.01)) continue;
                if (match.HasValue) return (root, true);
                match = target;
            }
            return match is { } t ? (t, false) : null;
        }
    }

    private bool Usable(Ruler r) => !r.IsRoot && !r.IsFree && r.Domain == RulerDomain.Beat
        && !removed.Contains(r.Id) && r.Segments > 0
        && graph.ToBeat(r.Start) != graph.ToBeat(r.End)
        && double.IsFinite(graph.ToMs(r.Start)) && double.IsFinite(graph.ToMs(r.End));

    private IEnumerable<Ruler[]> Ancestors(Ruler from)
    {
        var seen = new HashSet<RulerId>();
        Ruler[] level = [from];
        while (level.Length > 0)
        {
            // 一起删掉的中间尺也要继续往上找，但不能接收落点。
            level = level.SelectMany(r => new[] { r.Start.Ruler, r.End.Ruler })
                .Where(id => !id.IsRoot && seen.Add(id)).Select(id => graph.Find(id)!).ToArray();
            var kept = level.Where(Usable).ToArray();
            if (kept.Length > 0) yield return kept;
        }
    }
}
