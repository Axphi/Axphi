using System.Text;
using Axphi.Core.Animation.Expressions;
using Axphi.Core.Mathematics;

namespace Axphi.Core.Animation;

/// <summary>
/// 把一段缓动写成等价的 JavaScript (关键帧表达式), 缓动"转成表达式"用 (见 <see cref="Editing.EasingToExpression"/>)。
/// <para>写出的脚本自成一体: 贝塞尔、预设、公式 (含定义域、截取界限、幅度 k) 都内联成算式, 不依赖预设名或收藏,
/// 换一台机器、换一个版本打开也一样。运算顺序与 C# 的求值 (<see cref="Easing.Evaluate"/>、<see cref="MathEasing.Mix"/>) 逐步相同,
/// 所以结果相同 (JS 的 Math 函数与 .NET 的相同或只差末位舍入)。</para>
/// </summary>
public static class EasingScript
{
    private static string N(double v) => MathExpressionCompiler.JsNumber(v);

    /// <summary>
    /// 一段的分支: <c>time</c> 落在 [<paramref name="t0"/>, <paramref name="t1"/>) (毫秒) 时返回这一段的值, 否则不返回 (落到后面的分支)。
    /// <paramref name="a"/>、<paramref name="b"/> 是两端的值 (double 或 <see cref="Vec2"/>, 段起点的离开值、段终点的进入值)。
    /// 与 <see cref="AnimatedProperty{T}.EvaluateKeyframes"/> 相同: u = (time − t0) / (t1 − t0); 两端值相同的公式曲线按分量用幅度
    /// (<see cref="MathEasing.Mix"/>), 其余 A + (B − A)·Evaluate(u)。
    /// </summary>
    public static string Segment(Easing easing, double t0, double t1, object a, object b)
    {
        double[] av = Components(a), bv = Components(b);
        var sb = new StringBuilder();
        sb.Append($"if (time >= {N(t0)} && time < {N(t1)}) {{\n");
        sb.Append($"  var u = (time - {N(t0)}) / ({N(t1)} - {N(t0)});\n");
        var parts = new string[av.Length];
        if (easing is MathEasing { HasFlatEnds: true } flat)
        {
            bool needOffset = false, needProgress = false;
            for (int c = 0; c < av.Length; c++)
            {
                if (MathEasing.SameValue(av[c], bv[c])) needOffset = true;
                else needProgress = true;
            }
            if (needOffset) sb.Append($"  var o = {FlatOffset(flat, "u")};\n");
            if (needProgress) sb.Append($"  var p = {Progress(flat, "u")};\n");
            for (int c = 0; c < av.Length; c++)
            {
                double k = c == 0 ? flat.AmplitudeX : flat.AmplitudeY;
                parts[c] = MathEasing.SameValue(av[c], bv[c])
                    ? $"{N(av[c])} + {N(k)} * o"
                    : $"{N(av[c])} + ({N(bv[c])} - {N(av[c])}) * p";
            }
        }
        else if (easing is HoldEasing)
        {
            // 定格: 进度恒为 0, 求值时直接取 A (不求另一端)
            for (int c = 0; c < av.Length; c++) parts[c] = N(av[c]);
        }
        else
        {
            sb.Append($"  var p = {Progress(easing, "u")};\n");
            for (int c = 0; c < av.Length; c++) parts[c] = $"{N(av[c])} + ({N(bv[c])} - {N(av[c])}) * p";
        }
        sb.Append(parts.Length == 1 ? $"  return {parts[0]};\n" : $"  return vec({parts[0]}, {parts[1]});\n");
        sb.Append("}\n");
        return sb.ToString();
    }

    private static double[] Components(object v) => v switch
    {
        double d => [d],
        Vec2 p => [p.X, p.Y],
        _ => throw new ArgumentException("只支持数值和二维值。", nameof(v)),
    };

    /// <summary>进度 <see cref="Easing.Evaluate"/>(<paramref name="u"/>) 的 JS 表达式 (<paramref name="u"/> 是变量名)。</summary>
    public static string Progress(Easing easing, string u) => easing switch
    {
        LinearEasing => u,
        HoldEasing => "0",
        BezierEasing b => Bezier(b, u),
        PresetEasing p => Preset(p.Preset, u),
        MathEasing m => Formula(m, u),
        _ => throw new NotSupportedException(easing.GetType().Name),
    };

    /// <summary>贝塞尔: 与 <see cref="BezierEasing.Evaluate"/> 相同 (牛顿迭代 8 次, 不收敛再二分 64 次)。</summary>
    private static string Bezier(BezierEasing b, string u)
    {
        if (b.X1 == b.Y1 && b.X2 == b.Y2) return $"(function (x) {{ return x <= 0 ? 0 : x >= 1 ? 1 : x; }})({u})";
        return $$"""
            (function (x) {
                if (x <= 0) return 0;
                if (x >= 1) return 1;
                var cx = 3 * {{N(b.X1)}}, bx = 3 * ({{N(b.X2)}} - {{N(b.X1)}}) - cx, ax = 1 - cx - bx;
                var cy = 3 * {{N(b.Y1)}}, by = 3 * ({{N(b.Y2)}} - {{N(b.Y1)}}) - cy, ay = 1 - cy - by;
                var s = x, i, e, d, v, lo = 0, hi = 1;
                for (i = 0; i < 8; i++) {
                  e = ((ax * s + bx) * s + cx) * s - x;
                  if (Math.abs(e) < 1e-9) return ((ay * s + by) * s + cy) * s;
                  d = (3 * ax * s + 2 * bx) * s + cx;
                  if (Math.abs(d) < 1e-9) break;
                  s -= e / d;
                }
                s = x;
                for (i = 0; i < 64; i++) {
                  v = ((ax * s + bx) * s + cx) * s;
                  if (Math.abs(v - x) < 1e-9) break;
                  if (v < x) lo = s; else hi = s;
                  s = (lo + hi) / 2;
                }
                return ((ay * s + by) * s + cy) * s;
              })({{u}})
            """;
    }

    /// <summary>预设: 与 <see cref="PennerEasings"/> 的公式逐字相同 (常量写成精确的数)。</summary>
    private static string Preset(EasingPreset preset, string u)
    {
        const double c1 = 1.70158, c2 = c1 * 1.525, c3 = c1 + 1;
        const double c4 = 2 * Math.PI / 3, c5 = 2 * Math.PI / 4.5;
        string C1 = N(c1), C2 = N(c2), C3 = N(c3), C4 = N(c4), C5 = N(c5);
        bool bounce = preset is EasingPreset.BounceIn or EasingPreset.BounceOut or EasingPreset.BounceInOut;
        string body = preset switch
        {
            EasingPreset.SineIn => "1 - Math.cos(t * Math.PI / 2)",
            EasingPreset.SineOut => "Math.sin(t * Math.PI / 2)",
            EasingPreset.SineInOut => "-(Math.cos(Math.PI * t) - 1) / 2",

            EasingPreset.QuadIn => "t * t",
            EasingPreset.QuadOut => "1 - (1 - t) * (1 - t)",
            EasingPreset.QuadInOut => "t < 0.5 ? 2 * t * t : 1 - Math.pow(-2 * t + 2, 2) / 2",

            EasingPreset.CubicIn => "t * t * t",
            EasingPreset.CubicOut => "1 - Math.pow(1 - t, 3)",
            EasingPreset.CubicInOut => "t < 0.5 ? 4 * t * t * t : 1 - Math.pow(-2 * t + 2, 3) / 2",

            EasingPreset.QuartIn => "Math.pow(t, 4)",
            EasingPreset.QuartOut => "1 - Math.pow(1 - t, 4)",
            EasingPreset.QuartInOut => "t < 0.5 ? 8 * Math.pow(t, 4) : 1 - Math.pow(-2 * t + 2, 4) / 2",

            EasingPreset.QuintIn => "Math.pow(t, 5)",
            EasingPreset.QuintOut => "1 - Math.pow(1 - t, 5)",
            EasingPreset.QuintInOut => "t < 0.5 ? 16 * Math.pow(t, 5) : 1 - Math.pow(-2 * t + 2, 5) / 2",

            EasingPreset.ExpoIn => "t === 0 ? 0 : Math.pow(2, 10 * t - 10)",
            EasingPreset.ExpoOut => "t === 1 ? 1 : 1 - Math.pow(2, -10 * t)",
            EasingPreset.ExpoInOut => "t === 0 ? 0 : t === 1 ? 1 : t < 0.5 ? Math.pow(2, 20 * t - 10) / 2 : (2 - Math.pow(2, -20 * t + 10)) / 2",

            EasingPreset.CircIn => "1 - Math.sqrt(1 - t * t)",
            EasingPreset.CircOut => "Math.sqrt(1 - (t - 1) * (t - 1))",
            EasingPreset.CircInOut => "t < 0.5 ? (1 - Math.sqrt(1 - 4 * t * t)) / 2 : (Math.sqrt(1 - Math.pow(-2 * t + 2, 2)) + 1) / 2",

            EasingPreset.BackIn => $"{C3} * t * t * t - {C1} * t * t",
            EasingPreset.BackOut => $"1 + {C3} * Math.pow(t - 1, 3) + {C1} * Math.pow(t - 1, 2)",
            EasingPreset.BackInOut => $"t < 0.5 ? Math.pow(2 * t, 2) * (({C2} + 1) * 2 * t - {C2}) / 2 : (Math.pow(2 * t - 2, 2) * (({C2} + 1) * (t * 2 - 2) + {C2}) + 2) / 2",

            EasingPreset.ElasticIn => $"t === 0 ? 0 : t === 1 ? 1 : -Math.pow(2, 10 * t - 10) * Math.sin((t * 10 - 10.75) * {C4})",
            EasingPreset.ElasticOut => $"t === 0 ? 0 : t === 1 ? 1 : Math.pow(2, -10 * t) * Math.sin((t * 10 - 0.75) * {C4}) + 1",
            EasingPreset.ElasticInOut => $"t === 0 ? 0 : t === 1 ? 1 : t < 0.5 ? -(Math.pow(2, 20 * t - 10) * Math.sin((20 * t - 11.125) * {C5})) / 2 : Math.pow(2, -20 * t + 10) * Math.sin((20 * t - 11.125) * {C5}) / 2 + 1",

            EasingPreset.BounceIn => "1 - b(1 - t)",
            EasingPreset.BounceOut => "b(t)",
            EasingPreset.BounceInOut => "t < 0.5 ? (1 - b(1 - 2 * t)) / 2 : (1 + b(2 * t - 1)) / 2",
            _ => throw new ArgumentOutOfRangeException(nameof(preset), preset, null),
        };
        const string bounceOut = """
                function b(t) {
                  if (t < 1 / 2.75) return 7.5625 * t * t;
                  if (t < 2 / 2.75) { t -= 1.5 / 2.75; return 7.5625 * t * t + 0.75; }
                  if (t < 2.5 / 2.75) { t -= 2.25 / 2.75; return 7.5625 * t * t + 0.9375; }
                  t -= 2.625 / 2.75;
                  return 7.5625 * t * t + 0.984375;
                }

            """;
        return $$"""
            (function (t) {
            {{(bounce ? bounceOut : "")}}    return t <= 0 ? 0 : t >= 1 ? 1 : {{body}};
              })({{u}})
            """;
    }

    /// <summary>公式: 与 <see cref="MathEasing.Evaluate"/> 相同 ((截取后的 f(x0 + dx·t) − f(a)) · 比例; 不能归一化时是 t)。</summary>
    private static string Formula(MathEasing m, string u)
    {
        if (!m.UsesFormula || FormulaFunction(m) is not { } f) return $"(function (t) {{ return t < 0 ? 0 : t > 1 ? 1 : t; }})({u})";
        var (x0, dx, offset, scale) = m.Normalization;
        return $$"""
            (function (t) {
                t = t < 0 ? 0 : t > 1 ? 1 : t;
                {{f}}
                var v = (f({{N(x0)}} + {{N(dx)}} * t) - {{N(offset)}}) * {{N(scale)}};
                return isFinite(v) ? v : t;
              })({{u}})
            """;
    }

    /// <summary>两端值相同的公式的变化量: 与 <see cref="MathEasing.Offset"/> 相同 (截取后的 f(a + span·t) − f(a))。</summary>
    public static string FlatOffset(MathEasing m, string u)
    {
        if (!m.HasFlatEnds || FormulaFunction(m) is not { } f) return "0";
        var (a, span, fa) = m.FlatOffset;
        return $$"""
            (function (t) {
                t = t < 0 ? 0 : t > 1 ? 1 : t;
                {{f}}
                var v = f({{N(a)}} + {{N(span)}} * t) - {{N(fa)}};
                return isFinite(v) ? v : 0;
              })({{u}})
            """;
    }

    /// <summary>截取后的 f (局部函数 f): 超过界限 ±<see cref="MathEasing.ValueLimit"/> 的截到界限 (±∞ 也截), NaN 原样。</summary>
    private static string? FormulaFunction(MathEasing m)
    {
        if (!MathExpressionCompiler.TryToJavaScript(m.Expression, "x", out var js, out _)) return null;
        double limit = m.ValueLimit;
        return $"var f = function (x) {{ var y = {js}; return y > {N(limit)} ? {N(limit)} : y < {N(-limit)} ? {N(-limit)} : y; }};";
    }
}
