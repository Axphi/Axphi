using Avalonia.Input;
using Axphi.Presentation.Input;

namespace Axphi.Input;

/// <summary>
/// 平台相关的输入习惯。
/// <para>macOS 上 ⌘ (Command, Avalonia 里是 <see cref="KeyModifiers.Meta"/>) 当作 Ctrl 用: 快捷键、Ctrl+拖动、Ctrl+滚轮等
/// 都认 ⌘, 这样 mac 用户按 ⌘S 保存、⌘Z 撤销; 物理的 Control 键也照样算 Ctrl。快捷键在注册表里仍写成 "Ctrl+…", 两个平台共用。</para>
/// </summary>
public static class PlatformInput
{
    public static bool IsMac { get; } = OperatingSystem.IsMacOS();

    /// <summary>修饰键归一化: macOS 上 ⌘ → Ctrl。</summary>
    public static KeyModifiers Normalize(KeyModifiers m) =>
        IsMac && m.HasFlag(KeyModifiers.Meta) ? (m & ~KeyModifiers.Meta) | KeyModifiers.Control : m;

    /// <summary>指针手势用的修饰键 (先归一化: macOS 上 ⌘ → Ctrl)。Meta 等其他修饰键不算。</summary>
    public static InputModifiers Modifiers(KeyModifiers raw)
    {
        var m = Normalize(raw);
        return (m.HasFlag(KeyModifiers.Shift) ? InputModifiers.Shift : 0)
               | (m.HasFlag(KeyModifiers.Control) ? InputModifiers.Ctrl : 0)
               | (m.HasFlag(KeyModifiers.Alt) ? InputModifiers.Alt : 0);
    }

    /// <summary>这个键本身是否是"Ctrl"(macOS 上包括 ⌘)。</summary>
    public static bool IsCtrlKey(Key key) =>
        key is Key.LeftCtrl or Key.RightCtrl || IsMac && key is Key.LWin or Key.RWin;

    /// <summary>菜单上显示的快捷键: macOS 上把 Ctrl 显示成 ⌘ (Avalonia 在 mac 上按系统习惯显示 Meta)。</summary>
    public static KeyGesture? ForDisplay(KeyGesture? g) =>
        g is not null && IsMac && g.KeyModifiers.HasFlag(KeyModifiers.Control)
            ? new KeyGesture(g.Key, (g.KeyModifiers & ~KeyModifiers.Control) | KeyModifiers.Meta)
            : g;

    /// <summary>
    /// 触摸板捏合的放大量 → 缩放倍数。macOS 的 magnification 是每个事件的相对变化 (新比例 = 旧比例 × (1 + m)),
    /// 夹住异常值, 防止一下缩放太多。
    /// </summary>
    public static double MagnifyFactor(double magnification) => 1 + Math.Clamp(magnification, -0.5, 1.0);
}
