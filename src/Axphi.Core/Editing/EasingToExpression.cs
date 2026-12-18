using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Timing;

namespace Axphi.Core.Editing;

/// <summary>
/// 缓动"转成表达式": 把一段的缓动 (包括幅度 k) 写进两端关键帧的值表达式, 求值结果与原来相同, 这一段的缓动改成线性 (不再起作用)。
/// <para>写法 (最简单的精确写法): 同一属性所有转换的段合成一个表达式 (<see cref="EasingScript.Segment"/> 的分支, 按时间先后),
/// 写进每一段起点的离开值槽和终点的进入值槽 (普通关键帧就是它的值表达式)。表达式按 <c>time</c> 判断落在哪一段,
/// 用转换时的关键帧时刻 (毫秒) 和两端的值算出原来的曲线; 不在任何一段时返回 <c>value</c> (这个值槽原来的常量),
/// 所以这些值槽在别的段里 (例如前一段的终点) 与原来相同。两端都在同一时刻求值、结果相同, 线性插值后还是它。</para>
/// <para>代价: 时刻和两端的值在转换时固定。之后挪动关键帧、改 BPM 或改关键帧的值, 曲线不跟着变
/// (仍在原来的时间范围里按原来的值动, 范围外是值槽的常量); 要再调整就改表达式, 或撤销后重新转换。</para>
/// <para>只转换两端值槽都是常量的段 (已有表达式的值槽不覆盖), BPM (不支持表达式) 和已是线性的段不转换。</para>
/// </summary>
public static class EasingToExpression
{
    /// <summary>转换结果: 要执行的关键帧变化 (作为一条命令), 转换了几段, 因已有表达式或是 BPM 跳过了几段。</summary>
    public sealed record Result(IReadOnlyList<KeyframeChange> Changes, int Converted, int Skipped);

    /// <summary>
    /// 转换这些段 (每段是同一属性里相邻的两个关键帧, 按时间先后)。<paramref name="direction"/> 决定缓动存在哪一端
    /// (到下一个: 起点; 从上一个: 终点), 转换后那一端的缓动改成线性。
    /// </summary>
    public static Result Convert(IEnumerable<(IAnimatedProperty Property, IKeyframe From, IKeyframe To)> segments,
        ITimeResolver time, EasingDirection direction)
    {
        var changes = new List<KeyframeChange>();
        int converted = 0, skipped = 0;
        foreach (var group in segments.GroupBy(s => s.Property, ReferenceEqualityComparer.Instance))
        {
            var property = (IAnimatedProperty)group.Key!;
            if (property is TempoProperty || (property.ValueType != typeof(double) && property.ValueType != typeof(Vec2)))
            {
                skipped += group.Count();
                continue;
            }
            var todo = new List<(IKeyframe From, IKeyframe To, IKeyframe Carrier, double T0, double T1)>();
            foreach (var (_, from, to) in group)
            {
                var carrier = direction == EasingDirection.FromPrevious ? to : from;
                if (carrier.Easing is LinearEasing) continue;
                if (from.ValueExpression is not null || InExpression(to) is not null)
                {
                    skipped++;
                    continue;
                }
                double t0 = time.ToMs(from.Time), t1 = time.ToMs(to.Time);
                if (!(t1 > t0)) continue;
                todo.Add((from, to, carrier, t0, t1));
            }
            if (todo.Count == 0) continue;
            todo.Sort((p, q) => p.T0.CompareTo(q.T0));

            string script = Header + string.Concat(todo.Select(s =>
                EasingScript.Segment(s.Carrier.Easing, s.T0, s.T1, s.From.BoxedValue, s.To.BoxedInValue ?? s.To.BoxedValue))) + "return value;";

            // 同一个关键帧可能被改几处 (前一段的终点、后一段的起点、存缓动的一端): 累积在一起, 一个关键帧一处变化
            var updated = new Dictionary<IKeyframe, IKeyframe>(ReferenceEqualityComparer.Instance);
            IKeyframe Current(IKeyframe k) => updated.TryGetValue(k, out var u) ? u : k;
            foreach (var s in todo)
            {
                updated[s.From] = Current(s.From).WithExpression(false, script);
                updated[s.To] = Current(s.To).WithExpression(s.To.IsSplit, script);
                updated[s.Carrier] = Current(s.Carrier).WithEasing(Easing.Linear);
                converted++;
            }
            foreach (var (old, @new) in updated) changes.Add(new KeyframeChange(property, old, @new));
        }
        return new Result(changes, converted, skipped);
    }

    /// <summary>表达式开头的说明 (用户在表达式编辑器里看到)。</summary>
    public const string Header = "// 由缓动转成: 时刻 (毫秒) 和两端的值按转换时的关键帧; 挪动关键帧后不跟着变\n";

    /// <summary>终点的进入值槽的表达式 (普通关键帧就是它的值表达式)。</summary>
    private static string? InExpression(IKeyframe k) => k.IsSplit ? k.InValueExpression : k.ValueExpression;
}
