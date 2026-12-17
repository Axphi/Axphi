using System.Text.Json;
using System.Text.Json.Serialization;
using Axphi.Core.Animation;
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

    public const double DefaultLineEditorWheelStep = 24, MinLineEditorWheelStep = 2, MaxLineEditorWheelStep = 240;
    public const double DefaultLineEditorZoomStep = 1.1, MinLineEditorZoomStep = 1.01, MaxLineEditorZoomStep = 2;

    /// <summary>
    /// 判定线编辑区里滚轮每格滚动多少像素 (拖动时间、Shift + 滚轮 / 横向滚动平移都按它), 默认 24 (同旧版: WPF 的一格 120 × 0.2)。
    /// 超出范围时夹到 <see cref="MinLineEditorWheelStep"/>~<see cref="MaxLineEditorWheelStep"/>。
    /// </summary>
    public double LineEditorWheelStep
    {
        get => _data.LineEditorWheelStep;
        set
        {
            value = ClampOr(value, MinLineEditorWheelStep, MaxLineEditorWheelStep, DefaultLineEditorWheelStep, 1);
            if (_data.LineEditorWheelStep == value)
            {
                OnPropertyChanged(); // 超出范围被夹住时, 让输入框显示夹住后的值
                return;
            }
            _data.LineEditorWheelStep = value;
            Save();
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// 判定线编辑区里 Ctrl / Alt + 滚轮每格缩放的倍数 (触摸板捏合按手势本身的比例, 不受影响), 默认 1.1 (同旧版);
    /// 夹到 <see cref="MinLineEditorZoomStep"/>~<see cref="MaxLineEditorZoomStep"/>。
    /// </summary>
    public double LineEditorZoomStep
    {
        get => _data.LineEditorZoomStep;
        set
        {
            value = ClampOr(value, MinLineEditorZoomStep, MaxLineEditorZoomStep, DefaultLineEditorZoomStep, 3);
            if (_data.LineEditorZoomStep == value)
            {
                OnPropertyChanged();
                return;
            }
            _data.LineEditorZoomStep = value;
            Save();
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// 缓动面板"自定义"栏新输入的公式用的截取倍数 (奇点附近 |f| 超过 倍数 × max(1, |f(a)|, |f(b)|) 时截取), 默认 1e4。
    /// 只决定新公式的初始值: 倍数存在每条曲线自己身上 (工程文件里), 改这里不会改变已有的曲线, 分享工程也不受本机设置影响。
    /// 超出范围时夹到 <see cref="MathEasing.MinLimitFactor"/>~<see cref="MathEasing.MaxLimitFactor"/>。
    /// </summary>
    public double MathEasingLimitFactor
    {
        get => _data.MathEasingLimitFactor;
        set
        {
            value = ClampFactor(value);
            if (_data.MathEasingLimitFactor == value)
            {
                OnPropertyChanged();
                return;
            }
            _data.MathEasingLimitFactor = value;
            Save();
            OnPropertyChanged();
        }
    }

    private static double ClampFactor(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, MathEasing.MinLimitFactor, MathEasing.MaxLimitFactor) : MathEasing.DefaultLimitFactor;

    /// <summary>夹到范围内并取 <paramref name="digits"/> 位小数; 不是有限数时用默认值。</summary>
    private static double ClampOr(double value, double min, double max, double fallback, int digits) =>
        double.IsFinite(value) ? Math.Round(Math.Clamp(value, min, max), digits) : fallback;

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
            _data.LineEditorWheelStep = ClampOr(_data.LineEditorWheelStep, MinLineEditorWheelStep, MaxLineEditorWheelStep, DefaultLineEditorWheelStep, 1);
            _data.LineEditorZoomStep = ClampOr(_data.LineEditorZoomStep, MinLineEditorZoomStep, MaxLineEditorZoomStep, DefaultLineEditorZoomStep, 3);
            _data.MathEasingLimitFactor = ClampFactor(_data.MathEasingLimitFactor);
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

    [JsonPropertyName("lineEditorWheelStep")]
    public double LineEditorWheelStep { get; set; } = UserPreferences.DefaultLineEditorWheelStep;

    [JsonPropertyName("lineEditorZoomStep")]
    public double LineEditorZoomStep { get; set; } = UserPreferences.DefaultLineEditorZoomStep;

    [JsonPropertyName("mathEasingLimitFactor")]
    public double MathEasingLimitFactor { get; set; } = MathEasing.DefaultLimitFactor;
}

/// <remarks>枚举存成名字 ("Screen"、"Pixels"), 方便手改。</remarks>
[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(PreferencesDto))]
internal sealed partial class PreferencesJsonContext : JsonSerializerContext;
