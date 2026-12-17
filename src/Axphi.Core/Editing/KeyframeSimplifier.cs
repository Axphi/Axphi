using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Timing;

namespace Axphi.Core.Editing;

/// <summary>关键帧简化。导入官谱时由用户在导入选项里决定是否执行 (见 <see cref="IO.Official.OfficialImportOptions.MergeUnitRamps"/>)。</summary>
public static class KeyframeSimplifier
{
    /// <summary>最小时间单位 (拍): 128 分音符 = 1/32 拍, 即官谱的 1 T。</summary>
    public const double UnitBeats = 1.0 / 32;

    /// <summary>
    /// 合并"1 个单位长的线性斜坡" (官谱烘焙出的 L 型跳变): 前一帧 p 与斜坡起点 c 同值 (p → c 不变),
    /// c 线性地在不超过 1 个单位内变到 n。合并为 p 定格 → n: 删掉 c, p 改成定格缓动。
    /// <para>整单位时刻的值完全不变, 只有 (c, n) 之间从斜坡变成在 n 处跳变 (官谱 1 T, 不到 60fps 的一帧)。</para>
    /// <para>只合并 c 满足 <paramref name="only"/> 的 (null 为全部)。返回关键帧变化, 交给 <see cref="KeyframesCommand"/> 执行。</para>
    /// </summary>
    public static List<KeyframeChange> MergeUnitRamps(IAnimatedProperty property, RulerGraph rulers, Func<IKeyframe, bool>? only = null)
    {
        var changes = new List<KeyframeChange>();
        var (keys, _) = property.ResolveSorted(rulers);
        for (int k = 1; k + 1 < keys.Count; k++)
        {
            IKeyframe p = keys[k - 1], c = keys[k], n = keys[k + 1];
            if (only is not null && !only(c)) continue;
            if (c.Easing is not LinearEasing || c.IsSplit) continue;
            // 带表达式的关键帧的值随时间变, 不能按存的常量判断
            if (p.HasExpression || c.HasExpression || n.HasExpression) continue;
            double len = rulers.ToBeat(n.Time) - rulers.ToBeat(c.Time);
            if (!(len > 0) || len > UnitBeats + 1e-9) continue;
            // p → c 不变 (c 不是双向的, 进入值就是它的值), c → n 的终点是 n 的进入值
            if (!Same(p.BoxedValue, c.BoxedValue) || Same(c.BoxedValue, n.BoxedInValue ?? n.BoxedValue)) continue;
            // p 只可能是这一个 c 的前一帧, c 也不会是别的组合里的 p (那要求 c 与 n 同值), 所以各组合互不重叠
            changes.Add(new KeyframeChange(property, p, p.WithEasing(Easing.Hold)));
            changes.Add(new KeyframeChange(property, c, null));
        }
        return changes;
    }

    private static bool Same(object a, object b) => (a, b) switch
    {
        (double x, double y) => Math.Abs(x - y) <= 1e-9,
        (Vec2 u, Vec2 v) => Math.Abs(u.X - v.X) <= 1e-9 && Math.Abs(u.Y - v.Y) <= 1e-9,
        _ => Equals(a, b),
    };
}
