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

    /// <summary>被多个命令同时使用的手势 (按 <see cref="GestureText"/> 规范化后比较), 按注册顺序。</summary>
    public IReadOnlyList<GestureConflict> FindConflicts() =>
        _commands.Values
            .SelectMany(c => c.Gestures.Select(GestureText.Normalize).Where(g => g.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(g => (Gesture: g, Command: c)))
            .GroupBy(x => x.Gesture, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => new GestureConflict(g.Key, g.Select(x => x.Command).ToArray()))
            .ToArray();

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
