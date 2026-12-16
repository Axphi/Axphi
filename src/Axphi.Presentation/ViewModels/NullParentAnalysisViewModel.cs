using System.Collections.ObjectModel;
using System.Globalization;
using Axphi.Core.Editing;
using Axphi.Presentation.Timeline;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.ViewModels;

/// <summary>"分析父子关系"里允许的画面误差 (导入官谱的容差的倍数)。</summary>
public sealed record NullParentToleranceOption(string Name, double Scale);

/// <summary>
/// "分析父子关系"对话框: 列出一起运动的线组 (候选), 用户勾选后应用。
/// 一条线只能有一个父级, 所以勾选一个候选时, 涉及同一条线的其他候选自动取消勾选。
/// 可以换一个允许误差重新分析 (导入的关键帧各自带着拟合误差, 严格时有些组省不下关键帧)。
/// </summary>
public sealed partial class NullParentAnalysisViewModel : ObservableObject
{
    private readonly Func<double, Task<IReadOnlyList<NullParentCandidate>?>>? _reanalyze;
    private bool _updating;

    /// <param name="candidates">分析结果。</param>
    /// <param name="reanalyze">按允许误差的倍数重新分析 (返回 null 表示取消); 为 null 时不能重新分析。</param>
    /// <param name="toleranceScale">得到 <paramref name="candidates"/> 时用的倍数。</param>
    public NullParentAnalysisViewModel(IReadOnlyList<NullParentCandidate> candidates,
        Func<double, Task<IReadOnlyList<NullParentCandidate>?>>? reanalyze = null, double toleranceScale = 1)
    {
        _reanalyze = reanalyze;
        _selectedTolerance = ToleranceOptions.FirstOrDefault(o => o.Scale == toleranceScale) ?? ToleranceOptions[0];
        _analyzedScale = toleranceScale;
        SetCandidates(candidates);
    }

    public static IReadOnlyList<NullParentToleranceOption> ToleranceOptions { get; } =
    [
        new("与导入相同 (位置 0.002 屏, 角度 0.05°)", 1),
        new("2 倍", 2),
        new("4 倍", 4),
    ];

    public ObservableCollection<NullParentCandidateItem> Items { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReanalyzeCommand))]
    private NullParentToleranceOption _selectedTolerance;

    private double _analyzedScale;

    public bool HasItems => Items.Count > 0;

    public bool IsEmpty => Items.Count == 0;

    public bool CanReanalyze => _reanalyze is not null;

    /// <summary>勾选的候选 (互不冲突)。</summary>
    public IReadOnlyList<NullParentCandidate> SelectedCandidates => Items.Where(i => i.IsChecked).Select(i => i.Candidate).ToList();

    public bool CanApply => Items.Any(i => i.IsChecked);

    public string Summary
    {
        get
        {
            if (Items.Count == 0) return "没有找到一起运动的判定线。可以放宽允许误差后重新分析。";
            var chosen = Items.Where(i => i.IsChecked).ToList();
            int saved = chosen.Sum(i => i.Candidate.SavedKeyframes);
            return $"共 {Items.Count} 组, 已选 {chosen.Count} 组, 预计省下 {saved} 个关键帧 (将新建 {chosen.Count} 条空对象线)";
        }
    }

    /// <summary>允许误差不是 1 倍时的提醒。</summary>
    public string ToleranceHint => _analyzedScale > 1
        ? $"当前结果按 {_analyzedScale.ToString(CultureInfo.InvariantCulture)} 倍误差分析: 应用后画面最多偏差 {(0.002 * _analyzedScale).ToString(CultureInfo.InvariantCulture)} 屏、{(0.05 * _analyzedScale).ToString(CultureInfo.InvariantCulture)}°。"
        : "应用后画面在导入官谱的容差内保持不变。";

    [RelayCommand(CanExecute = nameof(CanReanalyze))]
    private async Task Reanalyze()
    {
        if (_reanalyze is null) return;
        double scale = SelectedTolerance.Scale;
        var result = await _reanalyze(scale);
        if (result is null) return;
        _analyzedScale = scale;
        SetCandidates(result);
        OnPropertyChanged(nameof(ToleranceHint));
    }

    [RelayCommand]
    private void SelectBest()
    {
        _updating = true;
        foreach (var i in Items) i.IsChecked = false;
        foreach (var i in Items.OrderByDescending(i => i.Candidate.SavedKeyframes))
            if (!Items.Any(o => o.IsChecked && o.Candidate.ConflictsWith(i.Candidate))) i.IsChecked = true;
        _updating = false;
        RefreshSummary();
    }

    [RelayCommand]
    private void SelectNone()
    {
        _updating = true;
        foreach (var i in Items) i.IsChecked = false;
        _updating = false;
        RefreshSummary();
    }

    private void SetCandidates(IReadOnlyList<NullParentCandidate> candidates)
    {
        foreach (var i in Items) i.PropertyChanged -= OnItemChanged;
        Items.Clear();
        foreach (var c in candidates)
        {
            var item = new NullParentCandidateItem(c) { Index = Items.Count + 1 };
            item.PropertyChanged += OnItemChanged;
            Items.Add(item);
        }
        foreach (var i in Items)
            i.ConflictText = Items.Where(o => o.Candidate.ConflictsWith(i.Candidate)).Select(o => o.Index).ToList() is { Count: > 0 } others
                ? "与 " + string.Join("、", others.Select(n => $"#{n}")) + " 涉及同一条线, 只能选一个"
                : string.Empty;
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(IsEmpty));
        SelectBest();
    }

    private void OnItemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(NullParentCandidateItem.IsChecked) || _updating || sender is not NullParentCandidateItem item) return;
        if (item.IsChecked)
        {
            _updating = true;
            foreach (var o in Items)
                if (o.IsChecked && o.Candidate.ConflictsWith(item.Candidate)) o.IsChecked = false;
            _updating = false;
        }
        RefreshSummary();
    }

    private void RefreshSummary()
    {
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(CanApply));
    }
}

/// <summary>候选列表的一行。</summary>
public sealed partial class NullParentCandidateItem(NullParentCandidate candidate) : ObservableObject
{
    public NullParentCandidate Candidate { get; } = candidate;

    /// <summary>行号 (从 1 开始)。</summary>
    public int Index { get; init; }

    public string IndexText => $"#{Index}";

    [ObservableProperty]
    private bool _isChecked;

    /// <summary>与哪些候选冲突 (空字符串表示没有)。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConflict))]
    private string _conflictText = string.Empty;

    public bool HasConflict => ConflictText.Length > 0;

    public string KindText => Candidate.Kind == RigidGroupKind.Translation ? "平移" : "旋转";

    public string LinesText => string.Join("、", Candidate.LineNames.Select((n, i) => n.Length > 0 ? n : $"(未命名 {i + 1})"));

    public string WindowText =>
        $"第 {TimeFormat.Beat(Candidate.StartBeat)} – {TimeFormat.Beat(Candidate.EndBeat)} 拍 ({TimeFormat.Clock(Candidate.StartMs)} – {TimeFormat.Clock(Candidate.EndMs)})";

    public string DetailText
    {
        get
        {
            var c = Candidate;
            string center = $"({TimeFormat.Number(Math.Round(c.Center.X, 3))}, {TimeFormat.Number(Math.Round(c.Center.Y, 3))})";
            return c.Kind == RigidGroupKind.Translation
                ? $"一起平移 {TimeFormat.Number(Math.Round(c.TranslationDistance, 2))}, 空对象线从组的中心 {center} 出发"
                : $"一起转过 {TimeFormat.Number(Math.Round(c.RotationDegrees, 1))}°, 旋转中心 {center}{(c.FixedCenter ? "" : " (中心也在移动)")}";
        }
    }

    public string KeyframesText => $"{Candidate.KeyframesBefore} → {Candidate.KeyframesAfter}";

    public string SavedText => $"省 {Candidate.SavedKeyframes}";
}
