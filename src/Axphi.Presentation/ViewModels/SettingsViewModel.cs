using Axphi.Core.Animation;
using Axphi.Core.History;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Input;
using Axphi.Presentation.Inspector;
using Axphi.Presentation.Preview;
using Axphi.Presentation.Services;
using Axphi.Presentation.Timeline;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.ViewModels;

/// <summary>
/// 设置对话框 (编辑 → 设置...): 工程设置 (非法模式、缓动方向)、编辑器习惯 (存在本机)、帧缓存、快捷键入口。
/// <para>修改即时生效: 工程设置是对谱面的修改, 每次修改都是一步可撤销的操作 (撤销栈本身就是"取消"),
/// 预览也立刻反映出来, 所以对话框只有"关闭"按钮。</para>
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly Func<Task>? _editKeybindings;
    private readonly CommandRegistry? _registry;

    public SettingsViewModel(DocumentSession session, PreviewViewModel preview, Func<Task>? editKeybindings = null,
        UserPreferences? preferences = null, CommandRegistry? registry = null)
    {
        Session = session;
        _registry = registry;
        // 快捷键改了 (快捷键设置点了确定): 重新检查冲突
        if (registry is not null) registry.Changed += (_, _) => RefreshKeybindingConflicts();
        Preview = preview;
        Preferences = preferences ?? preview.Timeline.Preferences;
        Calibration = new AudioCalibrationViewModel(preview.Timeline.Playback, Preferences);
        Preferences.PropertyChanged += (_, e) => OnPreferenceChanged(e.PropertyName);
        _editKeybindings = editKeybindings;
        // 撤销、重做、换工程后刷新
        session.ChartChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(IsIllegalMode));
            OnPropertyChanged(nameof(ScaleNotice));
            OnPropertyChanged(nameof(HasScaleNotice));
            OnPropertyChanged(nameof(EasingDirection));
            OnPropertyChanged(nameof(SelectedEasingDirection));
        };
        preview.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PreviewViewModel.CacheInfo)) OnPropertyChanged(nameof(CacheInfo));
        };
    }

    public DocumentSession Session { get; }

    // ================= 导航 (同 AE 首选项: 左侧分类, 右侧显示该分类的设置) =================

    public const string PageProject = "project";
    public const string PageEditor = "editor";
    public const string PageCache = "cache";
    public const string PageKeybindings = "keybindings";

    public static IReadOnlyList<SettingsPage> Pages { get; } =
    [
        new(PageProject, "工程", "保存在工程文件里, 修改可以撤销。"),
        new(PageEditor, "编辑器", "使用习惯, 保存在本机, 对所有工程生效。"),
        new(PageCache, "媒体与缓存", "设备延迟补偿与预览帧缓存。"),
        new(PageKeybindings, "快捷键", "所有命令的快捷键都可以自定义。"),
    ];

    private SettingsPage _selectedPage = Pages[0];

    /// <summary>当前显示的分类。对话框关掉再打开会停在上次的分类。</summary>
    public SettingsPage SelectedPage
    {
        get => _selectedPage;
        set
        {
            // 列表取消选中时会写回 null: 保持当前页
            if (value is null || ReferenceEquals(value, _selectedPage)) return;
            Calibration.Stop();
            _selectedPage = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsProjectPage));
            OnPropertyChanged(nameof(IsEditorPage));
            OnPropertyChanged(nameof(IsCachePage));
            OnPropertyChanged(nameof(IsKeybindingsPage));
        }
    }

    public bool IsProjectPage => SelectedPage.Key == PageProject;
    public bool IsEditorPage => SelectedPage.Key == PageEditor;
    public bool IsCachePage => SelectedPage.Key == PageCache;
    public bool IsKeybindingsPage => SelectedPage.Key == PageKeybindings;

    /// <summary>切到指定分类 (按 <see cref="SettingsPage.Key"/>); 不存在的 key 忽略。</summary>
    public void ShowPage(string key)
    {
        if (Pages.FirstOrDefault(p => p.Key == key) is { } page) SelectedPage = page;
    }

    public PreviewViewModel Preview { get; }
    public AudioCalibrationViewModel Calibration { get; }

    // ================= 工程 =================

    /// <summary>非法模式 (工程属性, 可撤销)。</summary>
    public bool IsIllegalMode
    {
        get => Session.Chart.IsIllegalMode;
        set
        {
            var chart = Session.Chart;
            if (chart.IsIllegalMode == value) return;
            Session.Execute(new SetValueCommand<bool>(value ? "开启非法模式" : "关闭非法模式",
                chart, nameof(Chart.IsIllegalMode), v => chart.IsIllegalMode = v, chart.IsIllegalMode, value));
        }
    }

    /// <summary>
    /// 合法模式下有判定线的缩放数据不是 ±100% (例如从非法模式切回来) 时的提示: 数据保留, 按正负号当作 100% / -100%
    /// (同其他非法属性: 关闭非法模式只是不用, 不删数据)。没有这种情况时为 null。
    /// </summary>
    public string? ScaleNotice
    {
        get
        {
            var chart = Session.Chart;
            if (chart.IsIllegalMode) return null;
            int n = chart.Lines.Count(l => !SignScale.IsSignOnly(l.Properties.Scale));
            return n == 0 ? null : $"{n} 条判定线的缩放不只是 ±100%: 合法模式下按正负号当作 100% / -100% (翻转), 数据保留, 打开非法模式即恢复。";
        }
    }

    public bool HasScaleNotice => ScaleNotice is not null;

    public static IReadOnlyList<ChoiceOption<EasingDirection>> EasingDirections { get; } =
    [
        new(Core.Animation.EasingDirection.ToNext, "向后 (缓动作用于到下一个关键帧)"),
        new(Core.Animation.EasingDirection.FromPrevious, "向前 (缓动作用于从上一个关键帧)"),
    ];

    /// <summary>缓动方向 (工程属性, 可撤销; 改变后所有求值缓存失效)。</summary>
    public EasingDirection EasingDirection
    {
        get => Session.Chart.EasingDirection;
        set
        {
            var chart = Session.Chart;
            if (chart.EasingDirection == value) return;
            Session.Execute(new SetValueCommand<EasingDirection>("修改缓动方向",
                chart, nameof(Chart.EasingDirection), v => chart.EasingDirection = v, chart.EasingDirection, value));
        }
    }

    /// <summary>下拉框用的选项 (与 <see cref="EasingDirection"/> 同步)。</summary>
    public ChoiceOption<EasingDirection>? SelectedEasingDirection
    {
        get => EasingDirections.FirstOrDefault(o => o.Value == EasingDirection);
        set
        {
            if (value is not null) EasingDirection = value.Value;
        }
    }

    // ================= 编辑器 (本机) =================

    public UserPreferences Preferences { get; }

    /// <summary>
    /// 本机设置变了: 这里同名的属性 (直接转发的开关、数值) 和 "Selected + 同名" 的下拉选项跟着通知;
    /// 名字对不上的派生属性单独列出。加一项设置时按这个命名就不用改这里。
    /// </summary>
    private void OnPreferenceChanged(string? name)
    {
        if (string.IsNullOrEmpty(name)) return;
        OnPropertyChanged(name);
        OnPropertyChanged("Selected" + name);
        switch (name)
        {
            case nameof(UserPreferences.LineEditorWheelTicks):
                OnPropertyChanged(nameof(LineEditorWheelTicksText));
                break;
            case nameof(UserPreferences.MathEasingLimitFactor):
                OnPropertyChanged(nameof(SelectedMathEasingLimit));
                break;
            case nameof(UserPreferences.Coordinates):
                OnPropertyChanged(nameof(CoordinateExample));
                break;
            case nameof(UserPreferences.RulerRebindMode):
                OnPropertyChanged(nameof(RulerRebindHint));
                break;
        }
    }

    /// <summary>判定线编辑区: 反转滚轮拖动时间的方向 (向下滚 = 往后)。</summary>
    public bool ReverseLineEditorWheel
    {
        get => Preferences.ReverseLineEditorWheel;
        set => Preferences.ReverseLineEditorWheel = value;
    }

    /// <summary>判定线编辑区: 鼠标滚轮每格拖动时间的刻度数 (1~256, 默认 2)。</summary>
    public int LineEditorWheelTicks
    {
        get => Preferences.LineEditorWheelTicks;
        set => Preferences.LineEditorWheelTicks = value;
    }

    /// <summary>每格刻度数下拉框里的选项 (2 的幂; 也可以直接输入 1~256 的任意整数)。</summary>
    public static IReadOnlyList<string> LineEditorWheelTickChoices { get; } = ["1", "2", "4", "8", "16", "32", "64"];

    /// <summary>
    /// 每格刻度数的输入框文本 (可编辑的下拉框): 输入整数即生效 (超出范围夹到 1~256);
    /// 空的或不是整数时 (正在输入) 不改设置, 失去焦点后显示回当前值。
    /// </summary>
    public string LineEditorWheelTicksText
    {
        get => LineEditorWheelTicks.ToString(System.Globalization.CultureInfo.InvariantCulture);
        set
        {
            if (int.TryParse(value?.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int n))
                LineEditorWheelTicks = n;
            else if (double.TryParse(value?.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d)
                     && double.IsFinite(d))
                LineEditorWheelTicks = (int)Math.Clamp(Math.Round(d), int.MinValue, int.MaxValue);
        }
    }

    /// <summary>判定线编辑区: Ctrl / Alt + 滚轮每格缩放的倍数。</summary>
    public double LineEditorZoomStep
    {
        get => Preferences.LineEditorZoomStep;
        set => Preferences.LineEditorZoomStep = value;
    }

    /// <summary>两项滚轮设置恢复默认 (2 个刻度, 1.1 倍)。</summary>
    [RelayCommand]
    private void ResetLineEditorWheel()
    {
        Preferences.LineEditorWheelTicks = UserPreferences.DefaultLineEditorWheelTicks;
        Preferences.LineEditorZoomStep = UserPreferences.DefaultLineEditorZoomStep;
    }

    /// <summary>Shift+← / → (Shift+PageUp / PageDown) 一次移动游标的刻度数 (2~256, 默认 16)。</summary>
    public int ShiftStepTicks
    {
        get => Preferences.ShiftStepTicks;
        set => Preferences.ShiftStepTicks = value;
    }

    /// <summary>触摸板习惯: 预览里双指滑动平移, Ctrl / ⌘ + 滑动或捏合缩放 (macOS 上默认打开)。</summary>
    public bool TrackpadMode
    {
        get => Preferences.TrackpadMode;
        set => Preferences.TrackpadMode = value;
    }

    public static IReadOnlyList<ChoiceOption<CoordinateConvention>> CoordinateConventions { get; } =
    [
        new(CoordinateConvention.Axphi, "Axphi: 原点在画面中心, Y 向上, 逆时针为正"),
        new(CoordinateConvention.Screen, "AE / 屏幕: 原点在左上角, Y 向下, 顺时针为正"),
    ];

    public static IReadOnlyList<ChoiceOption<CoordinateUnit>> CoordinateUnits { get; } =
    [
        new(CoordinateUnit.Units, "单位 (画面 16 × 9)"),
        new(CoordinateUnit.Pixels, "像素 (画面 1920 × 1080, 1 单位 = 120 像素)"),
    ];

    /// <summary>坐标写法 (本机; 只影响界面上显示和输入的数值)。</summary>
    public ChoiceOption<CoordinateConvention>? SelectedCoordinateConvention
    {
        get => CoordinateConventions.FirstOrDefault(o => o.Value == Preferences.CoordinateConvention);
        set
        {
            if (value is not null) Preferences.CoordinateConvention = value.Value;
        }
    }

    /// <summary>坐标单位 (本机)。</summary>
    public ChoiceOption<CoordinateUnit>? SelectedCoordinateUnit
    {
        get => CoordinateUnits.FirstOrDefault(o => o.Value == Preferences.CoordinateUnit);
        set
        {
            if (value is not null) Preferences.CoordinateUnit = value.Value;
        }
    }

    public static IReadOnlyList<ChoiceOption<TempoDragMode>> TempoDragModes { get; } =
    [
        new(TempoDragMode.KeyframeFollowsPointer, "实时 B: 关键帧贴着鼠标"),
        new(TempoDragMode.PointerFollowsKeyframe, "实时 A: 鼠标跟着关键帧 (实验功能, 暂不可选)", Enabled: false),
        new(TempoDragMode.FrozenGrid, "冻结网格, 松开后重新排布"),
    ];

    /// <summary>拖动 BPM 关键帧时时间线怎么动 (本机)。</summary>
    public ChoiceOption<TempoDragMode>? SelectedTempoDragMode
    {
        get => TempoDragModes.FirstOrDefault(o => o.Value == Preferences.TempoDragMode);
        set
        {
            // 不可选的项 (实验功能) 不生效; 界面上它是灰的, 鼠标点不了, 方向键也会跳过它
            if (value is { Enabled: true }) Preferences.TempoDragMode = value.Value;
        }
    }

    public static IReadOnlyList<ChoiceOption<GroupDragSnap>> GroupDragSnaps { get; } =
    [
        new(GroupDragSnap.Grabbed, "只吸附抓着的那个"),
        new(GroupDragSnap.Nearest, "谁离吸附点近就吸谁"),
    ];

    /// <summary>拖动多个关键帧 (或 note) 时吸附哪一个 (本机)。</summary>
    public ChoiceOption<GroupDragSnap>? SelectedGroupDragSnap
    {
        get => GroupDragSnaps.FirstOrDefault(o => o.Value == Preferences.GroupDragSnap);
        set
        {
            if (value is not null) Preferences.GroupDragSnap = value.Value;
        }
    }

    public static IReadOnlyList<ChoiceOption<RulerRebindMode>> RulerRebindModes { get; } =
    [
        new(RulerRebindMode.Ancestors, "只接回原来的上级尺"),
        new(RulerRebindMode.AnyDivided, "也允许其他等分尺接手（默认）"),
        new(RulerRebindMode.RootOnly, "全部回到母尺"),
    ];

    public ChoiceOption<RulerRebindMode>? SelectedRulerRebindMode
    {
        get => RulerRebindModes.First(o => o.Value == Preferences.RulerRebindMode);
        set
        {
            if (value is not null) Preferences.RulerRebindMode = value.Value;
        }
    }

    public string RulerRebindHint => Preferences.RulerRebindMode switch
    {
        RulerRebindMode.Ancestors => "音符和关键帧等优先跟随能精确对齐的上级尺。找不到或有多把同级尺对齐时，按原时刻回到母尺。",
        RulerRebindMode.AnyDivided => "优先跟随原上级尺。回到母尺会离格时，若只有一把其他可见且启用吸附的等分尺精确对齐，就改为跟随它。有多把时回到母尺，时刻不变。",
        _ => "音符和关键帧等按原时刻回到母尺，以后移动其他尺子不会带动它们。离格的位置会显示在问题栏里。",
    };

    public static IReadOnlyList<ChoiceOption<ParentingBehavior>> ParentingBehaviors { get; } =
    [
        new(ParentingBehavior.KeepPlacement, "保持位置不动 (同 AE)"),
        new(ParentingBehavior.KeepValues, "保留数值 (线会跳)"),
    ];

    /// <summary>设置父级时保持位置不动还是保留数值 (本机)。设置父级时按住 Shift 与这里相反。</summary>
    public ChoiceOption<ParentingBehavior>? SelectedParentingBehavior
    {
        get => ParentingBehaviors.FirstOrDefault(o => o.Value == Preferences.ParentingBehavior);
        set
        {
            if (value is not null) Preferences.ParentingBehavior = value.Value;
        }
    }

    /// <summary>当前写法下几个参照点的数值, 例如 "画面中心 (960, 540) · 右上角 (1920, 0) · 逆时针 30° 显示为 -30°"。</summary>
    public string CoordinateExample
    {
        get
        {
            var c = Preferences.Coordinates;
            string P(double x, double y) =>
                $"({TimeFormat.Number(c.ToDisplay(CoordinateKind.Point, 0, x))}, {TimeFormat.Number(c.ToDisplay(CoordinateKind.Point, 1, y))})";
            double w = Core.Scene.SceneMetrics.Width / 2, h = Core.Scene.SceneMetrics.Height / 2;
            string speed = c.Unit == CoordinateUnit.Pixels
                ? $" · 判定线速度 1 显示为 {TimeFormat.Number(c.ToDisplay(CoordinateKind.Speed, 0, 1))} (像素/拍)"
                : "";
            return $"画面中心 {P(0, 0)} · 左上角 {P(-w, h)} · 右下角 {P(w, -h)} · 逆时针转 30° 显示为 {TimeFormat.Number(c.ToDisplay(CoordinateKind.Angle, 0, 30))}°{speed}";
        }
    }

    /// <summary>公式缓动默认截取倍数的选项 (10 的整数次幂)。</summary>
    public static IReadOnlyList<ChoiceOption<double>> MathEasingLimitChoices { get; } =
    [
        new(1e2, "1e2 (100 倍)"),
        new(1e3, "1e3 (1000 倍)"),
        new(1e4, "1e4 (1 万倍, 默认)"),
        new(1e5, "1e5 (10 万倍)"),
        new(1e6, "1e6 (100 万倍, 旧版的固定值)"),
        new(1e8, "1e8 (1 亿倍)"),
        new(1e10, "1e10 (100 亿倍)"),
        new(1e12, "1e12 (1 万亿倍)"),
    ];

    /// <summary>缓动面板: 新输入的公式用的截取倍数 (本机; 已有曲线各自保存自己的倍数, 不受影响)。</summary>
    public ChoiceOption<double>? SelectedMathEasingLimit
    {
        get => MathEasingLimitChoices.FirstOrDefault(o => o.Value == Preferences.MathEasingLimitFactor);
        set
        {
            if (value is not null) Preferences.MathEasingLimitFactor = value.Value;
        }
    }

    // ================= 帧缓存 =================

    public string CacheInfo => Preview.CacheInfo;

    [RelayCommand]
    private void ClearCache() => Preview.ClearCacheCommand.Execute(null);

    // ================= 快捷键 =================

    [RelayCommand]
    private Task EditKeybindings() => _editKeybindings?.Invoke() ?? Task.CompletedTask;

    /// <summary>
    /// 现在生效的快捷键里的冲突 (同一个键分给了几个会同时生效的命令, 按键时只有一个会响应), 每项一行,
    /// 如 "Ctrl+D: 重复图层、重置预览视图"。没有冲突时为空。
    /// </summary>
    public IReadOnlyList<string> KeybindingConflicts => _keybindingConflicts ??= DescribeConflicts(_registry?.FindConflicts() ?? []);

    private IReadOnlyList<string>? _keybindingConflicts;

    public bool HasKeybindingConflicts => KeybindingConflicts.Count > 0;

    /// <summary>冲突警告的标题, 如 "有 2 个快捷键冲突: 按下时只有其中一个命令会响应"。</summary>
    public string KeybindingConflictTitle => HasKeybindingConflicts
        ? $"有 {KeybindingConflicts.Count} 个快捷键冲突: 按下时只有其中一个命令会响应。点 “编辑快捷键…” 修改。"
        : "";

    /// <summary>冲突写成一行一个: "键: 命令、命令"。</summary>
    public static IReadOnlyList<string> DescribeConflicts(IEnumerable<GestureConflict> conflicts) =>
        conflicts.Select(c => $"{GestureText.ToDisplay(c.Gesture)}: {string.Join("、", c.Commands.Select(x => x.DisplayName))}").ToArray();

    private void RefreshKeybindingConflicts()
    {
        _keybindingConflicts = null;
        OnPropertyChanged(nameof(KeybindingConflicts));
        OnPropertyChanged(nameof(HasKeybindingConflicts));
        OnPropertyChanged(nameof(KeybindingConflictTitle));
    }
}

/// <summary>设置对话框左侧导航的一项。</summary>
public sealed record SettingsPage(string Key, string Title, string Description);
