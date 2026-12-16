using System.Text.Json;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Axphi.Presentation.Services;

/// <summary>
/// 本机的使用习惯设置 (与工程无关, 所有工程共用): 存在 %APPDATA%/Axphi/preferences.json, 修改后立即保存。
/// 没有文件路径时只在内存里 (测试、没有注入时的默认值)。
/// </summary>
public sealed class UserPreferences : ObservableObject
{
    private PreferencesDto _data = new();

    /// <param name="path">保存位置; null 表示不读写文件。</param>
    public UserPreferences(string? path = null)
    {
        FilePath = path;
        Load();
    }

    /// <summary>当前用户的设置 (%APPDATA%/Axphi/preferences.json)。</summary>
    public static UserPreferences ForCurrentUser() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Axphi", "preferences.json"));

    public string? FilePath { get; }

    /// <summary>
    /// 判定线编辑区里用滚轮拖动时间时反向: 默认向上滚 = 往后 (同旧版); 打开后向下滚 = 往后。
    /// 只影响不带修饰键的滚轮, 不影响 Ctrl / Alt 缩放和 Shift 横向平移。
    /// </summary>
    public bool ReverseLineEditorWheel
    {
        get => _data.ReverseLineEditorWheel;
        set
        {
            if (_data.ReverseLineEditorWheel == value) return;
            _data.ReverseLineEditorWheel = value;
            Save();
            OnPropertyChanged();
        }
    }

    /// <summary>读取设置。文件不存在、读不了或损坏时用默认值 (不阻止启动)。</summary>
    private void Load()
    {
        if (FilePath is null || !File.Exists(FilePath)) return;
        try
        {
            _data = JsonSerializer.Deserialize(File.ReadAllText(FilePath), PreferencesJsonContext.Default.PreferencesDto) ?? new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _data = new();
        }
    }

    /// <summary>保存设置。写入失败 (只读、被占用) 时返回 false, 设置在本次运行里仍然生效。</summary>
    public bool Save()
    {
        if (FilePath is null) return true;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(_data, PreferencesJsonContext.Default.PreferencesDto));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

internal sealed class PreferencesDto
{
    [JsonPropertyName("reverseLineEditorWheel")]
    public bool ReverseLineEditorWheel { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(PreferencesDto))]
internal sealed partial class PreferencesJsonContext : JsonSerializerContext;
