using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Expressions;

namespace Axphi.Presentation.Problems;

/// <summary>谱面里的一个属性和它的主人 (判定线 / note; BPM 都为 null), 供问题的来源遍历。</summary>
public readonly record struct ProblemProperty(JudgeLine? Line, Note? Note, string Id, string Name, IAnimatedProperty Property)
{
    public ProblemLocation Location(IKeyframe? keyframe = null, bool inSlot = false, double? ms = null) =>
        new(Line, Note, Property, Id, Name) { Keyframe = keyframe, InSlot = inSlot, TimeMs = ms };
}

/// <summary>一次检查用到的东西: 谱面、表达式引擎、游标时刻 (属性表达式在这一刻求值, 同时间线轨道头)。</summary>
public sealed class ProblemContext(Chart chart, ExpressionRuntime expressions, double playheadMs)
{
    public Chart Chart { get; } = chart;

    public ExpressionRuntime Expressions { get; } = expressions;

    public double PlayheadMs { get; } = playheadMs;

    public ITimeResolver Time => Chart.Time;

    /// <summary>
    /// 要检查的属性: BPM, 然后每条判定线的属性和它每个 note 的属性 (按 <see cref="PropertyCatalog"/> 的顺序)。
    /// 合法模式下隐藏的非法属性不检查 (不参与求值, 时间线上也看不到)。
    /// </summary>
    public IEnumerable<ProblemProperty> Properties()
    {
        yield return new(null, null, "bpm", "BPM", Chart.TempoProperty);
        var lineProps = PropertyCatalog.Visible(PropertyCatalog.Line, Chart.IsIllegalMode).ToList();
        var noteProps = PropertyCatalog.Visible(PropertyCatalog.Note, Chart.IsIllegalMode).ToList();
        foreach (var line in Chart.Lines)
        {
            foreach (var d in lineProps) yield return new(line, null, d.Id, d.DisplayName, d.Get(line));
            foreach (var note in line.Notes)
                foreach (var d in noteProps) yield return new(line, note, d.Id, d.DisplayName, d.Get(note));
        }
    }
}

/// <summary>问题的一个来源。</summary>
public interface IProblemProvider
{
    /// <summary>结果和游标时刻有关 (游标停下后要重新检查)。</summary>
    bool DependsOnPlayhead { get; }

    /// <summary>把找到的问题加进 <paramref name="into"/>。</summary>
    void Collect(ProblemContext context, List<Problem> into);
}

/// <summary>
/// 表达式错误的检查 (问题栏和时间线上的错误标记共用, 两处的结论一致):
/// 运行错误只在求值时才知道, 所以先求一次值再向 <see cref="ExpressionRuntime"/> 要错误。
/// </summary>
public static class ExpressionChecks
{
    /// <summary>属性表达式在 <paramref name="ms"/> 处的错误 (语法、运行、循环引用、超时停用); 没有启用的表达式或没有错误时为 null。</summary>
    public static string? PropertyError(ExpressionRuntime runtime, IAnimatedProperty property, double ms, ITimeResolver time)
    {
        if (property is not IExpressionTarget { ExpressionEnabled: true }) return null;
        property.EvaluateBoxed(ms, time);
        return runtime.ErrorOf(property);
    }

    /// <summary>关键帧值槽的表达式在关键帧时刻的错误; 值槽没有表达式或没有错误时为 null。</summary>
    public static string? KeyframeError(ExpressionRuntime runtime, IAnimatedProperty property, IKeyframe keyframe, bool inSlot, ITimeResolver time)
    {
        if (keyframe.ExpressionOf(inSlot) is null) return null;
        property.EvaluateSlotBoxed(keyframe, inSlot, time.ToMs(keyframe.Time), time);
        return runtime.KeyframeErrorOf(property, keyframe, inSlot);
    }
}

/// <summary>属性表达式的错误 (在游标处求值, 同时间线轨道头上的错误标记)。</summary>
public sealed class PropertyExpressionProblems : IProblemProvider
{
    public bool DependsOnPlayhead => true;

    public void Collect(ProblemContext context, List<Problem> into)
    {
        foreach (var p in context.Properties())
            if (ExpressionChecks.PropertyError(context.Expressions, p.Property, context.PlayheadMs, context.Time) is { } error)
                into.Add(new Problem(ProblemLevel.Error, ProblemSource.PropertyExpression, error, p.Location()));
    }
}

/// <summary>关键帧表达式的错误 (每个值槽在关键帧的时刻求值, 同时间线上关键帧的错误标记)。</summary>
public sealed class KeyframeExpressionProblems : IProblemProvider
{
    public bool DependsOnPlayhead => false;

    public void Collect(ProblemContext context, List<Problem> into)
    {
        foreach (var p in context.Properties())
        {
            if (!p.Property.SupportsKeyframeExpressions) continue;
            foreach (var k in p.Property.KeyframeList)
            {
                if (!k.HasExpression) continue;
                double ms = context.Time.ToMs(k.Time);
                foreach (bool inSlot in (ReadOnlySpan<bool>)[true, false])
                    if (ExpressionChecks.KeyframeError(context.Expressions, p.Property, k, inSlot, context.Time) is { } error)
                        into.Add(new Problem(ProblemLevel.Error, ProblemSource.KeyframeExpression, error, p.Location(k, inSlot, ms)));
            }
        }
    }
}

/// <summary>
/// 缓动的问题, 只看真正用到缓动的段 (相邻且时刻不同的两个关键帧, 缓动按缓动方向取, 见 <see cref="EasingConflicts"/>):
/// 公式非法 (错误, 按线性求值)、公式的值被截取 (警告)、和关键帧冲突退化为线性 (警告, 与缓动面板的提示相同)。
/// 位置是缓动所在的关键帧。
/// </summary>
public sealed class EasingProblems : IProblemProvider
{
    /// <summary>公式非法时附在原因后面: 这一段按线性求值。</summary>
    public const string LinearSuffix = " (按线性求值)";

    public bool DependsOnPlayhead => false;

    public void Collect(ProblemContext context, List<Problem> into)
    {
        var time = context.Time;
        foreach (var p in context.Properties())
        {
            var prop = p.Property;
            if (prop.KeyframeList.Count < 2) continue;
            if (prop.ValueType != typeof(double) && prop.ValueType != typeof(Vec2)) continue;
            if (!PropertyRules.AllowsEasing(prop, context.Chart.IsIllegalMode)) continue;
            foreach (var (from, to, fromMs, toMs) in EasingConflicts.Segments(prop, time))
            {
                var owner = EasingConflicts.OwnerOf(from, to, time);
                if (owner.Easing is not MathEasing m) continue;
                var at = p.Location(owner, ms: ReferenceEquals(owner, from) ? fromMs : toMs);
                if (m.Error is { } error)
                {
                    into.Add(new Problem(ProblemLevel.Error, ProblemSource.EasingFormula, error + LinearSuffix, at));
                    continue;
                }
                if (m.Warning is { } warning)
                    into.Add(new Problem(ProblemLevel.Warning, ProblemSource.EasingFormula, warning, at));
                if (EasingConflicts.DegradesToLinear(prop, from, to, time, m))
                    into.Add(new Problem(ProblemLevel.Warning, ProblemSource.EasingConflict, EasingConflicts.LinearFallbackMessage, at));
            }
        }
    }
}
