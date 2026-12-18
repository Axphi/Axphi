using System.Runtime.CompilerServices;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Core.Animation;

/// <summary>
/// 关键帧: (时间, 数值, 到下一个关键帧的缓动)。
/// <para>双向关键帧 (<see cref="InValue"/> 不为 null): 同一时刻有两个值, 到达这一时刻之前趋近 <see cref="InValue"/> (进入值),
/// 这一时刻及之后是 <see cref="Value"/> (离开值), 即在这一时刻瞬间跳变。前一段缓动的终点是进入值, 后一段的起点是离开值。
/// 一个属性在同一时刻只能有一个关键帧, 运动中途的跳变就用双向关键帧表示。离散类型不支持双向。</para>
/// <para>关键帧表达式: 每个值槽 (离开值, 双向关键帧还有进入值) 可以带一个表达式 (<see cref="ValueExpression"/>、
/// <see cref="InValueExpression"/>), 求值时用表达式在当前时刻的结果代替存的常量 (常量仍保留: 表达式里的 value 就是它,
/// 表达式出错时也退回它)。两个关键帧之间的值是两端在当前时刻的结果按缓动混合: a(t)·(1 − p) + b(t)·p。
/// 只有连续数值类型 (double、Vec2) 支持。</para>
/// </summary>
public sealed record Keyframe<T>(TimeRef Time, T Value, Easing Easing) : IKeyframe where T : struct
{
    public Keyframe(TimeRef time, T value) : this(time, value, Easing.Linear) { }

    /// <summary>进入值 (到达这一时刻之前的左极限); 普通关键帧为 null。</summary>
    public T? InValue { get; init; }

    /// <summary>是否双向关键帧。</summary>
    public bool IsSplit => InValue.HasValue;

    /// <summary>前一段缓动的终点: 双向关键帧取进入值, 否则就是 <see cref="Value"/>。</summary>
    public T ValueIn => InValue ?? Value;

    /// <summary>离开值 (<see cref="Value"/>) 的表达式; null 表示常量。</summary>
    public string? ValueExpression { get; init; }

    /// <summary>进入值 (<see cref="InValue"/>) 的表达式, 只对双向关键帧有意义; null 表示常量。</summary>
    public string? InValueExpression { get; init; }

    /// <summary>前一段缓动终点的表达式: 双向关键帧取进入值的表达式, 否则是 <see cref="ValueExpression"/>。</summary>
    public string? ValueInExpression => IsSplit ? InValueExpression : ValueExpression;

    /// <summary>有值槽带表达式。</summary>
    public bool HasExpression => ValueExpression is not null || (IsSplit && InValueExpression is not null);

    object IKeyframe.BoxedValue => Value;
    object? IKeyframe.BoxedInValue => InValue is { } v ? v : null;
    string? IKeyframe.ValueExpression => ValueExpression;
    string? IKeyframe.InValueExpression => IsSplit ? InValueExpression : null;
    IKeyframe IKeyframe.WithTime(TimeRef time) => this with { Time = time };
    IKeyframe IKeyframe.WithEasing(Easing easing) => this with { Easing = easing };
    IKeyframe IKeyframe.WithValue(object value) => this with { Value = (T)value };

    /// <summary>进入值变为 null (转回普通关键帧) 时进入值的表达式一起去掉。</summary>
    IKeyframe IKeyframe.WithInValue(object? inValue) =>
        Interpolation.IsDiscrete<T>() ? this
        : inValue is null ? this with { InValue = null, InValueExpression = null }
        : this with { InValue = (T)inValue };

    IKeyframe IKeyframe.WithExpression(bool inSlot, string? expression) => WithExpression(inSlot, expression);

    /// <summary>
    /// 换某个值槽的表达式 (null 或空白去掉表达式)。离散类型、普通关键帧的进入值槽不支持, 原样返回。
    /// </summary>
    public Keyframe<T> WithExpression(bool inSlot, string? expression)
    {
        if (Interpolation.IsDiscrete<T>() || (inSlot && !IsSplit)) return this;
        expression = KeyframeExpressions.Normalize(expression);
        return inSlot ? this with { InValueExpression = expression } : this with { ValueExpression = expression };
    }
}

/// <summary>关键帧表达式的文本约定。</summary>
public static class KeyframeExpressions
{
    /// <summary>统一换行符、去掉末尾空白; 空白文本视为没有表达式 (null)。</summary>
    public static string? Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return text.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd();
    }
}

/// <summary>同一时刻的关键帧 (跳变) 与双向关键帧之间的换算。</summary>
public static class KeyframeJumps
{
    /// <summary>同一时刻的判断 (毫秒)。</summary>
    public const double SameTimeEps = 1e-6;

    /// <summary>
    /// 把按时间排序的关键帧里同一时刻的连续几个合并成一个: 进入值取第一个的进入值, 离开值取最后一个, 时间取第一个;
    /// 缓动取作用在前后两段上的那个 (缓动作用于到下一个关键帧时取最后一个, 作用于从上一个关键帧时取第一个)。
    /// 进入值与离开值相同时是普通关键帧。离散类型只保留最后一个。求值结果不变。
    /// </summary>
    public static List<Keyframe<T>> MergeSameTime<T>(IReadOnlyList<Keyframe<T>> sorted, IReadOnlyList<double> times,
        EasingDirection direction = EasingDirection.ToNext) where T : struct
    {
        var result = new List<Keyframe<T>>(sorted.Count);
        for (int i = 0; i < sorted.Count;)
        {
            int j = i;
            while (j + 1 < sorted.Count && Math.Abs(times[j + 1] - times[i]) <= SameTimeEps) j++;
            if (j == i)
            {
                result.Add(sorted[i]);
                i++;
                continue;
            }
            var last = sorted[j];
            var easing = direction == EasingDirection.FromPrevious ? sorted[i].Easing : last.Easing;
            var merged = new Keyframe<T>(sorted[i].Time, last.Value, easing);
            if (!Interpolation.IsDiscrete<T>())
            {
                // 表达式跟着各自的值槽走
                merged = merged with { ValueExpression = last.ValueExpression };
                var inValue = sorted[i].ValueIn;
                var inExpr = sorted[i].ValueInExpression;
                if (!EqualityComparer<T>.Default.Equals(inValue, last.Value) || inExpr != last.ValueExpression)
                    merged = merged with { InValue = inValue, InValueExpression = inExpr };
            }
            result.Add(merged);
            i = j + 1;
        }
        return result;
    }

    /// <summary>把属性里同一时刻的关键帧合并成双向关键帧 (见 <see cref="MergeSameTime{T}"/>)。返回是否有改动。</summary>
    public static bool Normalize<T>(AnimatedProperty<T> property, ITimeResolver time) where T : struct
    {
        var (keys, times) = property.Resolve(time);
        bool any = false;
        for (int i = 0; i + 1 < times.Count && !any; i++) any = Math.Abs(times[i + 1] - times[i]) <= SameTimeEps;
        if (!any) return false;
        property.SetAll(MergeSameTime(keys, times, time.EasingDirection));
        return true;
    }

    /// <summary>合并谱面里所有判定线和 note 属性中同一时刻的关键帧 (读入旧工程、导入谱面后调用)。返回合并的处数 (属性数)。</summary>
    public static int NormalizeChart(Model.Chart chart)
    {
        var time = chart.Rulers;
        int n = 0;
        void Do<T>(AnimatedProperty<T> p) where T : struct { if (Normalize(p, time)) n++; }
        foreach (var line in chart.Lines)
        {
            var p = line.Properties;
            Do(p.Anchor); Do(p.Position); Do(p.Scale); Do(p.Rotation); Do(p.Opacity); Do(p.Speed);
            foreach (var note in line.Notes)
            {
                var q = note.Properties;
                Do(q.Kind); Do(q.Anchor); Do(q.Position); Do(q.Scale); Do(q.Rotation); Do(q.Opacity); Do(q.Speed); Do(q.IsFake);
            }
        }
        return n;
    }
}

/// <summary>
/// 按值类型分派的插值。用 typeof(T) 判断, JIT 会为每个值类型特化并消除分支, 没有装箱。
/// 离散类型 (<see cref="NoteKind"/>, bool) 不插值, 到下一个关键帧时跳变。
/// </summary>
public static class Interpolation
{
    public static bool IsDiscrete<T>() where T : struct =>
        typeof(T) != typeof(double) && typeof(T) != typeof(Vec2);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T Lerp<T>(T a, T b, double t) where T : struct
    {
        if (typeof(T) == typeof(double))
        {
            double x = Unsafe.As<T, double>(ref a), y = Unsafe.As<T, double>(ref b);
            double r = x + (y - x) * t;
            return Unsafe.As<double, T>(ref r);
        }
        if (typeof(T) == typeof(Vec2))
        {
            var r = Vec2.Lerp(Unsafe.As<T, Vec2>(ref a), Unsafe.As<T, Vec2>(ref b), t);
            return Unsafe.As<Vec2, T>(ref r);
        }
        return a;
    }

    /// <summary>
    /// 两端值相同的公式曲线 (<see cref="MathEasing.HasFlatEnds"/>) 一段的值: 每个分量各按 <see cref="MathEasing.Mix"/>
    /// (该分量 A = B 时用幅度 k 动, 否则走退路)。标量和 Vec2 的 x 用 <see cref="MathEasing.AmplitudeX"/>, Vec2 的 y 用 <see cref="MathEasing.AmplitudeY"/>。
    /// </summary>
    public static T MixFlat<T>(T a, T b, MathEasing easing, double u) where T : struct
    {
        if (typeof(T) == typeof(double))
        {
            double r = easing.Mix(Unsafe.As<T, double>(ref a), Unsafe.As<T, double>(ref b), easing.AmplitudeX, u);
            return Unsafe.As<double, T>(ref r);
        }
        if (typeof(T) == typeof(Vec2))
        {
            Vec2 x = Unsafe.As<T, Vec2>(ref a), y = Unsafe.As<T, Vec2>(ref b);
            var r = new Vec2(easing.Mix(x.X, y.X, easing.AmplitudeX, u), easing.Mix(x.Y, y.Y, easing.AmplitudeY, u));
            return Unsafe.As<Vec2, T>(ref r);
        }
        return a;
    }
}
