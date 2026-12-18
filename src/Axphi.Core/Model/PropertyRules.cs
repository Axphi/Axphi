using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Timing;

namespace Axphi.Core.Model;

/// <summary>
/// 合法模式下的判定线缩放: 每个分量只能是 1 或 -1 (100% / -100%), 用来翻转判定线。
/// X 为 -1: 沿线镜像 (note 的横向位置取反); Y 为 -1: note 从线的另一侧过来。
/// <para>合法模式下求值、显示、导出都按正负号取 ±1 (<see cref="Snap"/>): 负数为 -1, 其余 (含 0) 为 1。
/// 从非法模式切回合法模式时数据原样保留 (同其他非法属性: 关闭只是不用, 不删数据), 只是按正负号解释。</para>
/// </summary>
public static class SignScale
{
    public static double Sign(double v) => v < 0 ? -1 : 1;

    public static Vec2 Snap(Vec2 v) => new(Sign(v.X), Sign(v.Y));

    public static bool IsSign(double v) => v is 1 or -1;

    public static bool IsSign(Vec2 v) => IsSign(v.X) && IsSign(v.Y);

    /// <summary>
    /// 属性的值始终是 ±1 (不经过中间值): 没有表达式 (属性表达式和关键帧表达式), 初始值和关键帧都是 ±1,
    /// 关键帧之间不插值 (定格, 或前后的值相同)。这样的缩放在非法模式下也只是翻转。
    /// </summary>
    public static bool IsSignOnly(AnimatedProperty<Vec2> p)
    {
        if (p.ExpressionEnabled && !string.IsNullOrWhiteSpace(p.ExpressionText)) return false;
        if (p.HasKeyframeExpressions) return false;
        if (!p.IsAnimated) return IsSign(p.InitialValue);
        var kfs = p.Keyframes;
        if (!kfs.All(k => IsSign(k.Value) && IsSign(k.ValueIn))) return false;
        if (kfs.All(k => k.Easing is HoldEasing)) return true;
        // 两端值相同的公式缓动在值相同的两个关键帧之间也会动 (幅度 k)
        if (kfs.Any(k => k.Easing is MathEasing { HasFlatEnds: true })) return false;
        var first = kfs[0].Value;
        return kfs.All(k => k.Value == first && k.ValueIn == first);
    }

    /// <summary>合法模式下判定线缩放的翻转状态是否恒定 (没有关键帧、没有生效的表达式)。</summary>
    public static bool IsConstant(AnimatedProperty<Vec2> p) => !p.IsAnimated && !p.HasActiveExpression;
}

/// <summary>
/// 属性数值的约束 (按 <see cref="IAnimatedProperty.Role"/>):
/// <list type="bullet">
/// <item>不透明度 (判定线、note): 编辑时限制在 0~1。导入的数据和求值不受影响 (求值本来就按 0~1 截取)。</item>
/// <item>判定线缩放 (合法模式): 只能是 ±1, 新关键帧为定格 (翻转是瞬间的, 插值会经过 0)。</item>
/// </list>
/// 时间线、属性面板、粘贴关键帧等所有编辑入口都经过这里。
/// </summary>
public static class PropertyRules
{
    /// <summary>合法模式下的判定线缩放 (只能 ±1)。</summary>
    public static bool IsSignScale(IAnimatedProperty p, bool illegalMode) => p.Role == PropertyRole.LineScale && !illegalMode;

    /// <summary>把编辑得到的值限制到允许的范围。</summary>
    public static object Constrain(IAnimatedProperty p, bool illegalMode, object value) => (p.Role, value) switch
    {
        (PropertyRole.Opacity, double d) when double.IsFinite(d) => Math.Clamp(d, 0, 1),
        (PropertyRole.LineScale, Vec2 v) when !illegalMode => SignScale.Snap(v),
        _ => value,
    };

    /// <summary>求值、显示用的值: 合法模式下判定线缩放按正负号取 ±1 (不透明度不截取, 显示的是数据本身)。</summary>
    public static object Effective(IAnimatedProperty p, bool illegalMode, object value) =>
        IsSignScale(p, illegalMode) && value is Vec2 v ? SignScale.Snap(v) : value;

    /// <summary>这个属性的关键帧能否设置缓动 (合法模式下的判定线缩放只能定格)。</summary>
    public static bool AllowsEasing(IAnimatedProperty p, bool illegalMode) => !IsSignScale(p, illegalMode);

    /// <summary>新关键帧的缓动: 合法模式下的判定线缩放为定格, 其余用 <paramref name="requested"/>。</summary>
    public static Easing KeyframeEasing(IAnimatedProperty p, bool illegalMode, Easing requested) =>
        IsSignScale(p, illegalMode) ? Easing.Hold : requested;

    /// <summary>新建关键帧 (值经过 <see cref="Constrain"/>, 缓动经过 <see cref="KeyframeEasing"/>)。</summary>
    public static IKeyframe CreateKeyframe(IAnimatedProperty p, bool illegalMode, TimeRef time, object value, Easing easing) =>
        p.CreateKeyframe(time, Constrain(p, illegalMode, value), KeyframeEasing(p, illegalMode, easing));
}
