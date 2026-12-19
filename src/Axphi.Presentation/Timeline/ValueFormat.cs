using Axphi.Core.Animation;
using Axphi.Core.Animation.Expressions;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;

namespace Axphi.Presentation.Timeline;

/// <summary>数值在界面上的单位。百分比显示为 ×100 (存的仍是 0~1 / 倍数); 单位符号画成暗色。</summary>
public enum ValueUnit
{
    None,
    /// <summary>百分比 (不透明度、缩放): 显示 ×100, 输入 "50" 或 "50%" 都是 0.5。</summary>
    Percent,
    /// <summary>角度 (°)。</summary>
    Degrees,
}

/// <summary>
/// 属性值与文本互转 (时间线上的数值显示和输入)。带 <see cref="ValueDisplay"/> 的方法按显示方式换算 (百分比 ×100、坐标写法);
/// 传 <see cref="ValueUnit"/> 时只换算单位。
/// </summary>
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

    // ================= 单位 =================

    /// <summary>属性的单位: 不透明度、缩放为百分比, 角度为 °。</summary>
    public static ValueUnit UnitOf(IAnimatedProperty property) => property.Role switch
    {
        PropertyRole.Opacity or PropertyRole.LineScale or PropertyRole.NoteScale => ValueUnit.Percent,
        PropertyRole.Rotation => ValueUnit.Degrees,
        _ => ValueUnit.None,
    };

    /// <summary>单位符号 ("%"、"°"; 没有单位为空)。</summary>
    public static string Symbol(ValueUnit unit) => unit switch
    {
        ValueUnit.Percent => "%",
        ValueUnit.Degrees => "°",
        _ => "",
    };

    /// <summary>存储值 → 显示的数 (百分比 ×100, 坐标按写法换算)。</summary>
    public static double ToDisplay(double value, ValueDisplay display, int component = 0) => display.ToDisplay(value, component);

    /// <summary>显示的数 → 存储值。</summary>
    public static double FromDisplay(double value, ValueDisplay display, int component = 0) => display.FromDisplay(value, component);

    /// <summary>一个分量的数字部分 (不含单位符号), 例如不透明度 0.245 → "24.5"。</summary>
    public static string Number(double value, ValueDisplay display, int component = 0) =>
        TimeFormat.Number(display.ToDisplay(value, component));

    /// <summary>数值的第 <paramref name="component"/> 个分量 (double 只有 0)。</summary>
    public static double Component(object value, int component) => value switch
    {
        double d => d,
        Vec2 v => component == 0 ? v.X : v.Y,
        _ => 0,
    };

    /// <summary>带单位的完整文本 (例如 "24.5%"、"100%, -100%"、"30°")。</summary>
    public static string Format(object value, ValueDisplay display)
    {
        string sym = Symbol(display.Unit);
        return value switch
        {
            double d => Number(d, display) + sym,
            Vec2 v => $"{Number(v.X, display, 0)}{sym}, {Number(v.Y, display, 1)}{sym}",
            _ => Format(value),
        };
    }

    /// <summary>输入框里的初始文本 (显示的数, 不带单位符号): 某个分量 (Vec2) 或整个值。</summary>
    public static string EditText(object value, int component, ValueDisplay display) => value switch
    {
        Vec2 v when component >= 0 => Number(component == 0 ? v.X : v.Y, display, component),
        Vec2 v => $"{Number(v.X, display, 0)}, {Number(v.Y, display, 1)}",
        double d => Number(d, display),
        _ => Format(value),
    };

    // ================= 解析 =================

    /// <summary>
    /// 解析输入。Vec2 可只写一个分量 (另一个保持 <paramref name="current"/>), 例如 "3" 或 ", 2"。
    /// 支持 "+=2" / "-=2" 形式的相对修改 (仅数值)。
    /// </summary>
    public static bool TryParse(Type type, string text, object current, out object value) =>
        TryParse(type, text, current, ValueUnit.None, out value);

    /// <summary>
    /// 按显示方式解析输入: 数字是显示的数 (百分比 "50" 或 "50%" 都是 0.5, 角度可以带 "°", 坐标按写法换算),
    /// 相对修改 "+=10" 也按显示的数算。
    /// </summary>
    public static bool TryParse(Type type, string text, object current, ValueDisplay display, out object value)
    {
        value = current;
        text = text.Trim();
        if (type == typeof(double))
        {
            if (!TryNumber(text, (double)current, display, 0, out double d)) return false;
            value = d;
            return true;
        }
        if (type == typeof(Vec2))
        {
            // "x, y" / "x y" / "x" (只改 X) / ", y" (只改 Y); 空的分量保持原值
            var cur = (Vec2)current;
            string[] comps = text.Split([',', '，']);
            if (comps.Length == 1)
            {
                var pair = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (pair.Length == 2 && TryNumber(pair[0], cur.X, display, 0, out _)
                    && TryNumber(pair[1], cur.Y, display, 1, out _)) comps = pair;
            }
            if (comps.Length is 0 or > 2) return false;
            double x = cur.X, y = cur.Y;
            if (comps[0].Trim() is { Length: > 0 } sx && !TryNumber(sx, cur.X, display, 0, out x)) return false;
            if (comps.Length == 2 && comps[1].Trim() is { Length: > 0 } sy && !TryNumber(sy, cur.Y, display, 1, out y)) return false;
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

    /// <summary>单个分量的输入框直接求出一个数。函数里的逗号不分隔坐标。</summary>
    public static bool TryParseField(string text, object current, ValueDisplay display, int component, out object value)
    {
        if (component < 0 || current is not Vec2 v)
            return TryParse(current.GetType(), text, current, display, out value);
        value = current;
        if (!TryNumber(text, component == 0 ? v.X : v.Y, display, component, out double n)) return false;
        value = WithComponent(v, component, n);
        return true;
    }

    /// <summary>解析一个数 (显示的数, 可带单位符号), 换回第 <paramref name="component"/> 个分量的存储值。</summary>
    private static bool TryNumber(string text, double current, ValueDisplay display, int component, out double v)
    {
        v = 0;
        if (!TryDisplayNumber(text, display.ToDisplay(current, component), display.Unit, out double d)) return false;
        v = display.FromDisplay(d, component);
        return double.IsFinite(v);
    }

    /// <summary>
    /// 解析一个显示的数 (可带单位符号): 普通的数, 或相对 <paramref name="currentDisplay"/> 的 "+=2" / "-=2"。结果仍是显示的数。
    /// </summary>
    public static bool TryDisplayNumber(string text, double currentDisplay, ValueUnit unit, out double display)
    {
        display = 0;
        text = text.Trim();
        // 单位符号可写可不写 (也接受全角 ％)
        if (unit != ValueUnit.None) text = text.TrimEnd('%', '％', '°', ' ');
        if (text.StartsWith("+=") || text.StartsWith("-="))
        {
            if (!MathExpressionCompiler.TryNumber(text[2..], out double delta)) return false;
            display = text[0] == '+' ? currentDisplay + delta : currentDisplay - delta;
            return double.IsFinite(display);
        }
        return MathExpressionCompiler.TryNumber(text, out display);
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

    /// <summary>把某个分量设为 x。</summary>
    public static object WithComponent(object value, int component, double x) => value switch
    {
        double => x,
        Vec2 v => component == 0 ? v with { X = x } : v with { Y = x },
        _ => value,
    };
}
