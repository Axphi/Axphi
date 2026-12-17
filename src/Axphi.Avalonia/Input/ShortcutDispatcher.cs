using Avalonia.Controls;
using Avalonia.Input;
using AvaloniaEdit.Editing;
using Axphi.Presentation.Input;

namespace Axphi.Input;

/// <summary>
/// 把按键映射到 <see cref="CommandRegistry"/> 里的命令。
/// 挂在窗口的 KeyDown (冒泡) 上: 文本框先处理自己的按键, 处理不了的才轮到这里;
/// 不带 Ctrl 的单键快捷键在文本框 (包括表达式编辑器的 TextArea) 获得焦点时不响应 (否则打字时按空格会播放)。
/// 一个手势可以分给场合互斥的几个命令 (例如 R: 判定线编辑模式里放置 Flick, 其他时候显示旋转), 由 <see cref="CommandRegistry.Pick"/> 选出当前生效的那个。
/// </summary>
public sealed class ShortcutDispatcher
{
    private readonly CommandRegistry _registry;
    private Dictionary<KeyGesture, List<AppCommand>> _map = new();

    public ShortcutDispatcher(CommandRegistry registry)
    {
        _registry = registry;
        registry.Changed += (_, _) => Rebuild();
        Rebuild();
    }

    public bool TryHandle(KeyEventArgs e, IInputElement? focused)
    {
        if (e.Handled) return false;
        // macOS 上 ⌘ 当 Ctrl: 注册表里的 "Ctrl+S" 在 mac 上就是 ⌘S
        var gesture = new KeyGesture(e.Key, PlatformInput.Normalize(e.KeyModifiers));
        if (!_map.TryGetValue(gesture, out var candidates)) return false;
        if (CommandRegistry.Pick(candidates, inTextInput: focused is TextBox or TextArea) is not { } cmd) return false;
        cmd.Command.Execute(null);
        e.Handled = true;
        return true;
    }

    /// <summary>某命令的第一个快捷键, 用于菜单上的提示。</summary>
    public KeyGesture? GestureOf(string id) =>
        _registry.Find(id)?.Gestures.Select(GestureFormatter.TryParse).FirstOrDefault(g => g is not null);

    private void Rebuild()
    {
        var map = new Dictionary<KeyGesture, List<AppCommand>>();
        foreach (var c in _registry.Commands)
            foreach (var g in c.Gestures)
                if (GestureFormatter.TryParse(g) is { } kg)
                {
                    if (!map.TryGetValue(kg, out var list)) map[kg] = list = [];
                    if (!list.Contains(c)) list.Add(c);
                }
        _map = map;
    }
}
