using System.Text.Json;
using System.Text.Json.Serialization;
using Axphi.Core.Animation;
using Axphi.Core.Scene;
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

    public const int DefaultLineEditorWheelTicks = 2, MinLineEditorWheelTicks = 1, MaxLineEditorWheelTicks = 256;
    public const double DefaultLineEditorZoomStep = 1.1, MinLineEditorZoomStep = 1.01, MaxLineEditorZoomStep = 2;

    /// <summary>
    /// 判定线编辑区里鼠标滚轮每格拖动时间多少个刻度 (刻度 = 时间线吸附的细分, 同 ← / → 一次移动的量), 默认 2。
    /// 超出范围时夹到 <see cref="MinLineEditorWheelTicks"/>~<see cref="MaxLineEditorWheelTicks"/>。
    /// 触摸板等平滑滚动仍按像素 (见 LineEditorViewModel.SmoothScrollPx), 不受它影响。
    /// <para>以前这里是"每格滚动的像素" (存在 "lineEditorWheelStep" 里)。换了字段名 ("lineEditorWheelTicks"), 旧文件里的像素值不再读取,
    /// 不会被当成刻度数; 升级后回到默认的 2 个刻度。</para>
    /// </summary>
    public int LineEditorWheelTicks
    {
        get => _data.LineEditorWheelTicks;
        set
        {
            value = Math.Clamp(value, MinLineEditorWheelTicks, MaxLineEditorWheelTicks);
            if (_data.LineEditorWheelTicks == value)
            {
                OnPropertyChanged(); // 超出范围被夹住时, 让输入框显示夹住后的值
                return;
            }
            _data.LineEditorWheelTicks = value;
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

    public const int DefaultShiftStepTicks = 16, MinShiftStepTicks = 2, MaxShiftStepTicks = 256;

    /// <summary>
    /// Shift+← / → (Shift+PageUp / PageDown) 一次移动游标的刻度数 (刻度 = 时间线吸附的细分), 默认 16
    /// (1/4 拍细分时正好 4 拍)。夹到 <see cref="MinShiftStepTicks"/>~<see cref="MaxShiftStepTicks"/>。
    /// </summary>
    public int ShiftStepTicks
    {
        get => _data.ShiftStepTicks;
        set
        {
            value = Math.Clamp(value, MinShiftStepTicks, MaxShiftStepTicks);
            if (_data.ShiftStepTicks == value)
            {
                OnPropertyChanged(); // 超出范围被夹住时, 让输入框显示夹住后的值
                return;
            }
            _data.ShiftStepTicks = value;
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

    /// <summary>
    /// 设置父级时: 保持判定线在画面上不动 (同 AE, 默认; 换算位置、缩放、旋转) 或保留数值 (线会跳到新父级坐标里的同一组数值)。
    /// 设置父级时按住 Shift 与这里相反 (同 AE)。
    /// </summary>
    public ParentingBehavior ParentingBehavior
    {
        get => _data.ParentingBehavior;
        set
        {
            if (_data.ParentingBehavior == value || !Enum.IsDefined(value)) return;
            _data.ParentingBehavior = value;
            Save();
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// 预览里 note 的剔除范围: 画面的几倍 (宽、高各乘这个数, 画面居中), 中心在范围外的 note 不计算、不画 (默认 3, 即每边多出一个画面)。
    /// 调大可以在缩小的预览里看到更远的 note, 但 note 多时更慢。夹到 <see cref="SceneMetrics.MinCullScale"/>~<see cref="SceneMetrics.MaxCullScale"/>, 取 1 位小数。
    /// </summary>
    public double NoteCullScale
    {
        get => _data.NoteCullScale;
        set
        {
            value = ClampCullScale(value);
            if (_data.NoteCullScale == value)
            {
                OnPropertyChanged(); // 超出范围被夹住时, 让输入框显示夹住后的值
                return;
            }
            _data.NoteCullScale = value;
            Save();
            OnPropertyChanged();
        }
    }

    private static double ClampCullScale(double value) =>
        ClampOr(value, SceneMetrics.MinCullScale, SceneMetrics.MaxCullScale, SceneMetrics.DefaultCullScale, 1);

    /// <summary>拖动 BPM 关键帧时时间线怎么动 (见 <see cref="Timeline.TempoDragMode"/>)。</summary>
    public TempoDragMode TempoDragMode
    {
        get => _data.TempoDragMode;
        set
        {
            // 实时 A 在设置界面里不可选 (实验功能); 这里不拦, 测试还要用它
            if (_data.TempoDragMode == value || !Enum.IsDefined(value)) return;
            _data.TempoDragMode = value;
            Save();
            OnPropertyChanged();
        }
    }

    /// <summary>拖动多个关键帧 (或 note) 时吸附哪一个: 只吸附抓着的那个 (默认), 或谁离吸附点近就吸谁 (见 <see cref="GroupTimeDrag"/>)。</summary>
    public GroupDragSnap GroupDragSnap
    {
        get => _data.GroupDragSnap;
        set
        {
            if (_data.GroupDragSnap == value || !Enum.IsDefined(value)) return;
            _data.GroupDragSnap = value;
            Save();
            OnPropertyChanged();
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
            if (!Enum.IsDefined(_data.ParentingBehavior)) _data.ParentingBehavior = default;
            if (!Enum.IsDefined(_data.GroupDragSnap)) _data.GroupDragSnap = default;
            // 实时 A 是实验功能, 暂不可选: 以前选过的回到默认 (实时 B)
            if (!Enum.IsDefined(_data.TempoDragMode) || _data.TempoDragMode == TempoDragMode.PointerFollowsKeyframe) _data.TempoDragMode = default;
            _data.LineEditorWheelTicks = Math.Clamp(_data.LineEditorWheelTicks, MinLineEditorWheelTicks, MaxLineEditorWheelTicks);
            _data.LineEditorZoomStep = ClampOr(_data.LineEditorZoomStep, MinLineEditorZoomStep, MaxLineEditorZoomStep, DefaultLineEditorZoomStep, 3);
            _data.ShiftStepTicks = Math.Clamp(_data.ShiftStepTicks, MinShiftStepTicks, MaxShiftStepTicks);
            _data.MathEasingLimitFactor = ClampFactor(_data.MathEasingLimitFactor);
            _data.NoteCullScale = ClampCullScale(_data.NoteCullScale);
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

/// <summary>设置父级时怎么处理判定线的位置、缩放、旋转。</summary>
public enum ParentingBehavior
{
    /// <summary>保持判定线在画面上不动 (同 AE): 换算成新父级坐标里的数值。</summary>
    KeepPlacement,
    /// <summary>保留数值: 数值不变, 按新父级的坐标解释, 线会跳。</summary>
    KeepValues,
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

    /// <summary>鼠标滚轮每格的刻度数。旧版本的 "lineEditorWheelStep" (像素) 不再读取, 见 <see cref="UserPreferences.LineEditorWheelTicks"/>。</summary>
    [JsonPropertyName("lineEditorWheelTicks")]
    public int LineEditorWheelTicks { get; set; } = UserPreferences.DefaultLineEditorWheelTicks;

    [JsonPropertyName("lineEditorZoomStep")]
    public double LineEditorZoomStep { get; set; } = UserPreferences.DefaultLineEditorZoomStep;

    [JsonPropertyName("shiftStepTicks")]
    public int ShiftStepTicks { get; set; } = UserPreferences.DefaultShiftStepTicks;

    [JsonPropertyName("parentingBehavior")]
    public ParentingBehavior ParentingBehavior { get; set; }

    [JsonPropertyName("tempoDragMode")]
    public TempoDragMode TempoDragMode { get; set; }

    [JsonPropertyName("groupDragSnap")]
    public GroupDragSnap GroupDragSnap { get; set; }

    [JsonPropertyName("mathEasingLimitFactor")]
    public double MathEasingLimitFactor { get; set; } = MathEasing.DefaultLimitFactor;

    [JsonPropertyName("noteCullScale")]
    public double NoteCullScale { get; set; } = SceneMetrics.DefaultCullScale;
}

/// <remarks>枚举存成名字 ("Screen"、"Pixels"), 方便手改。</remarks>
[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(PreferencesDto))]
internal sealed partial class PreferencesJsonContext : JsonSerializerContext;
