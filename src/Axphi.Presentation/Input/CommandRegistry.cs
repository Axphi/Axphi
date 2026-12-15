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
    public bool WorksInTextInput { get; init; }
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
        c.Gestures = gestures;
        if (gestures.SequenceEqual(c.DefaultGestures)) _overrides.Remove(id);
        else _overrides[id] = gestures.ToArray();
        SaveOverrides();
        Changed?.Invoke(this, EventArgs.Empty);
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

[System.Text.Json.Serialization.JsonSourceGenerationOptions(WriteIndented = true)]
[System.Text.Json.Serialization.JsonSerializable(typeof(Dictionary<string, string[]>))]
internal sealed partial class RegistryJsonContext : System.Text.Json.Serialization.JsonSerializerContext;
