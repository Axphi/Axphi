using Axphi.Core.Mathematics;
using Axphi.Core.Timing;

namespace Axphi.Core.Animation;

/// <summary>
/// 缓动和关键帧的冲突: 公式两端值相同 (<see cref="MathEasing.HasFlatEnds"/>) 的缓动, 用在前后值不同的一段上时
/// 走不到后一个关键帧的值, 这一段退化为线性 (见 <see cref="MathEasing.Mix"/>)。
/// 都是纯函数, 缓动面板和问题栏共用。
/// </summary>
public static class EasingConflicts
{
    /// <summary>界面上的提示文字。</summary>
    public const string LinearFallbackMessage = "此缓动和关键帧冲突, 缓动退化为线性";

    /// <summary>
    /// 缓动 <paramref name="easing"/> 用在从 <paramref name="a"/> 到 <paramref name="b"/> (double 或 Vec2) 的一段上是否退化为线性:
    /// 公式两端值相同, 且有一个分量前后值不同。
    /// </summary>
    public static bool DegradesToLinear(Easing easing, object a, object b)
    {
        if (easing is not MathEasing { HasFlatEnds: true }) return false;
        return (a, b) switch
        {
            (double x, double y) => !MathEasing.SameValue(x, y),
            (Vec2 x, Vec2 y) => !MathEasing.SameValue(x.X, y.X) || !MathEasing.SameValue(x.Y, y.Y),
            _ => false,
        };
    }

    /// <summary>
    /// 属性 <paramref name="property"/> 里 <paramref name="from"/> → <paramref name="to"/> 这一段 (相邻的两个关键帧, 按时间先后)
    /// 是否退化为线性。用的缓动按谱面的缓动方向取 (到下一个: <paramref name="from"/> 的; 从上一个: <paramref name="to"/> 的);
    /// 两端值是两个值槽 (离开值、进入值) 在段起点时刻的值 (带表达式时是表达式在那一刻的结果)。
    /// </summary>
    public static bool DegradesToLinear(IAnimatedProperty property, IKeyframe from, IKeyframe to, ITimeResolver time) =>
        DegradesToLinear(property, from, to, time, EasingOf(from, to, time));

    /// <summary>同上, 但缓动换成 <paramref name="easing"/> (例如缓动面板里还没应用的曲线)。</summary>
    public static bool DegradesToLinear(IAnimatedProperty property, IKeyframe from, IKeyframe to, ITimeResolver time, Easing easing)
    {
        if (easing is not MathEasing { HasFlatEnds: true }) return false;
        double t = time.ToMs(from.Time);
        return DegradesToLinear(easing, property.EvaluateSlotBoxed(from, false, t, time), property.EvaluateSlotBoxed(to, true, t, time));
    }

    /// <summary>这一段用的缓动 (按缓动方向)。</summary>
    public static Easing EasingOf(IKeyframe from, IKeyframe to, ITimeResolver time) => OwnerOf(from, to, time).Easing;

    /// <summary>这一段的缓动存在哪个关键帧上 (按缓动方向: 到下一个时是 <paramref name="from"/>, 从上一个时是 <paramref name="to"/>)。</summary>
    public static IKeyframe OwnerOf(IKeyframe from, IKeyframe to, ITimeResolver time) =>
        time.EasingDirection == EasingDirection.FromPrevious ? to : from;

    /// <summary>属性里会用到缓动的段: 相邻关键帧对 (按时间排序, 同一时刻的不算) 和它们的毫秒时间。</summary>
    public static IEnumerable<(IKeyframe From, IKeyframe To, double FromMs, double ToMs)> Segments(IAnimatedProperty property, ITimeResolver time)
    {
        var (kfs, times) = property.ResolveSorted(time);
        for (int i = 0; i + 1 < kfs.Count; i++)
            if (times[i + 1] > times[i])
                yield return (kfs[i], kfs[i + 1], times[i], times[i + 1]);
    }

    /// <summary>属性里所有退化为线性的段 (见 <see cref="Segments"/>)。</summary>
    public static IEnumerable<(IKeyframe From, IKeyframe To)> FindDegraded(IAnimatedProperty property, ITimeResolver time)
    {
        foreach (var (from, to, _, _) in Segments(property, time))
            if (DegradesToLinear(property, from, to, time))
                yield return (from, to);
    }
}
