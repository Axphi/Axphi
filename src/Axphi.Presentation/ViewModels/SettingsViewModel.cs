using Axphi.Core.Animation;
using Axphi.Core.History;
using Axphi.Core.Model;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Inspector;
using Axphi.Presentation.Preview;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.ViewModels;

/// <summary>
/// 设置对话框 (编辑 → 设置...): 工程设置 (非法模式、缓动方向)、帧缓存、快捷键入口。
/// <para>修改即时生效: 工程设置是对谱面的修改, 每次修改都是一步可撤销的操作 (撤销栈本身就是"取消"),
/// 预览也立刻反映出来, 所以对话框只有"关闭"按钮。</para>
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly Func<Task>? _editKeybindings;

    public SettingsViewModel(DocumentSession session, PreviewViewModel preview, Func<Task>? editKeybindings = null)
    {
        Session = session;
        Preview = preview;
        _editKeybindings = editKeybindings;
        // 撤销、重做、换工程后刷新
        session.ChartChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(IsIllegalMode));
            OnPropertyChanged(nameof(EasingDirection));
            OnPropertyChanged(nameof(SelectedEasingDirection));
        };
        preview.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PreviewViewModel.CacheInfo)) OnPropertyChanged(nameof(CacheInfo));
        };
    }

    public DocumentSession Session { get; }

    public PreviewViewModel Preview { get; }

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

    // ================= 帧缓存 =================

    public string CacheInfo => Preview.CacheInfo;

    [RelayCommand]
    private void ClearCache() => Preview.ClearCacheCommand.Execute(null);

    // ================= 快捷键 =================

    [RelayCommand]
    private Task EditKeybindings() => _editKeybindings?.Invoke() ?? Task.CompletedTask;
}
