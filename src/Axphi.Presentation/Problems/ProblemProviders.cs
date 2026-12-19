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

/// <summary>一次检查用到的东西: 谱面、表达式引擎、游标时刻 (属性表达式在这一刻求值, 同时间线轨道头)、工程元数据 (工作区等, 可以没有)。</summary>
public sealed class ProblemContext(Chart chart, ExpressionRuntime expressions, double playheadMs, ProjectMetadata? metadata = null)
{
    public Chart Chart { get; } = chart;

    public ProjectMetadata? Metadata { get; } = metadata;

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

/// <summary>
/// 不在刻度上的时间 (警告; 见 <see cref="TimeTicks.IsOnTick"/>): 工程里所有的时间位置 (<see cref="ProjectTimeRefs"/> 的唯一清单:
/// note 的时刻和 Hold 尾、判定线入点 / 出点、所有关键帧 (含 BPM)、拍号点、合成结尾、工作区两端), 母尺上不在最小单位上的、
/// 派生尺子上不在整数格上的、T0 和自由尺上不是整毫秒的。时间是准确的 (例如删除尺子时改挂到母尺上的三连音刻度), 只是不能再通过放置得到。
/// <para>
/// 同一处的合成一条 (几千个也不会刷屏), 跳到其中最早的一个: 每条判定线 (和 BPM) 的每个属性的关键帧一条 (这条线上所有 note 的同一属性合在一起),
/// 每条判定线上的 note (时刻和 Hold 尾) 一条, 拍号点一条; 判定线入点、出点, 合成结尾, 工作区开头、结尾各自一条。
/// </para>
/// </summary>
public sealed class OffTickProblems : IProblemProvider
{
    public bool DependsOnPlayhead => false;

    /// <summary>落在母尺 (B0 / T0) 上的: 多半是删除尺子时改挂过来的。</summary>
    public const string RootMessage = "不在刻度上 (删除尺子时改挂到母尺, 时间不变)";

    /// <summary>别的尺子上的 (原因不明)。</summary>
    public const string OtherMessage = "不在任何刻度上";

    public void Collect(ProblemContext context, List<Problem> into)
    {
        var chart = context.Chart;
        var rulers = chart.Rulers;
        var sites = ProjectTimeRefs.SitesInChart(chart);
        if (context.Metadata is { } meta) sites = sites.Concat(ProjectTimeRefs.SitesInMetadata(meta));
        var groups = new Dictionary<(TimeRefKind Kind, JudgeLine? Line, bool NoteProperty, string? Property), List<TimeRefSite>>();
        var order = new List<(TimeRefKind Kind, JudgeLine? Line, bool NoteProperty, string? Property)>();
        foreach (var s in sites)
        {
            if (TimeTicks.IsOnTick(s.Time, rulers)) continue;
            var key = s.Kind switch
            {
                TimeRefKind.Keyframe => (s.Kind, s.Line, s.Note is not null, s.PropertyId),
                TimeRefKind.NoteHoldEnd => (TimeRefKind.NoteHit, s.Line, false, (string?)null),
                _ => (s.Kind, s.Line, false, (string?)null),
            };
            if (!groups.TryGetValue(key, out var list))
            {
                groups[key] = list = [];
                order.Add(key);
            }
            list.Add(s);
        }
        foreach (var key in order)
        {
            var list = groups[key];
            var first = list.MinBy(s => Ms(s.Time));
            double ms = Ms(first.Time);
            string reason = list.All(s => s.Time.Ruler.IsRoot) ? RootMessage : OtherMessage;
            string what = key.Kind switch
            {
                TimeRefKind.Keyframe => "关键帧",
                TimeRefKind.NoteHit => " note ",
                TimeRefKind.MeterPoint => "拍号点",
                _ => "",
            };
            string message = list.Count > 1 ? $"{list.Count} 个{what}{reason} (跳到最早的一个)" : what.TrimStart() + reason;
            var location = first.Kind == TimeRefKind.Keyframe
                ? new ProblemLocation(first.Line, first.Note, first.Property, first.PropertyId ?? "", first.PropertyName ?? "")
                    { Keyframe = first.Keyframe, TimeMs = ms }
                : new ProblemLocation(first.Line, first.Note, null, "", SiteName(first.Kind)) { Site = first.Kind, Time = first.Time, TimeMs = ms };
            into.Add(new Problem(ProblemLevel.Warning, ProblemSource.OffTick, message, location));
        }

        double Ms(TimeRef t) => context.Time.ToMs(t);
    }

    /// <summary>不是属性的时间位置的说法 (位置文字里用)。</summary>
    public static string SiteName(TimeRefKind kind) => kind switch
    {
        TimeRefKind.Duration => "合成结尾",
        TimeRefKind.MeterPoint => "拍号点",
        TimeRefKind.LineStart => "入点",
        TimeRefKind.LineEnd => "出点",
        TimeRefKind.NoteHit => "note 时刻",
        TimeRefKind.NoteHoldEnd => "Hold 尾",
        TimeRefKind.WorkAreaStart => "工作区开头",
        TimeRefKind.WorkAreaEnd => "工作区结尾",
        _ => "关键帧",
    };
}

public sealed class TempoProblems : IProblemProvider
{
    public bool DependsOnPlayhead => false;

    public void Collect(ProblemContext context, List<Problem> into)
    {
        var bpm = new ProblemProperty(null, null, "bpm", "BPM", context.Chart.TempoProperty);
        foreach (var issue in context.Chart.Tempo.Issues)
            into.Add(new(issue.IsError ? ProblemLevel.Error : ProblemLevel.Warning, ProblemSource.Tempo,
                issue.Message, bpm.Location(issue.Key, ms: issue.Ms)));
    }
}
