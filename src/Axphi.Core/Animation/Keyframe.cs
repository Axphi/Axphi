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

    object IKeyframe.BoxedValue => Value;
    object? IKeyframe.BoxedInValue => InValue is { } v ? v : null;
    IKeyframe IKeyframe.WithTime(TimeRef time) => this with { Time = time };
    IKeyframe IKeyframe.WithEasing(Easing easing) => this with { Easing = easing };
    IKeyframe IKeyframe.WithValue(object value) => this with { Value = (T)value };

    IKeyframe IKeyframe.WithInValue(object? inValue) =>
        Interpolation.IsDiscrete<T>() ? this : this with { InValue = inValue is null ? null : (T)inValue };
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
                var inValue = sorted[i].ValueIn;
                if (!EqualityComparer<T>.Default.Equals(inValue, last.Value)) merged = merged with { InValue = inValue };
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
}
