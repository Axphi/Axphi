namespace Axphi.Core.Timing;

public enum RulerDomain
{
    /// <summary>在"拍"空间里等分, BPM 变化时刻度跟着拍子走。</summary>
    Beat,

    /// <summary>在毫秒空间里等分, 与 BPM 无关。</summary>
    Time,
}

/// <summary>尺子的种类。</summary>
public enum RulerKind
{
    /// <summary>等分尺: 跨度均分为 <see cref="Ruler.DivisionsPerBeat"/> × <see cref="Ruler.Beats"/> 份, 刻度是整数格。</summary>
    Divided,

    /// <summary>
    /// 自由尺 (毫秒尺): 跨度里的位置是连续的毫秒, 局部坐标 = 离起点的毫秒数, 刻度是整毫秒 (同 T0)。
    /// 是 DAG 的终点: 别的尺子不能挂在它上面, 也不能在它上面创建尺子。
    /// </summary>
    Free,
}

/// <summary>
/// 一把尺子 (不可变)。派生尺子由两个端点 (可引用任意尺子) 和等分方式定义,
/// 跨度被均分为 <see cref="DivisionsPerBeat"/> × <see cref="Beats"/> 份。
/// 依赖关系构成 DAG, 由 <see cref="RulerGraph"/> 维护。
/// </summary>
public sealed record Ruler
{
    public required RulerId Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public RulerDomain Domain { get; init; } = RulerDomain.Beat;

    /// <summary>种类: 等分尺 (默认) 或自由尺 (见 <see cref="RulerKind.Free"/>; 自由尺忽略等分数和拍数)。</summary>
    public RulerKind Kind { get; init; } = RulerKind.Divided;

    /// <summary>自由尺 (局部坐标是离起点的毫秒数)。</summary>
    public bool IsFree => Kind == RulerKind.Free;

    /// <summary>起点。根尺子忽略此项。</summary>
    public TimeRef Start { get; init; }

    /// <summary>终点。根尺子忽略此项。</summary>
    public TimeRef End { get; init; }

    /// <summary>一拍几份。</summary>
    public int DivisionsPerBeat { get; init; } = 1;

    /// <summary>几拍。</summary>
    public int Beats { get; init; } = 1;

    public bool Visible { get; init; } = true;
    public bool SnapEnabled { get; init; } = true;

    public bool IsRoot => Id.IsRoot;

    /// <summary>跨度内的总份数 (刻度 0..Segments)。自由尺没有份数 (是 1; 它的刻度范围见 <see cref="RulerGraph.MaxLocal"/>)。</summary>
    public int Segments => DivisionsPerBeat * Beats;

    public static Ruler BeatRoot { get; } = new() { Id = RulerId.Beat, Name = "节拍", Domain = RulerDomain.Beat };
    public static Ruler TimeRoot { get; } = new() { Id = RulerId.Time, Name = "毫秒", Domain = RulerDomain.Time, SnapEnabled = false };

    /// <summary>是否影响时间解析 (仅改名/显隐/吸附不影响)。</summary>
    internal bool SameDefinition(Ruler other) =>
        Id == other.Id && Domain == other.Domain && Kind == other.Kind && Start == other.Start && End == other.End
        && DivisionsPerBeat == other.DivisionsPerBeat && Beats == other.Beats;
}
