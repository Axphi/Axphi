using System.Globalization;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;

namespace Axphi.Presentation.Timeline;

/// <summary>属性值与文本互转 (时间线上的数值显示和输入)。</summary>
public static class ValueFormat
{
    public static string Format(object value) => value switch
    {
        double d => TimeFormat.Number(d),
        Vec2 v => $"{TimeFormat.Number(v.X)}, {TimeFormat.Number(v.Y)}",
        NoteKind k => KindName(k),
        bool b => b ? "开" : "关",
        _ => value.ToString() ?? string.Empty,
    };

    /// <summary>
    /// 解析输入。Vec2 可只写一个分量 (另一个保持 <paramref name="current"/>), 例如 "3" 或 ", 2"。
    /// 支持 "+=2" / "-=2" 形式的相对修改 (仅数值)。
    /// </summary>
    public static bool TryParse(Type type, string text, object current, out object value)
    {
        value = current;
        text = text.Trim();
        if (type == typeof(double))
        {
            if (!TryNumber(text, (double)current, out double d)) return false;
            value = d;
            return true;
        }
        if (type == typeof(Vec2))
        {
            // "x, y" / "x y" / "x" (只改 X) / ", y" (只改 Y); 空的分量保持原值
            var cur = (Vec2)current;
            string[] comps = text.Split([',', '，']);
            if (comps.Length == 1) comps = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (comps.Length is 0 or > 2) return false;
            double x = cur.X, y = cur.Y;
            if (comps[0].Trim() is { Length: > 0 } sx && !TryNumber(sx, cur.X, out x)) return false;
            if (comps.Length == 2 && comps[1].Trim() is { Length: > 0 } sy && !TryNumber(sy, cur.Y, out y)) return false;
            value = new Vec2(x, y);
            return true;
        }
        if (type == typeof(NoteKind))
        {
            foreach (var k in Enum.GetValues<NoteKind>())
                if (string.Equals(text, k.ToString(), StringComparison.OrdinalIgnoreCase) || text == KindName(k))
                {
                    value = k;
                    return true;
                }
            return false;
        }
        if (type == typeof(bool))
        {
            if (text is "开" or "1" or "true" or "True" or "是") { value = true; return true; }
            if (text is "关" or "0" or "false" or "False" or "否") { value = false; return true; }
            return false;
        }
        return false;
    }

    private static bool TryNumber(string text, double current, out double v)
    {
        if (text.StartsWith("+=") || text.StartsWith("-="))
        {
            if (!double.TryParse(text[2..], NumberStyles.Float, CultureInfo.InvariantCulture, out double delta)) { v = 0; return false; }
            v = text[0] == '+' ? current + delta : current - delta;
            return double.IsFinite(v);
        }
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && double.IsFinite(v);
    }

    public static string KindName(NoteKind k) => k switch
    {
        NoteKind.Tap => "Tap",
        NoteKind.Drag => "Drag",
        NoteKind.Hold => "Hold",
        NoteKind.Flick => "Flick",
        _ => k.ToString(),
    };

    /// <summary>数值属性可以拖动修改的分量数 (double 1 个, Vec2 2 个, 其他不可拖动)。</summary>
    public static int ScrubComponents(Type type) => type == typeof(double) ? 1 : type == typeof(Vec2) ? 2 : 0;

    /// <summary>对某个分量加上 delta。</summary>
    public static object AddToComponent(object value, int component, double delta) => value switch
    {
        double d => d + delta,
        Vec2 v => component == 0 ? v with { X = v.X + delta } : v with { Y = v.Y + delta },
        _ => value,
    };
}
