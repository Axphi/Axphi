using System.Globalization;
using System.Text.Json;
using Axphi.Core.Animation;

namespace Axphi.Presentation.Easings;

/// <summary>缓动面板里的一个预设 (显示名 + 曲线)。</summary>
public sealed record EasingPresetItem(string Name, Easing Easing)
{
    /// <summary>悬停提示: 显示名 + 文本形式 (可直接粘贴)。</summary>
    public string ToolTip => $"{Name}\n{EasingText.Format(Easing)}";

    public override string ToString() => Name;
}

/// <summary>
/// 缓动预设: 线性、定格、CSS 的 ease 系列、标准 Penner 曲线;
/// 以及 Penner 曲线的三次贝塞尔近似 (easings.net 给出的值), 供"转为贝塞尔"使用。
/// <para>面板按语义分栏: 特殊缓动 (Penner 公式, 再分官谱用到的 <see cref="OfficialSpecial"/> 与其余的 <see cref="OtherSpecial"/>)、
/// 贝塞尔预设 (<see cref="Bezier"/>, 同 AE 的线性 / 贝塞尔 / 定格插值)。</para>
/// </summary>
public static class EasingPresets
{
    public static readonly BezierEasing CssEase = new(0.25, 0.1, 0.25, 1);
    public static readonly BezierEasing CssEaseIn = new(0.42, 0, 1, 1);
    public static readonly BezierEasing CssEaseOut = new(0, 0, 0.58, 1);
    public static readonly BezierEasing CssEaseInOut = new(0.42, 0, 0.58, 1);

    /// <summary>线性曲线转为贝塞尔时的控制点 (在对角线上三等分, 同 AE)。</summary>
    public static readonly BezierEasing LinearBezier = new(1.0 / 3, 1.0 / 3, 2.0 / 3, 2.0 / 3);

    /// <summary>
    /// 官谱用到的 Penner 缓动: 二次、三次、四次、五次 × 缓入 / 缓出 / 缓入缓出, 共 12 个
    /// (统计 41 张官谱, 官方只用了这些)。
    /// </summary>
    public static bool IsOfficial(EasingPreset p) => p is
        EasingPreset.QuadIn or EasingPreset.QuadOut or EasingPreset.QuadInOut or
        EasingPreset.CubicIn or EasingPreset.CubicOut or EasingPreset.CubicInOut or
        EasingPreset.QuartIn or EasingPreset.QuartOut or EasingPreset.QuartInOut or
        EasingPreset.QuintIn or EasingPreset.QuintOut or EasingPreset.QuintInOut;

    /// <summary>贝塞尔预设栏: 线性、定格、CSS 的 ease 系列 (贝塞尔的可以直接拖动控制点继续编辑)。</summary>
    public static IReadOnlyList<EasingPresetItem> Bezier { get; } =
    [
        new("线性", Easing.Linear),
        new("缓入 (ease-in)", CssEaseIn),
        new("缓出 (ease-out)", CssEaseOut),
        new("缓入缓出 (ease-in-out)", CssEaseInOut),
        new("平滑 (ease)", CssEase),
        new("定格", Easing.Hold),
    ];

    /// <summary>特殊缓动栏的上组: 官谱用到的 12 个 Penner 缓动 (按枚举顺序, 同一族的缓入/缓出/缓入缓出相邻)。</summary>
    public static IReadOnlyList<EasingPresetItem> OfficialSpecial { get; } = Penner(official: true);

    /// <summary>特殊缓动栏的下组: 其余 18 个 Penner 缓动 (正弦、指数、圆形、回拉、弹性、弹跳)。</summary>
    public static IReadOnlyList<EasingPresetItem> OtherSpecial { get; } = Penner(official: false);

    /// <summary>所有预设 (用于显示名查找)。</summary>
    public static IReadOnlyList<EasingPresetItem> All { get; } = [.. Bezier, .. OfficialSpecial, .. OtherSpecial];

    private static List<EasingPresetItem> Penner(bool official) =>
        Enum.GetValues<EasingPreset>().Where(p => IsOfficial(p) == official)
            .Select(p => new EasingPresetItem(PresetName(p), new PresetEasing(p))).ToList();

    /// <summary>Penner 预设的中文名, 例如 "三次 缓出"。</summary>
    public static string PresetName(EasingPreset p)
    {
        var s = p.ToString();
        string family = s[..^(s.EndsWith("InOut") ? 5 : s.EndsWith("Out") ? 3 : 2)];
        string dir = s.EndsWith("InOut") ? "缓入缓出" : s.EndsWith("Out") ? "缓出" : "缓入";
        string name = family switch
        {
            "Sine" => "正弦",
            "Quad" => "二次",
            "Cubic" => "三次",
            "Quart" => "四次",
            "Quint" => "五次",
            "Expo" => "指数",
            "Circ" => "圆形",
            "Back" => "回拉",
            "Elastic" => "弹性",
            "Bounce" => "弹跳",
            _ => family,
        };
        return $"{name} {dir}";
    }

    /// <summary>
    /// 曲线的显示名: 预设用名字, 贝塞尔用 cubic-bezier(...) 形式, 表达式为 "自定义: sin(x), [5, 10]" (定义域 [0, 1] 时省略;
    /// 有值被截取且倍数不是默认值时加 ", 限制倍数 1e6")。
    /// </summary>
    public static string DisplayName(Easing e)
    {
        foreach (var item in All)
            if (item.Easing.Equals(e)) return item.Name;
        return e switch
        {
            MathEasing m => "自定义: " + m.Expression + (m.HasDomain ? $", [{CustomEasingInput.Short(m.DomainStart)}, {CustomEasingInput.Short(m.DomainEnd)}]" : "")
                            + (m.IsClamped && m.LimitFactor != MathEasing.DefaultLimitFactor ? $", 限制倍数 {MathEasing.FactorText(m.LimitFactor)}" : "")
                            + (m.StoresAmplitude ? ", k = " + EasingText.AmplitudeText(m, CustomEasingInput.Short) : ""),
            _ => EasingText.Format(e),
        };
    }

    /// <summary>
    /// 把曲线转成可编辑的三次贝塞尔: 贝塞尔原样返回, 线性用对角线控制点, Penner 预设用近似值;
    /// 没有近似的 (定格、弹性、弹跳、表达式) 返回 false。
    /// </summary>
    public static bool TryToBezier(Easing e, out BezierEasing bezier)
    {
        BezierEasing? b = e switch
        {
            BezierEasing x => x,
            LinearEasing => LinearBezier,
            PresetEasing p => p.Preset switch
            {
                EasingPreset.SineIn => new(0.12, 0, 0.39, 0),
                EasingPreset.SineOut => new(0.61, 1, 0.88, 1),
                EasingPreset.SineInOut => new(0.37, 0, 0.63, 1),
                EasingPreset.QuadIn => new(0.11, 0, 0.5, 0),
                EasingPreset.QuadOut => new(0.5, 1, 0.89, 1),
                EasingPreset.QuadInOut => new(0.45, 0, 0.55, 1),
                EasingPreset.CubicIn => new(0.32, 0, 0.67, 0),
                EasingPreset.CubicOut => new(0.33, 1, 0.68, 1),
                EasingPreset.CubicInOut => new(0.65, 0, 0.35, 1),
                EasingPreset.QuartIn => new(0.5, 0, 0.75, 0),
                EasingPreset.QuartOut => new(0.25, 1, 0.5, 1),
                EasingPreset.QuartInOut => new(0.76, 0, 0.24, 1),
                EasingPreset.QuintIn => new(0.64, 0, 0.78, 0),
                EasingPreset.QuintOut => new(0.22, 1, 0.36, 1),
                EasingPreset.QuintInOut => new(0.83, 0, 0.17, 1),
                EasingPreset.ExpoIn => new(0.7, 0, 0.84, 0),
                EasingPreset.ExpoOut => new(0.16, 1, 0.3, 1),
                EasingPreset.ExpoInOut => new(0.87, 0, 0.13, 1),
                EasingPreset.CircIn => new(0.55, 0, 1, 0.45),
                EasingPreset.CircOut => new(0, 0.55, 0.45, 1),
                EasingPreset.CircInOut => new(0.85, 0, 0.15, 1),
                EasingPreset.BackIn => new(0.36, 0, 0.66, -0.56),
                EasingPreset.BackOut => new(0.34, 1.56, 0.64, 1),
                EasingPreset.BackInOut => new(0.68, -0.6, 0.32, 1.6),
                _ => null,
            },
            _ => null,
        };
        bezier = b!;
        return b is not null;
    }
}

/// <summary>
/// 缓动的文本形式 (复制到系统剪贴板、从剪贴板粘贴):
/// <c>cubic-bezier(x1, y1, x2, y2)</c>、<c>linear</c>、<c>hold</c>、CSS 关键字 (<c>ease</c>、<c>ease-in</c> …)、
/// 预设名 (如 <c>cubicOut</c>, 同工程文件)、<c>math: 表达式</c> (有定义域时 <c>math: sin(x); 5, 10</c>;
/// 截取倍数影响曲线或不是默认值时再加 <c>; limit 1e4</c>, 规则同工程文件, 见 <see cref="MathEasing.FromStored"/>;
/// 两端值相同的公式的幅度不是 1 时再加 <c>; k 50</c> 或 <c>; k 50, 20</c> (x, y), 见 <see cref="MathEasing.AmplitudeX"/>)。
/// 也接受 4 个逗号分隔的数 (可带方括号)。
/// </summary>
public static class EasingText
{
    private const string MathPrefix = "math:";
    private const string LimitKeyword = "limit";

    public static string Format(Easing e) => e switch
    {
        LinearEasing => "linear",
        HoldEasing => "hold",
        BezierEasing b => $"cubic-bezier({N(b.X1)}, {N(b.Y1)}, {N(b.X2)}, {N(b.Y2)})",
        PresetEasing p => JsonNamingPolicy.CamelCase.ConvertName(p.Preset.ToString()),
        MathEasing m => MathPrefix + " " + m.Expression
                        + (m.HasDomain || m.StoresLimitFactor ? $"; {CustomEasingInput.Exact(m.DomainStart)}, {CustomEasingInput.Exact(m.DomainEnd)}" : "")
                        + (m.StoresLimitFactor ? $"; {LimitKeyword} {MathEasing.FactorText(m.LimitFactor)}" : "")
                        + (m.StoresAmplitude ? $"; {AmplitudeKeyword} {AmplitudeText(m, CustomEasingInput.Exact)}" : ""),
        _ => e.ToString(),
    };

    private const string AmplitudeKeyword = "k";

    /// <summary>幅度的文字: 两个分量相同时写一个数, 否则 <c>kx, ky</c>。</summary>
    public static string AmplitudeText(MathEasing m, Func<double, string> number) =>
        m.AmplitudeX.Equals(m.AmplitudeY) ? number(m.AmplitudeX) : $"{number(m.AmplitudeX)}, {number(m.AmplitudeY)}";

    private static string N(double v) => Math.Round(v, 4).ToString("0.####", CultureInfo.InvariantCulture);

    public static bool TryParse(string? text, out Easing easing)
    {
        easing = Easing.Linear;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim();

        if (s.StartsWith(MathPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var body = s[MathPrefix.Length..].Trim();
            double a = 0, b = 1;
            double? limit = null;
            double kx = 1, ky = 1;
            if (CustomEasingInput.TrySplitSuffixes(body, out var rest, out var limitText, out var amplitude))
            {
                if (limitText is not null)
                {
                    if (!CustomEasingInput.TryParseNumber(limitText, out double f)) return false;
                    limit = f;
                }
                if (amplitude is { } k
                    && (!CustomEasingInput.TryParseNumber(k.X, out kx) || !CustomEasingInput.TryParseNumber(k.Y, out ky)))
                    return false;
                body = rest;
            }
            if (body.Contains(';'))
            {
                if (!CustomEasingInput.TrySplit(body, out var f, out var sa, out var sb)
                    || !CustomEasingInput.TryParseNumber(sa, out a) || !CustomEasingInput.TryParseNumber(sb, out b))
                    return false;
                body = f;
            }
            var m = MathEasing.FromStored(body, a, b, limit).WithAmplitude(kx, ky);
            if (!m.IsValid) return false;
            easing = m;
            return true;
        }

        switch (s.ToLowerInvariant())
        {
            case "linear": easing = Easing.Linear; return true;
            case "hold" or "step-end": easing = Easing.Hold; return true;
            case "ease": easing = EasingPresets.CssEase; return true;
            case "ease-in": easing = EasingPresets.CssEaseIn; return true;
            case "ease-out": easing = EasingPresets.CssEaseOut; return true;
            case "ease-in-out": easing = EasingPresets.CssEaseInOut; return true;
        }
        if (Enum.TryParse<EasingPreset>(s, ignoreCase: true, out var preset) && !int.TryParse(s, out _))
        {
            easing = new PresetEasing(preset);
            return true;
        }

        // cubic-bezier(a, b, c, d) / [a, b, c, d] / a, b, c, d
        if (s.StartsWith("cubic-bezier", StringComparison.OrdinalIgnoreCase)) s = s["cubic-bezier".Length..].Trim();
        s = s.Trim('(', ')', '[', ']', ' ');
        var parts = s.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 4) return false;
        var v = new double[4];
        for (int i = 0; i < 4; i++)
            if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]) || !double.IsFinite(v[i]))
                return false;
        if (v[0] is < 0 or > 1 || v[2] is < 0 or > 1) return false;
        easing = new BezierEasing(v[0], v[1], v[2], v[3]);
        return true;
    }
}
