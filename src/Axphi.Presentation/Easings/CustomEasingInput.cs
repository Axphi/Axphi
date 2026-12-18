using System.Globalization;
using System.Text.RegularExpressions;
using Axphi.Core.Animation.Expressions;

namespace Axphi.Presentation.Easings;

/// <summary>
/// 缓动面板"自定义"栏的文本处理: 拆分一行写法 <c>f(x); a, b</c> (或 <c>f(x); a; b</c>, 定义域可带方括号; 末尾可再加 <c>; limit 1e6</c>、<c>; k 50</c>),
/// 解析定义域的数 (也可以是常量表达式, 如 <c>pi/2</c>、<c>Math.PI</c>), 以及数的显示格式。
/// </summary>
public static class CustomEasingInput
{
    /// <summary>
    /// 把 <c>f(x); a, b</c> / <c>f(x); a; b</c> / <c>f(x); [a, b]</c> 拆成三段。没有分号或定义域不完整 (例如正在输入) 时返回 false。
    /// 表达式里的逗号 (如 <c>pow(x, 2)</c>) 不受影响: 先按第一个分号分开。
    /// </summary>
    public static bool TrySplit(string text, out string formula, out string start, out string end)
    {
        formula = text.Trim();
        start = end = "";
        int semi = text.IndexOf(';');
        if (semi < 0) return false;
        var rest = text[(semi + 1)..];
        string[] parts = rest.Contains(';') ? rest.Split(';') : rest.Trim().Trim('[', ']', '(', ')').Split(',');
        if (parts.Length != 2) return false;
        string a = parts[0].Trim().TrimStart('[', '('), b = parts[1].Trim().TrimEnd(']', ')');
        if (a.Length == 0 || b.Length == 0) return false;
        formula = text[..semi].Trim();
        start = a.Trim();
        end = b.Trim();
        return true;
    }

    /// <summary>一行写法末尾的截取倍数 <c>; limit 1e4</c> (也接受 <c>limit=1e4</c>、<c>limit: 1e4</c>)。</summary>
    private static readonly Regex LimitSuffix = new(@";\s*limit\s*[:=]?\s*([^;]*?)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// 去掉末尾的 <c>; limit 倍数</c>: 有时返回 true, <paramref name="rest"/> 为前面的部分 (<c>f(x); a, b</c>),
    /// <paramref name="limit"/> 为倍数的文字 (可能为空或不是数, 由调用方检查)。
    /// </summary>
    public static bool TrySplitLimit(string text, out string rest, out string limit)
    {
        rest = text;
        limit = "";
        var m = LimitSuffix.Match(text);
        if (!m.Success) return false;
        rest = text[..m.Index].Trim();
        limit = m.Groups[1].Value.Trim();
        return true;
    }

    /// <summary>一行写法末尾的幅度 <c>; k 50</c> 或 <c>; k 50, 20</c> (x, y; 也接受 <c>k=50</c>、<c>k: 50</c>)。</summary>
    private static readonly Regex AmplitudeSuffix = new(@";\s*k(?:\s+|\s*[:=]\s*)([^;]*?)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// 去掉末尾的 <c>; k kx[, ky]</c>: 有时返回 true, <paramref name="rest"/> 为前面的部分, <paramref name="kx"/>、<paramref name="ky"/> 为两个分量的文字
    /// (只写一个时两个相同; 可能不是数, 由调用方检查)。
    /// </summary>
    public static bool TrySplitAmplitude(string text, out string rest, out string kx, out string ky)
    {
        rest = text;
        kx = ky = "";
        var m = AmplitudeSuffix.Match(text);
        if (!m.Success) return false;
        rest = text[..m.Index].Trim();
        var parts = m.Groups[1].Value.Trim().Trim('(', ')', '[', ']').Split(',');
        kx = parts[0].Trim();
        ky = parts.Length > 1 ? parts[1].Trim() : kx;
        return true;
    }

    /// <summary>
    /// 去掉一行写法末尾的 <c>; limit …</c> 和 <c>; k …</c> (顺序不限)。返回是否有任何一个; 没写的那项为 null。
    /// </summary>
    public static bool TrySplitSuffixes(string text, out string rest, out string? limit, out (string X, string Y)? amplitude)
    {
        rest = text;
        limit = null;
        amplitude = null;
        bool any = false;
        for (bool changed = true; changed;)
        {
            changed = false;
            if (amplitude is null && TrySplitAmplitude(rest, out var r1, out var kx, out var ky))
            {
                (rest, amplitude, changed, any) = (r1, (kx, ky), true, true);
            }
            if (limit is null && TrySplitLimit(rest, out var r2, out var l))
            {
                (rest, limit, changed, any) = (r2, l, true, true);
            }
        }
        return any;
    }

    /// <summary>定义域的一个数: 普通数字, 或不含 x 的常量表达式 (pi/2、Math.PI、2*pi)。</summary>
    public static bool TryParseNumber(string? text, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return double.IsFinite(value);
        if (!MathExpressionCompiler.TryCompile(text, out var fn, out _)) return false;
        double v0 = fn(0), v1 = fn(1);
        if (!double.IsFinite(v0) || v0 != v1) return false; // 含 x 的不算常量
        value = v0;
        return true;
    }

    /// <summary>精确形式 (可原样读回), 用于填回输入框和文本形式。</summary>
    public static string Exact(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>简短形式 (6 位有效数字), 用于显示名。</summary>
    public static string Short(double v) => v.ToString("G6", CultureInfo.InvariantCulture);
}
