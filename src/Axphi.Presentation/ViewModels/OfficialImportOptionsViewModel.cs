using System.Globalization;
using Axphi.Core.IO.Official;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.ViewModels;

/// <summary>
/// 导入官谱前的选项: 导入官谱 → 选文件 → 这里 → 导入 (进度条) → 导入结果。
/// 同一次运行里记住上次的选择 (主窗口保留同一个实例)。
/// </summary>
public sealed partial class OfficialImportOptionsViewModel : ObservableObject
{
    /// <summary>默认的位置误差 (屏幕宽 / 高的百分比)。</summary>
    public static double DefaultPositionTolerancePercent => OfficialImportOptions.Default.PositionTolerance * 100;

    /// <summary>默认的角度误差 (度)。</summary>
    public static double DefaultRotationTolerance => OfficialImportOptions.Default.RotationTolerance;

    public const double MinPositionTolerancePercent = 0.01;
    public const double MaxPositionTolerancePercent = 2;
    public const double MinRotationTolerance = 0.001;
    public const double MaxRotationTolerance = 2;

    /// <summary>要导入的文件名 (只用于显示)。</summary>
    [ObservableProperty]
    private string _fileName = string.Empty;

    /// <summary>分析父子关系: 一起运动的判定线挂到"空对象线"下。</summary>
    [ObservableProperty]
    private bool _analyzeParents = true;

    /// <summary>把 1 T 的线性斜坡合并成定格。</summary>
    [ObservableProperty]
    private bool _mergeUnitRamps;

    /// <summary>位置误差 (屏幕宽 / 高的百分比, 各方向分别算)。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PositionToleranceHint))]
    private double _positionTolerancePercent = DefaultPositionTolerancePercent;

    /// <summary>角度误差 (度)。</summary>
    [ObservableProperty]
    private double _rotationTolerance = DefaultRotationTolerance;

    /// <summary>位置误差换算成 1920×1080 下的像素, 便于理解。</summary>
    public string PositionToleranceHint
    {
        get
        {
            double p = ClampPosition(PositionTolerancePercent) / 100;
            return string.Format(CultureInfo.InvariantCulture, "1920×1080 下横向约 {0:0.##} 像素, 纵向约 {1:0.##} 像素", p * 1920, p * 1080);
        }
    }

    [RelayCommand]
    private void ResetTolerances()
    {
        PositionTolerancePercent = DefaultPositionTolerancePercent;
        RotationTolerance = DefaultRotationTolerance;
    }

    /// <summary>按当前选择生成导入选项 (误差夹到合理范围)。</summary>
    public OfficialImportOptions ToOptions() => OfficialImportOptions.Default with
    {
        AnalyzeParents = AnalyzeParents,
        MergeUnitRamps = MergeUnitRamps,
        PositionTolerance = ClampPosition(PositionTolerancePercent) / 100,
        RotationTolerance = ClampRotation(RotationTolerance),
    };

    private static double ClampPosition(double percent) =>
        double.IsFinite(percent) ? Math.Clamp(percent, MinPositionTolerancePercent, MaxPositionTolerancePercent) : DefaultPositionTolerancePercent;

    private static double ClampRotation(double degrees) =>
        double.IsFinite(degrees) ? Math.Clamp(degrees, MinRotationTolerance, MaxRotationTolerance) : DefaultRotationTolerance;
}
