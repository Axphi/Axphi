using Axphi.Core.Animation;
using Axphi.Core.Model;

namespace Axphi.Presentation.Problems;

/// <summary>问题的级别。</summary>
public enum ProblemLevel
{
    /// <summary>错误: 有东西算不出来 (表达式语法 / 运行错误、循环引用、超时停用, 缓动公式非法), 用了退路值。</summary>
    Error,

    /// <summary>警告: 还能用, 但效果打了折扣 (缓动和关键帧冲突退化为线性, 缓动公式的值被截取), 或者时间不在刻度上。</summary>
    Warning,
}

/// <summary>问题从哪里来 (决定跳过去之后打开什么: 表达式编辑框还是缓动面板)。</summary>
public enum ProblemSource
{
    /// <summary>属性表达式。</summary>
    PropertyExpression,

    /// <summary>关键帧值槽的表达式。</summary>
    KeyframeExpression,

    /// <summary>缓动公式 (数学表达式缓动) 本身: 非法, 或有值被截取。</summary>
    EasingFormula,

    /// <summary>缓动和关键帧冲突 (公式两端值相同而前后关键帧的值不同, 退化为线性)。</summary>
    EasingConflict,

    /// <summary>时间不在刻度上 (例如删除尺子时改挂到母尺的三连音刻度; 见 <see cref="OffTickProblems"/>)。</summary>
    OffTick,
    Tempo,
}

/// <summary>
/// 问题的位置 (模型对象的引用, 不是界面对象): 属性所属的判定线 (谱面级属性 BPM 为 null)、note (判定线属性为 null)、
/// 属性和它的 Id、关键帧 (属性表达式为 null) 和值槽 (<see cref="InSlot"/>: 双向关键帧的进入值)。
/// 不是属性的时间位置 (<see cref="Site"/> 不为 null: note 的时刻、判定线入点 / 出点、拍号点、合成结尾、工作区两端) 没有属性,
/// <see cref="PropertyName"/> 是它的说法 (例如 "入点")。
/// </summary>
public sealed record ProblemLocation(JudgeLine? Line, Note? Note, IAnimatedProperty? Property, string PropertyId, string PropertyName)
{
    /// <summary>不是属性的时间位置的种类 (关键帧和属性的问题为 null)。</summary>
    public TimeRefKind? Site { get; init; }

    /// <summary>时间位置的时间引用 (<see cref="Site"/> 的; 拍号点按它找)。</summary>
    public Core.Timing.TimeRef? Time { get; init; }

    public IKeyframe? Keyframe { get; init; }

    public bool InSlot { get; init; }

    /// <summary>关键帧的时刻 (毫秒); 没有关键帧时为 null。</summary>
    public double? TimeMs { get; init; }
}

/// <summary>
/// 一个问题: 级别、来源、原因 (<see cref="Message"/>)、位置 (<see cref="Location"/>), 以及给列表显示的位置文字 (<see cref="LocationText"/>)。
/// </summary>
public sealed record Problem(ProblemLevel Level, ProblemSource Source, string Message, ProblemLocation Location)
{
    /// <summary>列表里显示的位置, 例如 "判定线 1 · 旋转 · 00:01.500"。由 <see cref="ProblemService"/> 填写。</summary>
    public string LocationText { get; init; } = "";

    public bool IsError => Level == ProblemLevel.Error;

    public bool IsWarning => Level == ProblemLevel.Warning;

    /// <summary>来源的简称 (列表里原因前面的小标签)。</summary>
    public string SourceText => Source switch
    {
        ProblemSource.PropertyExpression => "表达式",
        ProblemSource.KeyframeExpression => "关键帧表达式",
        ProblemSource.EasingFormula => "缓动公式",
        ProblemSource.Tempo => "BPM",
        ProblemSource.OffTick => "刻度",
        _ => "缓动",
    };

    /// <summary>悬停提示: 完整的原因和位置。</summary>
    public string ToolTip => $"{SourceText}: {Message}\n{LocationText}";
}
