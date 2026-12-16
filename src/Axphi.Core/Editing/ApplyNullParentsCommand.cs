using Axphi.Core.Animation;
using Axphi.Core.History;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;

namespace Axphi.Core.Editing;

/// <summary>
/// 应用"分析父子关系"的候选 (一条撤销记录): 每个候选新建一条空对象线 (普通判定线, 名字 "空对象线 n", 不透明度 0, 没有 note),
/// 放在组里第一条线的轨道前面; 组内各线的父级设为它, 位置和旋转换成换算好的局部动画。
/// 世界运动在容差内不变 (见 <see cref="NullParentPlanner"/>)。
/// </summary>
public sealed class ApplyNullParentsCommand : IUndoableCommand
{
    /// <summary>空对象线的名字前缀。</summary>
    public const string NullLineNamePrefix = "空对象线 ";

    private readonly Chart _chart;
    private readonly List<Entry> _entries = [];

    private sealed class Entry
    {
        public required JudgeLine NullLine { get; init; }
        /// <summary>空对象线放在这条线的轨道前面 (组里轨道顺序的第一条线)。</summary>
        public string? Before { get; init; }
        public LineTrack? Track { get; set; }
        public required List<(JudgeLine Line, LineState Old, LineState New)> Members { get; init; }
    }

    private sealed record LineState(string? ParentId, Vec2 PositionInitial, IReadOnlyList<Keyframe<Vec2>> PositionKeys,
        double RotationInitial, IReadOnlyList<Keyframe<double>> RotationKeys)
    {
        public static LineState Of(JudgeLine line) => new(line.ParentId,
            line.Properties.Position.InitialValue, [.. line.Properties.Position.Keyframes],
            line.Properties.Rotation.InitialValue, [.. line.Properties.Rotation.Keyframes]);

        public void ApplyTo(JudgeLine line)
        {
            line.ParentId = ParentId;
            var p = line.Properties;
            p.Position.InitialValue = PositionInitial;
            p.Position.SetAll(PositionKeys);
            p.Rotation.InitialValue = RotationInitial;
            p.Rotation.SetAll(RotationKeys);
        }
    }

    /// <param name="chart">要修改的谱面 (候选可以是在它的副本上分析出来的, 按判定线 Id 对应)。</param>
    /// <exception cref="InvalidOperationException">两个候选涉及同一条线, 或者线不存在 / 已经有父级。</exception>
    public ApplyNullParentsCommand(Chart chart, IEnumerable<NullParentCandidate> candidates)
    {
        _chart = chart;
        var used = new HashSet<string>();
        var names = chart.Lines.Select(l => l.Name).ToHashSet();
        int number = 1;
        var trackOrder = chart.Layout.Descendants().OfType<LineTrack>().Select((t, i) => (t.LineId, i))
            .ToDictionary(x => x.LineId, x => x.i);

        foreach (var c in candidates)
        {
            foreach (var id in c.LineIds)
                if (!used.Add(id)) throw new InvalidOperationException("同一条判定线不能同时属于两个空对象线。");

            while (names.Contains(NullLineNamePrefix + number)) number++;
            string name = NullLineNamePrefix + number;
            names.Add(name);

            var plan = c.Plan;
            var nullLine = new JudgeLine { Name = name };
            var np = nullLine.Properties;
            np.Opacity.InitialValue = 0;
            np.Position.InitialValue = plan.PositionInitial;
            np.Position.SetAll(plan.PositionKeys);
            np.Rotation.InitialValue = plan.RotationInitial;
            np.Rotation.SetAll(plan.RotationKeys);

            var members = new List<(JudgeLine, LineState, LineState)>();
            foreach (var m in plan.Members)
            {
                var line = chart.FindLine(m.LineId) ?? throw new InvalidOperationException($"判定线 {m.LineId} 不存在。");
                if (line.ParentId is not null) throw new InvalidOperationException($"{line.Name} 已经有父级。");
                members.Add((line, LineState.Of(line),
                    new LineState(nullLine.Id, m.PositionInitial, m.PositionKeys, m.RotationInitial, m.RotationKeys)));
            }

            // 放在组里 (轨道顺序) 第一条线的前面
            var before = c.LineIds.Where(trackOrder.ContainsKey).OrderBy(id => trackOrder[id]).FirstOrDefault();
            _entries.Add(new Entry { NullLine = nullLine, Before = before, Members = members });
        }
    }

    public string Description => "分析父子关系";

    /// <summary>新建的空对象线 (按候选顺序)。</summary>
    public IReadOnlyList<JudgeLine> NullLines => _entries.Select(e => e.NullLine).ToList();

    public void Execute()
    {
        foreach (var e in _entries)
        {
            // 执行时再定位 (先插入的空对象线会让同一线组里后面的下标后移)
            var anchor = e.Before is null ? null : _chart.Layout.FindTrack(e.Before);
            var group = anchor?.Parent ?? _chart.Layout;
            int index = anchor is null ? group.Children.Count : group.IndexOf(anchor);
            _chart.AddLine(e.NullLine, group, index, track: e.Track);
            e.Track = _chart.Layout.FindTrack(e.NullLine.Id);
            foreach (var (line, _, @new) in e.Members) @new.ApplyTo(line);
        }
    }

    public void Undo()
    {
        for (int i = _entries.Count - 1; i >= 0; i--)
        {
            var e = _entries[i];
            foreach (var (line, old, _) in e.Members) old.ApplyTo(line);
            _chart.RemoveLine(e.NullLine.Id);
        }
    }
}
