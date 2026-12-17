using System.Text.Json;
using System.Windows.Input;

namespace Axphi.Presentation.Input;

/// <summary>一个可绑定快捷键的命令。手势是文本形式 (如 "Ctrl+Shift+Z"), 由各 UI 框架解析。</summary>
public sealed class AppCommand(string id, string displayName, ICommand command, IReadOnlyList<string> defaultGestures)
{
    public string Id { get; } = id;
    public string DisplayName { get; } = displayName;
    public ICommand Command { get; } = command;
    public IReadOnlyList<string> DefaultGestures { get; } = defaultGestures;

    /// <summary>当前生效的手势 (默认值或用户自定义)。</summary>
    public IReadOnlyList<string> Gestures { get; internal set; } = defaultGestures;

    /// <summary>在文本框里输入时是否仍然响应 (带 Ctrl 的一般是, 单键的一般不是)。</summary>
    public bool WorksInTextInput { get; set; }

    /// <summary>
    /// 只在这个场合生效 (null 表示任何时候)。同一个手势可以分给场合互斥的几个命令 (见 <see cref="ShortcutContext"/>),
    /// 按键时由当前生效的那个响应, 快捷键设置里也不算冲突。
    /// </summary>
    public ShortcutContext? Context { get; set; }

    /// <summary>现在能否由按键触发: 没有场合限制, 或场合生效中。</summary>
    public bool IsContextActive => Context?.IsActive != false;
}

/// <summary>
/// 快捷键生效的场合, 例如"判定线编辑模式"和"预览模式"。同一 <see cref="Group"/> 里名字不同的场合互斥 (任何时候最多一个生效),
/// 所以分给它们的同一个手势不冲突: 例如 R 在判定线编辑模式里 (时间线上没有选中图层时) 放置 Flick, 其他时候显示旋转属性。
/// <para>场合可以是另一个场合的细分 (<see cref="Parent"/>): 只在上级场合生效时才可能生效, 所以和上级场合互斥的场合也和它互斥。</para>
/// </summary>
public sealed class ShortcutContext(string group, string name, Func<bool> isActive, ShortcutContext? parent = null)
{
    /// <summary>互斥的一组场合 (例如"中间区域": 预览 / 判定线编辑)。</summary>
    public string Group { get; } = group;

    /// <summary>显示给用户的名字 (快捷键设置里显示)。</summary>
    public string Name { get; } = name;

    /// <summary>上级场合 (这个场合是它的细分), 没有时为 null。</summary>
    public ShortcutContext? Parent { get; } = parent;

    public bool IsActive => Parent?.IsActive != false && isActive();

    private IEnumerable<ShortcutContext> SelfAndParents()
    {
        for (var c = this; c is not null; c = c.Parent) yield return c;
    }

    /// <summary>
    /// 两个场合可能同时生效 (分给它们的同一个手势就冲突): 有一个不限场合; 或者它们 (连同各自的上级场合) 之间
    /// 没有同一组里名字不同 (互斥) 的一对。
    /// </summary>
    public static bool CanOverlap(ShortcutContext? a, ShortcutContext? b) =>
        a is null || b is null
        || !a.SelfAndParents().Any(x => b.SelfAndParents().Any(y => x.Group == y.Group && x.Name != y.Name));
}

/// <summary>
/// 快捷键注册表: 所有快捷键都有默认值, 用户的自定义存在 %APPDATA%/Axphi/keybindings.json (命令 Id → 手势列表)。
/// </summary>
public sealed class CommandRegistry
{
    private readonly Dictionary<string, AppCommand> _commands = new();
    private Dictionary<string, string[]> _overrides = new();

    public CommandRegistry(string? overridesPath = null)
    {
        OverridesPath = overridesPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Axphi", "keybindings.json");
        LoadOverrides();
    }

    public string OverridesPath { get; }

    public IReadOnlyCollection<AppCommand> Commands => _commands.Values;

    /// <summary>注册或改变时触发, 界面据此重建快捷键表和菜单上的提示。</summary>
    public event EventHandler? Changed;

    public AppCommand Register(string id, string displayName, ICommand command, params string[] defaultGestures)
    {
        var c = new AppCommand(id, displayName, command, defaultGestures)
        {
            WorksInTextInput = defaultGestures.Any(g => g.Contains("Ctrl+", StringComparison.OrdinalIgnoreCase)),
        };
        if (_overrides.TryGetValue(id, out var o)) c.Gestures = o;
        _commands[id] = c;
        Changed?.Invoke(this, EventArgs.Empty);
        return c;
    }

    public AppCommand? Find(string id) => _commands.GetValueOrDefault(id);

    public void SetGestures(string id, IReadOnlyList<string> gestures)
    {
        if (!_commands.TryGetValue(id, out var c)) return;
        SetGesturesCore(c, gestures);
        SaveOverrides();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>一次改多个命令的手势 (快捷键设置对话框点确定时), 只保存一次、只触发一次 <see cref="Changed"/>。</summary>
    public void SetGestures(IReadOnlyDictionary<string, IReadOnlyList<string>> gesturesById)
    {
        bool any = false;
        foreach (var (id, gestures) in gesturesById)
        {
            if (!_commands.TryGetValue(id, out var c)) continue;
            SetGesturesCore(c, gestures);
            any = true;
        }
        if (!any) return;
        SaveOverrides();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>某个命令恢复默认快捷键。</summary>
    public void ResetGestures(string id)
    {
        if (_commands.TryGetValue(id, out var c)) SetGestures(id, c.DefaultGestures);
    }

    /// <summary>所有命令恢复默认快捷键 (包括尚未注册的命令的自定义)。</summary>
    public void ResetAll()
    {
        _overrides.Clear();
        foreach (var c in _commands.Values) c.Gestures = c.DefaultGestures;
        SaveOverrides();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 被多个命令同时使用的手势 (按 <see cref="GestureText"/> 规范化后比较), 按注册顺序。
    /// 场合互斥的命令 (<see cref="ShortcutContext.CanOverlap"/> 为 false) 共用一个手势不算冲突; 冲突里只列出会同时生效的那些命令。
    /// </summary>
    public IReadOnlyList<GestureConflict> FindConflicts() =>
        _commands.Values
            .SelectMany(c => c.Gestures.Select(GestureText.Normalize).Where(g => g.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(g => (Gesture: g, Command: c)))
            .GroupBy(x => x.Gesture, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.Key, Commands: Overlapping(g.Select(x => x.Command).ToList(), c => c.Context)))
            .Where(g => g.Commands.Count > 1)
            .Select(g => new GestureConflict(g.Key, g.Commands))
            .ToArray();

    /// <summary>和其中别的项场合可能同时生效的那些项 (按原顺序)。</summary>
    public static IReadOnlyList<T> Overlapping<T>(IReadOnlyList<T> items, Func<T, ShortcutContext?> contextOf) =>
        items.Where((a, i) => items.Where((_, j) => j != i).Any(b => ShortcutContext.CanOverlap(contextOf(a), contextOf(b)))).ToArray();

    /// <summary>
    /// 一个手势对应的几个命令里, 这次按键该执行哪个: 场合不生效的跳过; 限定了场合 (且生效) 的优先于不限场合的;
    /// <paramref name="inTextInput"/> (焦点在文本框里) 时跳过 <see cref="AppCommand.WorksInTextInput"/> 为 false 的; 跳过不能执行的。
    /// 没有可执行的返回 null (按键交给别人处理)。
    /// </summary>
    public static AppCommand? Pick(IEnumerable<AppCommand> candidates, bool inTextInput) =>
        candidates
            .Where(c => c.IsContextActive && (!inTextInput || c.WorksInTextInput))
            .OrderBy(c => c.Context is null ? 1 : 0)
            .FirstOrDefault(c => c.Command.CanExecute(null));

    private void SetGesturesCore(AppCommand c, IReadOnlyList<string> gestures)
    {
        c.Gestures = gestures.ToArray();
        if (gestures.SequenceEqual(c.DefaultGestures)) _overrides.Remove(c.Id);
        else _overrides[c.Id] = gestures.ToArray();
    }

    private void LoadOverrides()
    {
        try
        {
            if (File.Exists(OverridesPath))
                _overrides = JsonSerializer.Deserialize(File.ReadAllText(OverridesPath), RegistryJsonContext.Default.DictionaryStringStringArray) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _overrides = new(); // 配置损坏时用默认值, 不阻止启动
        }
    }

    private void SaveOverrides()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(OverridesPath)!);
        File.WriteAllText(OverridesPath, JsonSerializer.Serialize(_overrides, RegistryJsonContext.Default.DictionaryStringStringArray));
    }
}

/// <summary>一个手势被多个命令占用。</summary>
public sealed record GestureConflict(string Gesture, IReadOnlyList<AppCommand> Commands);

[System.Text.Json.Serialization.JsonSourceGenerationOptions(WriteIndented = true)]
[System.Text.Json.Serialization.JsonSerializable(typeof(Dictionary<string, string[]>))]
internal sealed partial class RegistryJsonContext : System.Text.Json.Serialization.JsonSerializerContext;
