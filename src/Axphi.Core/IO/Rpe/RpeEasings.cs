using System.Globalization;
using System.Text.RegularExpressions;
using Axphi.Core.Animation;

namespace Axphi.Core.IO.Rpe;

/// <summary>
/// RPE 缓动编号 ↔ Axphi 预设缓动。
/// <para>编号表与 Re:PhiEdit / Phira (prpr/src/parse.rs 的 RPE_TWEEN_MAP) 一致:
/// 0、1 线性; 2 SineOut, 3 SineIn, 4 QuadOut, 5 QuadIn, 6 SineInOut, 7 QuadInOut, 8 CubicOut, 9 CubicIn,
/// 10 QuartOut, 11 QuartIn, 12 CubicInOut, 13 QuartInOut, 14 QuintOut, 15 QuintIn, 16 ExpoOut, 17 ExpoIn,
/// 18 CircOut, 19 CircIn, 20 BackOut, 21 BackIn, 22 CircInOut, 23 BackInOut, 24 ElasticOut, 25 ElasticIn,
/// 26 BounceOut, 27 BounceIn, 28 BounceInOut, 29 ElasticInOut。超出范围按线性。</para>
/// <para>RPE 没有 QuintInOut 和 ExpoInOut, 导出时这两种烘焙成线性事件。</para>
/// <para>easingLeft/easingRight (只取缓动曲线的一段) 导入为 <see cref="MathEasing"/>:
/// <c>(F(lerp(L, R, t)) - F(L)) / (F(R) - F(L))</c>, 与 Phira 的 ClampedTween 完全一致;
/// 导出时能认出这种表达式, 还原成 easingType + easingLeft/Right。</para>
/// </summary>
public static class RpeEasings
{
    private static readonly EasingPreset?[] Table =
    [
        null, null,
        EasingPreset.SineOut, EasingPreset.SineIn,
        EasingPreset.QuadOut, EasingPreset.QuadIn,
        EasingPreset.SineInOut, EasingPreset.QuadInOut,
        EasingPreset.CubicOut, EasingPreset.CubicIn,
        EasingPreset.QuartOut, EasingPreset.QuartIn,
        EasingPreset.CubicInOut, EasingPreset.QuartInOut,
        EasingPreset.QuintOut, EasingPreset.QuintIn,
        EasingPreset.ExpoOut, EasingPreset.ExpoIn,
        EasingPreset.CircOut, EasingPreset.CircIn,
        EasingPreset.BackOut, EasingPreset.BackIn,
        EasingPreset.CircInOut, EasingPreset.BackInOut,
        EasingPreset.ElasticOut, EasingPreset.ElasticIn,
        EasingPreset.BounceOut, EasingPreset.BounceIn,
        EasingPreset.BounceInOut, EasingPreset.ElasticInOut,
    ];

    /// <summary>RPE 缓动编号对应的预设; 线性 (含 0、1 和未知编号) 返回 null。</summary>
    public static EasingPreset? ToPreset(int easingType) =>
        easingType >= 0 && easingType < Table.Length ? Table[easingType] : null;

    /// <summary>预设对应的 RPE 编号; RPE 没有的 (QuintInOut, ExpoInOut) 返回 null。</summary>
    public static int? ToEasingType(EasingPreset preset)
    {
        for (int i = 2; i < Table.Length; i++)
            if (Table[i] == preset) return i;
        return null;
    }

    /// <summary>RPE 事件的缓动 (不含贝塞尔) 转成 Axphi 缓动。</summary>
    public static Easing FromRpe(int easingType, double left, double right)
    {
        var preset = ToPreset(easingType);
        if (preset is null) return Easing.Linear;
        left = Math.Clamp(left, 0, 1);
        right = Math.Clamp(right, 0, 1);
        if (IsFullRange(left, right)) return new PresetEasing(preset.Value);
        return Clamped(preset.Value, left, right);
    }

    internal static bool IsFullRange(double left, double right) =>
        (Math.Abs(left) < 1e-5 && Math.Abs(right - 1) < 1e-5) || left >= right;

    // ---------------- easingLeft/Right ↔ 数学表达式 ----------------

    private const string U = "§";

    /// <summary>各预设的公式 (与 <see cref="PennerEasings"/> 逐项对应), § 为自变量。</summary>
    private static string Template(EasingPreset p) => p switch
    {
        EasingPreset.SineIn => "1 - cos(§ * pi / 2)",
        EasingPreset.SineOut => "sin(§ * pi / 2)",
        EasingPreset.SineInOut => "-(cos(pi * §) - 1) / 2",
        EasingPreset.QuadIn => "§^2",
        EasingPreset.QuadOut => "1 - (1 - §)^2",
        EasingPreset.QuadInOut => "§ < 0.5 ? 2 * §^2 : 1 - (-2 * § + 2)^2 / 2",
        EasingPreset.CubicIn => "§^3",
        EasingPreset.CubicOut => "1 - (1 - §)^3",
        EasingPreset.CubicInOut => "§ < 0.5 ? 4 * §^3 : 1 - (-2 * § + 2)^3 / 2",
        EasingPreset.QuartIn => "§^4",
        EasingPreset.QuartOut => "1 - (1 - §)^4",
        EasingPreset.QuartInOut => "§ < 0.5 ? 8 * §^4 : 1 - (-2 * § + 2)^4 / 2",
        EasingPreset.QuintIn => "§^5",
        EasingPreset.QuintOut => "1 - (1 - §)^5",
        EasingPreset.QuintInOut => "§ < 0.5 ? 16 * §^5 : 1 - (-2 * § + 2)^5 / 2",
        EasingPreset.ExpoIn => "§ == 0 ? 0 : 2^(10 * § - 10)",
        EasingPreset.ExpoOut => "§ == 1 ? 1 : 1 - 2^(-10 * §)",
        EasingPreset.ExpoInOut => "§ == 0 ? 0 : § == 1 ? 1 : § < 0.5 ? 2^(20 * § - 10) / 2 : (2 - 2^(-20 * § + 10)) / 2",
        EasingPreset.CircIn => "1 - sqrt(1 - §^2)",
        EasingPreset.CircOut => "sqrt(1 - (§ - 1)^2)",
        EasingPreset.CircInOut => "§ < 0.5 ? (1 - sqrt(1 - 4 * §^2)) / 2 : (sqrt(1 - (-2 * § + 2)^2) + 1) / 2",
        EasingPreset.BackIn => "2.70158 * §^3 - 1.70158 * §^2",
        EasingPreset.BackOut => "1 + 2.70158 * (§ - 1)^3 + 1.70158 * (§ - 1)^2",
        EasingPreset.BackInOut => "§ < 0.5 ? (2 * §)^2 * (3.5949095 * 2 * § - 2.5949095) / 2 : ((2 * § - 2)^2 * (3.5949095 * (§ * 2 - 2) + 2.5949095) + 2) / 2",
        EasingPreset.ElasticIn => "§ == 0 ? 0 : § == 1 ? 1 : -2^(10 * § - 10) * sin((§ * 10 - 10.75) * (2 * pi / 3))",
        EasingPreset.ElasticOut => "§ == 0 ? 0 : § == 1 ? 1 : 2^(-10 * §) * sin((§ * 10 - 0.75) * (2 * pi / 3)) + 1",
        EasingPreset.ElasticInOut => "§ == 0 ? 0 : § == 1 ? 1 : § < 0.5 ? -(2^(20 * § - 10) * sin((20 * § - 11.125) * (2 * pi / 4.5))) / 2 : 2^(-20 * § + 10) * sin((20 * § - 11.125) * (2 * pi / 4.5)) / 2 + 1",
        EasingPreset.BounceIn => "1 - (" + BounceOut("(1 - §)") + ")",
        EasingPreset.BounceOut => BounceOut("§"),
        EasingPreset.BounceInOut => "§ < 0.5 ? (1 - (" + BounceOut("(1 - 2 * §)") + ")) / 2 : (1 + (" + BounceOut("(2 * § - 1)") + ")) / 2",
        _ => throw new ArgumentOutOfRangeException(nameof(p), p, null),
    };

    private static string BounceOut(string x) =>
        $"{x} < 1 / 2.75 ? 7.5625 * {x}^2 : {x} < 2 / 2.75 ? 7.5625 * ({x} - 1.5 / 2.75)^2 + 0.75 : {x} < 2.5 / 2.75 ? 7.5625 * ({x} - 2.25 / 2.75)^2 + 0.9375 : 7.5625 * ({x} - 2.625 / 2.75)^2 + 0.984375";

    private static string Num(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>
    /// 预设曲线在 [left, right] 上的一段, 归一化成 0→1 的缓动 (与 Phira 的 ClampedTween 相同)。
    /// 该段两端值相同 (无法归一化) 时同 RPE 按原样求值 (段末跳到终值), 表达式写成能归一化的等价形式 (见 <see cref="ClampedExpression"/>)。
    /// </summary>
    public static Easing Clamped(EasingPreset preset, double left, double right)
    {
        if (IsFullRange(left, right)) return new PresetEasing(preset);
        return new MathEasing(ClampedExpression(preset, left, right));
    }

    internal static string ClampedExpression(EasingPreset preset, double left, double right)
    {
        var f = PennerEasings.Get(preset);
        double f0 = Value(f, left), f1 = Value(f, right);
        double span = f1 - f0;
        bool flat = Math.Abs(span) < 1e-12;
        if (flat) span = 1; // 两端等值: 不归一化 (罕见, 例如弹性曲线的特殊区间)
        string body = Template(preset).Replace(U, $"lerp({Num(left)}, {Num(right)}, t)");
        string expr = $"(({body}) - ({Num(f0)})) / ({Num(span)})";
        // 两端等值的曲线公式两端相同, 现在会退化为线性; 换成段内逐位相同、端点为 0 和 1 的等价形式 (同读旧工程时的换算)
        if (flat && MathEasing.UpgradeLegacy(new MathEasing(expr)) is { } upgraded) expr = upgraded.Expression;
        return expr;
    }

    private static double Value(Func<double, double> f, double x) => x <= 0 ? 0 : x >= 1 ? 1 : f(x);

    private static readonly Regex LerpPattern = new(@"lerp\(([^,()]+), ([^,()]+), t\)", RegexOptions.CultureInvariant);

    /// <summary>
    /// 识别 <see cref="Clamped"/> 生成的表达式, 还原成 (预设, left, right)。用户改过的表达式认不出来;
    /// 带定义域的 (缓动面板"自定义"写的) 也不算, 由导出时烘焙。
    /// </summary>
    public static bool TryParseClamped(MathEasing easing, out EasingPreset preset, out double left, out double right)
    {
        if (easing.HasDomain)
        {
            (preset, left, right) = (default, 0, 1);
            return false;
        }
        if (ParseCache.TryGetValue(easing.Expression, out var cached))
        {
            (preset, left, right) = cached ?? default;
            return cached is not null;
        }
        bool ok = TryParseClampedCore(easing, out preset, out left, out right);
        if (ParseCache.Count > 4096) ParseCache.Clear();
        ParseCache[easing.Expression] = ok ? (preset, left, right) : null;
        return ok;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (EasingPreset, double, double)?> ParseCache = new();

    private static bool TryParseClampedCore(MathEasing easing, out EasingPreset preset, out double left, out double right)
    {
        preset = default;
        left = 0;
        right = 1;
        var m = LerpPattern.Match(easing.Expression);
        if (!m.Success
            || !double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double l)
            || !double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double r))
            return false;
        foreach (var p in Enum.GetValues<EasingPreset>())
        {
            if (ClampedExpression(p, l, r) != easing.Expression) continue;
            preset = p;
            left = l;
            right = r;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Phira 风格的截取曲线求值 (测试与烘焙用): (F(L + (R-L)t) - F(L)) / (F(R) - F(L))。
    /// </summary>
    internal static double EvaluateClamped(EasingPreset preset, double left, double right, double t)
    {
        var f = PennerEasings.Get(preset);
        double f0 = Value(f, left), f1 = Value(f, right);
        double span = f1 - f0;
        if (Math.Abs(span) < 1e-12) span = 1;
        t = Math.Clamp(t, 0, 1);
        return (Value(f, left + (right - left) * t) - f0) / span;
    }
}
