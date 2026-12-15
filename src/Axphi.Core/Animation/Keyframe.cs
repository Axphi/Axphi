using System.Runtime.CompilerServices;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Core.Animation;

/// <summary>关键帧: (时间, 数值, 到下一个关键帧的缓动)。</summary>
public sealed record Keyframe<T>(TimeRef Time, T Value, Easing Easing) : IKeyframe where T : struct
{
    public Keyframe(TimeRef time, T value) : this(time, value, Easing.Linear) { }

    object IKeyframe.BoxedValue => Value;
    IKeyframe IKeyframe.WithTime(TimeRef time) => this with { Time = time };
    IKeyframe IKeyframe.WithEasing(Easing easing) => this with { Easing = easing };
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
