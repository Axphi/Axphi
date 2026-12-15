namespace Axphi.Core.Timing;

public enum RulerDomain
{
    /// <summary>在"拍"空间里等分, BPM 变化时刻度跟着拍子走。</summary>
    Beat,

    /// <summary>在毫秒空间里等分, 与 BPM 无关。</summary>
    Time,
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

    /// <summary>跨度内的总份数 (刻度 0..Segments)。</summary>
    public int Segments => DivisionsPerBeat * Beats;

    public static Ruler BeatRoot { get; } = new() { Id = RulerId.Beat, Name = "节拍", Domain = RulerDomain.Beat };
    public static Ruler TimeRoot { get; } = new() { Id = RulerId.Time, Name = "毫秒", Domain = RulerDomain.Time, SnapEnabled = false };

    /// <summary>是否影响时间解析 (仅改名/显隐/吸附不影响)。</summary>
    internal bool SameDefinition(Ruler other) =>
        Id == other.Id && Domain == other.Domain && Start == other.Start && End == other.End
        && DivisionsPerBeat == other.DivisionsPerBeat && Beats == other.Beats;
}
