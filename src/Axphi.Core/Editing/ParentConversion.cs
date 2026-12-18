using Axphi.Core.Animation;
using Axphi.Core.History;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Scene;

namespace Axphi.Core.Editing;

/// <summary>判定线的位置、缩放、旋转 (初始值 + 关键帧) 的一份快照。设置父级时换算的就是这三个属性。</summary>
public sealed record LineTransformState(
    Vec2 PositionInitial, IReadOnlyList<Keyframe<Vec2>> PositionKeys,
    Vec2 ScaleInitial, IReadOnlyList<Keyframe<Vec2>> ScaleKeys,
    double RotationInitial, IReadOnlyList<Keyframe<double>> RotationKeys)
{
    public static LineTransformState Of(JudgeLine line)
    {
        var p = line.Properties;
        return new(p.Position.InitialValue, [.. p.Position.Keyframes], p.Scale.InitialValue, [.. p.Scale.Keyframes],
            p.Rotation.InitialValue, [.. p.Rotation.Keyframes]);
    }

    public void ApplyTo(JudgeLine line)
    {
        var p = line.Properties;
        p.Position.InitialValue = PositionInitial;
        p.Position.SetAll(PositionKeys);
        p.Scale.InitialValue = ScaleInitial;
        p.Scale.SetAll(ScaleKeys);
        p.Rotation.InitialValue = RotationInitial;
        p.Rotation.SetAll(RotationKeys);
    }

    /// <summary>两份快照里一一对应的关键帧 (同一属性、同一下标): 换算前 → 换算后 (<see cref="SetParentCommand"/> 据此列出关键帧的变化, 选择跟着换)。</summary>
    public static IEnumerable<(IAnimatedProperty Property, IKeyframe From, IKeyframe To)> KeyframePairs(
        JudgeLine line, LineTransformState from, LineTransformState to)
    {
        var p = line.Properties;
        for (int i = 0; i < Math.Min(from.PositionKeys.Count, to.PositionKeys.Count); i++)
            yield return (p.Position, from.PositionKeys[i], to.PositionKeys[i]);
        for (int i = 0; i < Math.Min(from.ScaleKeys.Count, to.ScaleKeys.Count); i++)
            yield return (p.Scale, from.ScaleKeys[i], to.ScaleKeys[i]);
        for (int i = 0; i < Math.Min(from.RotationKeys.Count, to.RotationKeys.Count); i++)
            yield return (p.Rotation, from.RotationKeys[i], to.RotationKeys[i]);
    }
}

/// <summary>"保持位置不动"地换父级的换算结果 (见 <see cref="ParentConversion.Plan"/>)。</summary>
public sealed class ParentConversionResult
{
    public required LineTransformState Old { get; init; }

    /// <summary>换算后的值; null 表示不用改 (新旧父级在这一时刻的变换相同, 或者无法换算)。</summary>
    public LineTransformState? New { get; init; }

    /// <summary>无法完全保持位置的原因 (给用户看的提示, 不含判定线名)。</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>
/// 设置父级时保持判定线在画面上不动 (同 AE)。
/// <para>判定线的世界变换 = 自身局部变换 × 父线的世界变换。换父级时, 用两个父级在 <c>ms</c> 时刻的世界变换求出
/// 一个固定的换算 C = 旧父级世界 × 新父级世界⁻¹ (旧父级空间 → 新父级空间), 新的局部变换 = 原局部变换 × C。</para>
/// <para>C 由平移、旋转、翻转 (合法模式下父级只能翻转) 和非法模式下的缩放组成, 分别换算到三个属性上, 每个关键帧都换
/// (同 AE: 动画相对新父级的形状不变):</para>
/// <list type="bullet">
/// <item>位置 (锚点所在的点): p' = C(锚点 + p) − 锚点, 锚点取这个关键帧时刻的值。</item>
/// <item>旋转: 加上 C 的转角; C 带翻转时变成 "转角 − 原旋转" (翻转会让转向反过来)。</item>
/// <item>缩放: C 带翻转时把一个分量取反 (取让结果的旋转变化最小的那个轴), 合法模式下仍然只有 ±1;
/// 非法模式下再乘 C 的 (均匀) 缩放。</item>
/// </list>
/// <para>双向关键帧的进入值一样换。关键帧的值槽带表达式时只换存的常量 (表达式里的 value), 表达式文本不动。
/// 属性表达式 (整个属性的表达式) 无法换算, 那个属性保持原样并给出提示。note 在判定线自己的坐标里, 不受影响。
/// 锚点、不透明度、速度不变。</para>
/// <para>父级本身有动画时, 只保证 <c>ms</c> 这一时刻完全不动 (同 AE)。</para>
/// </summary>
public static class ParentConversion
{
    /// <summary>判定线在 <paramref name="ms"/> 时的世界变换 (沿父级链一直乘上去)。</summary>
    public static Affine2 WorldAt(Chart chart, JudgeLine line, double ms)
    {
        bool illegal = chart.IsIllegalMode;
        var m = SceneEvaluator.LocalTransform(line, ms, chart.Rulers, illegal);
        var seen = new HashSet<string> { line.Id };
        for (var p = ParentOf(chart, line); p is not null && seen.Add(p.Id); p = ParentOf(chart, p))
            m *= SceneEvaluator.LocalTransform(p, ms, chart.Rulers, illegal);
        return m;
    }

    /// <summary>以 <paramref name="parentId"/> 为父级时, 父级空间 → 世界的变换 (无父级为单位变换)。</summary>
    public static Affine2 ParentWorldAt(Chart chart, string? parentId, double ms) =>
        parentId is not null && chart.FindLine(parentId) is { } parent ? WorldAt(chart, parent, ms) : Affine2.Identity;

    private static JudgeLine? ParentOf(Chart chart, JudgeLine line) => line.ParentId is { } id ? chart.FindLine(id) : null;

    /// <summary>
    /// 把 <paramref name="line"/> 的父级换成 <paramref name="newParentId"/> 时, 为了在 <paramref name="ms"/> 时刻保持画面不动,
    /// 位置、缩放、旋转应该变成什么 (不修改谱面)。
    /// </summary>
    public static ParentConversionResult Plan(Chart chart, JudgeLine line, string? newParentId, double ms)
    {
        var old = LineTransformState.Of(line);
        var oldParent = ParentWorldAt(chart, line.ParentId, ms);
        var newParent = ParentWorldAt(chart, newParentId, ms);
        if (!newParent.TryInvert(out var inv))
            return new() { Old = old, Warnings = ["新父级在当前时刻缩放为 0, 无法保持位置, 数值保持不变"] };
        var c = oldParent * inv;
        if (IsIdentity(c)) return new() { Old = old };

        bool illegal = chart.IsIllegalMode;
        var warnings = new List<string>();
        var time = chart.Rulers;
        var props = line.Properties;

        // ---- C 的线性部分 = (翻转) × k × 旋转 φ ----
        // 行向量约定: 旋转 R(φ) = (cos, sin, −sin, cos)。翻转 F = diag(1, −1) 或 G = diag(−1, 1) 放在最前面 (先翻转再转),
        // 这样 S·R(r)·F·R(φ) = (S·F)·R(φ − r): 缩放取反一个分量, 旋转变成 φ − r。
        double det = c.Determinant;
        bool flip = det < 0;
        bool flipX = false;
        double phi, k;
        if (!flip)
        {
            (phi, k) = SimilarityOf(c.M11, c.M12, c.M21, c.M22, out bool exact);
            if (!exact && illegal) warnings.Add("父级有不均匀的缩放, 旋转和缩放只能近似保持");
        }
        else
        {
            // 两种翻转轴都能精确表达, 取让当前时刻的旋转变化最小的那个 (例如父级左右翻转时, 子线也左右翻转而不是转 180°)
            var (phiF, kF) = SimilarityOf(c.M11, c.M12, -c.M21, -c.M22, out bool exactF);
            var (phiG, kG) = SimilarityOf(-c.M11, -c.M12, c.M21, c.M22, out _);
            double r = props.Rotation.Evaluate(ms, time);
            flipX = Math.Abs(Wrap(phiG - 2 * r)) < Math.Abs(Wrap(phiF - 2 * r)) - 1e-9;
            (phi, k) = flipX ? (phiG, kG) : (phiF, kF);
            if (!exactF && illegal) warnings.Add("父级有不均匀的缩放, 旋转和缩放只能近似保持");
        }
        if (!illegal) k = 1; // 合法模式下父级只能翻转, k 只是数值误差
        bool linearIdentity = !flip && Math.Abs(phi) < 1e-9 && Math.Abs(k - 1) < 1e-12;

        // ---- 位置 ----
        var posInit = old.PositionInitial;
        var posKeys = old.PositionKeys;
        if (HasPropertyExpression(props.Position)) warnings.Add("位置带有表达式, 无法换算, 保持原样");
        else
        {
            Vec2 Convert(Vec2 v, double at)
            {
                var a = props.Anchor.Evaluate(at, time);
                return Clean(c.Transform(a + v) - a);
            }
            posInit = Convert(old.PositionInitial, ms);
            posKeys = old.PositionKeys.Select(kf =>
            {
                double at = time.ToMs(kf.Time);
                var n = kf with { Value = Convert(kf.Value, at) };
                if (kf.InValue is { } iv) n = n with { InValue = Convert(iv, at) };
                return n;
            }).ToList();
            if (!linearIdentity && (props.Anchor.IsAnimated || HasPropertyExpression(props.Anchor)))
                warnings.Add("锚点有动画, 位置在关键帧之间可能有偏差");
        }

        // ---- 旋转 ----
        var rotInit = old.RotationInitial;
        var rotKeys = old.RotationKeys;
        if (HasPropertyExpression(props.Rotation))
        {
            if (Math.Abs(phi) > 1e-9 || flip) warnings.Add("旋转带有表达式, 无法换算, 保持原样");
        }
        else
        {
            double Convert(double v) => Clean(flip ? phi - v : v + phi);
            rotInit = Convert(old.RotationInitial);
            rotKeys = old.RotationKeys.Select(kf =>
            {
                var n = kf with { Value = Convert(kf.Value) };
                if (kf.InValue is { } iv) n = n with { InValue = Convert(iv) };
                return n;
            }).ToList();
        }

        // ---- 缩放 ----
        var scaleInit = old.ScaleInitial;
        var scaleKeys = old.ScaleKeys;
        if (HasPropertyExpression(props.Scale))
        {
            if (flip || Math.Abs(k - 1) > 1e-12) warnings.Add("缩放带有表达式, 无法换算, 保持原样");
        }
        else
        {
            Vec2 Convert(Vec2 v)
            {
                if (flip) v = flipX ? new Vec2(Negate(v.X, illegal), v.Y) : new Vec2(v.X, Negate(v.Y, illegal));
                return k == 1 ? v : Clean(v * k);
            }
            scaleInit = Convert(old.ScaleInitial);
            scaleKeys = old.ScaleKeys.Select(kf =>
            {
                var n = kf with { Value = Convert(kf.Value) };
                if (kf.InValue is { } iv) n = n with { InValue = Convert(iv) };
                return n;
            }).ToList();
        }

        int exprKeys = posKeys.Count(kf => kf.HasExpression) + rotKeys.Count(kf => kf.HasExpression) + scaleKeys.Count(kf => kf.HasExpression);
        if (exprKeys > 0) warnings.Add($"{exprKeys} 个关键帧带有表达式: 只换算了表达式里的 value, 表达式的结果可能对不上");

        return new()
        {
            Old = old,
            New = new LineTransformState(posInit, posKeys, scaleInit, scaleKeys, rotInit, rotKeys),
            Warnings = warnings,
        };
    }

    /// <summary>属性表达式是否生效 (开着且有文本)。</summary>
    private static bool HasPropertyExpression(IExpressionTarget p) => p.ExpressionEnabled && !string.IsNullOrWhiteSpace(p.ExpressionText);

    /// <summary>行列式为正的 2×2 矩阵最接近的 k·R(φ): φ (度, (−180, 180]) 与 k。<paramref name="exact"/>: 本身就是这种形式。</summary>
    private static (double Phi, double K) SimilarityOf(double m11, double m12, double m21, double m22, out bool exact)
    {
        double phi = Math.Atan2(m12 - m21, m11 + m22) * (180 / Math.PI);
        double k = Math.Sqrt(Math.Abs(m11 * m22 - m12 * m21));
        exact = Math.Abs(m11 - m22) <= 1e-9 * Math.Max(1, k) && Math.Abs(m12 + m21) <= 1e-9 * Math.Max(1, k);
        phi = Wrap(phi);
        if (Math.Abs(phi) < 1e-10) phi = 0;
        return (Clean(phi), k);
    }

    /// <summary>角度换到 (−180, 180]。</summary>
    private static double Wrap(double deg)
    {
        deg %= 360;
        if (deg <= -180) deg += 360;
        else if (deg > 180) deg -= 360;
        return deg;
    }

    /// <summary>翻转一个缩放分量。合法模式下 0 按 +1 处理, 翻转后是 −1 (−0 仍会被当作 +1)。</summary>
    private static double Negate(double v, bool illegal) => !illegal && v == 0 ? -1 : -v;

    private static bool IsIdentity(Affine2 m) =>
        Math.Abs(m.M11 - 1) < 1e-12 && Math.Abs(m.M12) < 1e-12 && Math.Abs(m.M21) < 1e-12 && Math.Abs(m.M22 - 1) < 1e-12
        && Math.Abs(m.M31) < 1e-12 && Math.Abs(m.M32) < 1e-12;

    /// <summary>去掉换算带来的浮点尾巴 (例如 2.0000000000004 → 2)。</summary>
    private static double Clean(double v)
    {
        double r = Math.Round(v, 6);
        return Math.Abs(v - r) < 1e-9 ? r + 0.0 : v; // + 0.0: 不留 −0
    }

    private static Vec2 Clean(Vec2 v) => new(Clean(v.X), Clean(v.Y));
}

/// <summary>
/// 设置父级 (一条撤销记录)。<paramref name="oldState"/> / <paramref name="newState"/> 为 null 时只改父级、不动数值
/// ("保留数值": 线会跳); 否则同时换成换算好的位置、缩放、旋转 (见 <see cref="ParentConversion"/>)。
/// </summary>
public sealed class SetParentCommand(JudgeLine line, string? newParentId, LineTransformState? oldState = null,
    LineTransformState? newState = null, string description = "设置父级") : IUndoableCommand, IKeyframeChangeSource
{
    private readonly string? _oldParentId = line.ParentId;

    public string Description { get; } = description;

    public JudgeLine Line { get; } = line;

    /// <summary>换算了数值时, 位置、缩放、旋转的关键帧一一对应地换成换算后的 (见 <see cref="LineTransformState.KeyframePairs"/>); 只改父级时为空。</summary>
    public IEnumerable<KeyframeChange> KeyframeChanges =>
        oldState is not null && newState is not null
            ? LineTransformState.KeyframePairs(Line, oldState, newState).Select(p => new KeyframeChange(p.Property, p.From, p.To))
            : [];

    public void Execute()
    {
        Line.ParentId = newParentId;
        newState?.ApplyTo(Line);
    }

    public void Undo()
    {
        Line.ParentId = _oldParentId;
        if (newState is not null) oldState?.ApplyTo(Line);
    }
}
