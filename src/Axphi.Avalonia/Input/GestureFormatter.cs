using Avalonia.Input;
using Axphi.Presentation.Input;

namespace Axphi.Input;

/// <summary>
/// Avalonia 按键 ↔ 注册表里的文本手势 (如 "Ctrl+Shift+Z")。
/// 解析用 <see cref="KeyGesture.Parse"/> (快捷键分派也用它); 格式化输出它能解析回来的写法,
/// 修饰键顺序与 <see cref="GestureText"/> 一致 (Ctrl+Shift+Alt+Meta)。
/// </summary>
public static class GestureFormatter
{
    /// <summary>
    /// 同一个值有多个枚举名的按键用哪个名字 (否则 <c>Key.Enter.ToString()</c> 会是 "Return", Oem 键可能是 "Oem4" 之类)。
    /// </summary>
    private static readonly Dictionary<Key, string> PreferredNames = new[]
    {
        "Enter", "CapsLock", "PageUp", "PageDown", "PrintScreen", "OemSemicolon", "OemQuestion", "OemTilde",
        "OemOpenBrackets", "OemPipe", "OemCloseBrackets", "OemQuotes", "OemBackslash",
    }.ToDictionary(Enum.Parse<Key>, n => n);

    /// <summary>单独按下不构成快捷键的键 (修饰键本身、输入法处理中的键等)。</summary>
    public static bool IsModifierOrIgnored(Key key) => key is Key.None
        or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
        or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin
        or Key.System or Key.ImeProcessed or Key.DeadCharProcessed;

    /// <summary>把一次按键格式化成文本手势; 只按了修饰键时返回 null。</summary>
    public static string? Format(Key key, KeyModifiers modifiers)
    {
        if (IsModifierOrIgnored(key)) return null;
        var parts = new List<string>(5);
        if (modifiers.HasFlag(KeyModifiers.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(KeyModifiers.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(KeyModifiers.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(KeyModifiers.Meta)) parts.Add("Meta");
        parts.Add(PreferredNames.GetValueOrDefault(key) ?? key.ToString());
        var text = string.Join('+', parts);
        // 只输出分派器解析得回来、且解析结果相同的写法
        return TryParse(text) is { } g && g.Key == key && g.KeyModifiers == modifiers ? text : null;
    }

    /// <summary>解析文本手势; 无法解析时返回 null。</summary>
    public static KeyGesture? TryParse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try { return KeyGesture.Parse(text); }
        catch (Exception ex) when (ex is ArgumentException or FormatException) { return null; }
    }
}
