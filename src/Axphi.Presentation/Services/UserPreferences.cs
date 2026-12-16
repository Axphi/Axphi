using System.Text.Json;
using System.Text.Json.Serialization;
using Axphi.Presentation.Timeline;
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

    /// <summary>
    /// 触摸板习惯: 预览里双指滑动平移 (Ctrl / ⌘ + 滑动、双指捏合缩放), 而不是滚轮缩放。
    /// 没设置过时 macOS 上默认打开, 其他系统默认关闭。双指捏合、横向滑动在各处总是可用, 不受这个开关影响。
    /// </summary>
    public bool TrackpadMode
    {
        get => _data.TrackpadMode ?? OperatingSystem.IsMacOS();
        set
        {
            if (TrackpadMode == value && _data.TrackpadMode is not null) return;
            _data.TrackpadMode = value;
            Save();
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// 界面上坐标的写法: Axphi (中心原点, Y 向上, 逆时针) 或屏幕 / AE (左上角原点, Y 向下, 顺时针)。
    /// 只影响显示和输入的数值, 见 <see cref="Coordinates"/>。
    /// </summary>
    public CoordinateConvention CoordinateConvention
    {
        get => _data.CoordinateConvention;
        set
        {
            if (_data.CoordinateConvention == value || !Enum.IsDefined(value)) return;
            _data.CoordinateConvention = value;
            _coordinates = null;
            Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(Coordinates));
        }
    }

    /// <summary>界面上坐标的单位: 内部单位 (16×9) 或像素 (1920×1080)。</summary>
    public CoordinateUnit CoordinateUnit
    {
        get => _data.CoordinateUnit;
        set
        {
            if (_data.CoordinateUnit == value || !Enum.IsDefined(value)) return;
            _data.CoordinateUnit = value;
            _coordinates = null;
            Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(Coordinates));
        }
    }

    private CoordinateDisplay? _coordinates;

    /// <summary>当前的坐标写法 (显示、输入、拖动数值时的换算)。设置变化时一起通知。</summary>
    public CoordinateDisplay Coordinates => _coordinates ??= new(CoordinateConvention, CoordinateUnit);

    /// <summary>读取设置。文件不存在、读不了或损坏时用默认值 (不阻止启动)。</summary>
    private void Load()
    {
        if (FilePath is null || !File.Exists(FilePath)) return;
        try
        {
            _data = JsonSerializer.Deserialize(File.ReadAllText(FilePath), PreferencesJsonContext.Default.PreferencesDto) ?? new();
            // 不认识的值 (例如文件被手改成数字) 回到默认
            if (!Enum.IsDefined(_data.CoordinateConvention)) _data.CoordinateConvention = default;
            if (!Enum.IsDefined(_data.CoordinateUnit)) _data.CoordinateUnit = default;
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

    /// <summary>null: 没设置过, 按系统取默认值。</summary>
    [JsonPropertyName("trackpadMode")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? TrackpadMode { get; set; }

    [JsonPropertyName("coordinateConvention")]
    public CoordinateConvention CoordinateConvention { get; set; }

    [JsonPropertyName("coordinateUnit")]
    public CoordinateUnit CoordinateUnit { get; set; }
}

/// <remarks>枚举存成名字 ("Screen"、"Pixels"), 方便手改。</remarks>
[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(PreferencesDto))]
internal sealed partial class PreferencesJsonContext : JsonSerializerContext;
