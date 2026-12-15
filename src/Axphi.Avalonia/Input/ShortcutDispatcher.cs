using Avalonia.Controls;
using Avalonia.Input;
using Axphi.Presentation.Input;

namespace Axphi.Input;

/// <summary>
/// 把按键映射到 <see cref="CommandRegistry"/> 里的命令。
/// 挂在窗口的 KeyDown (冒泡) 上: 文本框先处理自己的按键, 处理不了的才轮到这里;
/// 不带 Ctrl 的单键快捷键在文本框获得焦点时不响应 (否则打字时按空格会播放)。
/// </summary>
public sealed class ShortcutDispatcher
{
    private readonly CommandRegistry _registry;
    private Dictionary<KeyGesture, AppCommand> _map = new();

    public ShortcutDispatcher(CommandRegistry registry)
    {
        _registry = registry;
        registry.Changed += (_, _) => Rebuild();
        Rebuild();
    }

    public bool TryHandle(KeyEventArgs e, IInputElement? focused)
    {
        if (e.Handled) return false;
        var gesture = new KeyGesture(e.Key, e.KeyModifiers);
        if (!_map.TryGetValue(gesture, out var cmd)) return false;
        if (focused is TextBox && !cmd.WorksInTextInput) return false;
        if (!cmd.Command.CanExecute(null)) return false;
        cmd.Command.Execute(null);
        e.Handled = true;
        return true;
    }

    /// <summary>某命令的第一个快捷键, 用于菜单上的提示。</summary>
    public KeyGesture? GestureOf(string id) =>
        _registry.Find(id)?.Gestures.Select(TryParse).FirstOrDefault(g => g is not null);

    private void Rebuild()
    {
        var map = new Dictionary<KeyGesture, AppCommand>();
        foreach (var c in _registry.Commands)
            foreach (var g in c.Gestures)
                if (TryParse(g) is { } kg) map[kg] = c;
        _map = map;
    }

    private static KeyGesture? TryParse(string text)
    {
        try { return KeyGesture.Parse(text); }
        catch (Exception ex) when (ex is ArgumentException or FormatException) { return null; }
    }
}
