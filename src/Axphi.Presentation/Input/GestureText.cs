namespace Axphi.Presentation.Input;

/// <summary>
/// 文本手势 (如 "Ctrl+Shift+Z") 的规范化与比较。只做与 UI 框架无关的文本处理:
/// 修饰键统一写法和顺序 (Ctrl+Shift+Alt+Meta), 按键名不区分大小写。
/// </summary>
public static class GestureText
{
    private static readonly string[] ModifierOrder = ["Ctrl", "Shift", "Alt", "Meta"];

    /// <summary>规范化; 空白或无法识别 (没有按键) 时返回空串。</summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        // "Ctrl++" 这类以加号为按键的写法: 末尾两个空段
        string key = parts[^1];
        int modifierCount = parts.Length - 1;
        if (key.Length == 0 && parts.Length >= 2 && parts[^2].Length == 0)
        {
            key = "+";
            modifierCount = parts.Length - 2;
        }
        if (key.Length == 0) return "";

        var modifiers = new HashSet<string>();
        for (int i = 0; i < modifierCount; i++)
        {
            if (CanonicalModifier(parts[i]) is not { } m) return "";
            modifiers.Add(m);
        }
        var ordered = ModifierOrder.Where(modifiers.Contains).Append(key);
        return string.Join('+', ordered);
    }

    /// <summary>两个手势是否相同 (修饰键顺序、大小写无关)。</summary>
    public static bool AreEqual(string? a, string? b) =>
        string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>用作字典键的形式 (规范化后转大写)。</summary>
    public static string Key(string? text) => Normalize(text).ToUpperInvariant();

    /// <summary>
    /// 给人看的写法 (快捷键设置、冲突提示): 修饰键同 <see cref="Normalize"/>, 按键名换成符号 ——
    /// 标点键 ("OemComma" → ","、"OemSemicolon" → ";" 等, 同菜单里 Avalonia 的写法)、数字键 ("D0" → "0")、方向键 ("Left" → "←")。
    /// 存的文本 (注册表、keybindings.json) 不变。无法识别的原样返回。
    /// </summary>
    public static string ToDisplay(string? text)
    {
        string normalized = Normalize(text);
        if (normalized.Length == 0) return text ?? "";
        int split = normalized.EndsWith("++", StringComparison.Ordinal) ? normalized.Length - 1 : normalized.LastIndexOf('+') + 1;
        string key = normalized[split..];
        return KeySymbols.TryGetValue(key, out var symbol) ? normalized[..split] + symbol : normalized;
    }

    /// <summary>按键名 (Avalonia 的 Key 名, 含同值的别名) → 显示的符号。标点键同 Avalonia 菜单的写法。</summary>
    private static readonly Dictionary<string, string> KeySymbols = new(StringComparer.OrdinalIgnoreCase)
    {
        ["D0"] = "0", ["D1"] = "1", ["D2"] = "2", ["D3"] = "3", ["D4"] = "4",
        ["D5"] = "5", ["D6"] = "6", ["D7"] = "7", ["D8"] = "8", ["D9"] = "9",
        ["OemComma"] = ",", ["OemPeriod"] = ".", ["OemMinus"] = "-", ["OemPlus"] = "+",
        ["OemSemicolon"] = ";", ["Oem1"] = ";", ["OemQuestion"] = "/", ["Oem2"] = "/",
        ["OemTilde"] = "`", ["Oem3"] = "`", ["OemOpenBrackets"] = "[", ["Oem4"] = "[",
        ["OemPipe"] = "|", ["Oem5"] = "|", ["OemCloseBrackets"] = "]", ["Oem6"] = "]",
        ["OemQuotes"] = "\"", ["Oem7"] = "\"", ["OemBackslash"] = "\\", ["Oem102"] = "\\",
        ["Add"] = "+", ["Subtract"] = "-", ["Multiply"] = "*", ["Divide"] = "/", ["Decimal"] = ".",
        ["Left"] = "←", ["Right"] = "→", ["Up"] = "↑", ["Down"] = "↓",
    };

    private static string? CanonicalModifier(string m) => m.ToLowerInvariant() switch
    {
        "ctrl" or "control" => "Ctrl",
        "shift" => "Shift",
        "alt" => "Alt",
        "meta" or "win" or "cmd" or "⌘" => "Meta",
        _ => null,
    };
}
