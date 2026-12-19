using System.ComponentModel;
using Axphi.Core.Animation;
using Axphi.Presentation.Easings;
using Axphi.Presentation.Timeline;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.Problems;

/// <summary>
/// 主窗口右上角的问题栏: 图标和错误 / 警告的个数, 点开是问题列表 (<see cref="ProblemService.Problems"/>),
/// 点一条跳到出问题的地方 (<see cref="Navigate"/>)。没有问题时显示一个灰色的 ✓。
/// </summary>
public sealed partial class ProblemsViewModel : ObservableObject
{
    private readonly TimelineViewModel _timeline;
    private readonly EasingPanelViewModel? _easing;

    public ProblemsViewModel(ProblemService service, TimelineViewModel timeline, EasingPanelViewModel? easing = null)
    {
        Service = service;
        _timeline = timeline;
        _easing = easing;
        service.PropertyChanged += OnServiceChanged;
    }

    public ProblemService Service { get; }

    public IReadOnlyList<Problem> Problems => Service.Problems;

    public int ErrorCount => Service.ErrorCount;

    public int WarningCount => Service.WarningCount;

    public bool HasErrors => ErrorCount > 0;

    public bool HasWarnings => WarningCount > 0;

    public bool HasProblems => Service.HasProblems;

    /// <summary>没有问题 (显示灰色的 ✓)。</summary>
    public bool IsClean => !HasProblems;

    /// <summary>按钮的悬停提示。</summary>
    public string Summary =>
        !HasProblems ? "没有问题"
        : string.Join(", ", new[] { HasErrors ? $"{ErrorCount} 个错误" : null, HasWarnings ? $"{WarningCount} 个警告" : null }.OfType<string>())
          + " · 点击查看";

    /// <summary>列表的标题。</summary>
    public string Header => HasProblems ? $"问题 ({Problems.Count})" : "问题";

    /// <summary>问题列表是否打开 (视图的弹出框跟着它)。</summary>
    [ObservableProperty] private bool _isOpen;

    private void OnServiceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(ProblemService.Problems) or nameof(ProblemService.ErrorCount) or nameof(ProblemService.WarningCount)
            or nameof(ProblemService.HasProblems)))
            return;
        OnPropertyChanged(nameof(Problems));
        OnPropertyChanged(nameof(ErrorCount));
        OnPropertyChanged(nameof(WarningCount));
        OnPropertyChanged(nameof(HasErrors));
        OnPropertyChanged(nameof(HasWarnings));
        OnPropertyChanged(nameof(HasProblems));
        OnPropertyChanged(nameof(IsClean));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(Header));
    }

    [RelayCommand]
    private void Toggle() => IsOpen = !IsOpen;

    /// <summary>列表里点一条问题 (见 <see cref="NavigateTo"/>)。</summary>
    [RelayCommand]
    private void Navigate(Problem? problem) => NavigateTo(problem);

    /// <summary>
    /// 跳到问题所在的地方, 关闭列表:
    /// <list type="number">
    /// <item>选中所属的 note (note 的属性) 或判定线 (判定线的属性; BPM 不改图层选择);</item>
    /// <item>时间线上展开到能看见属性行, 滚到它 (<see cref="TimelineViewModel.RevealPropertyRow"/>);</item>
    /// <item>有关键帧时只选中这个关键帧, 游标移到它的时刻并滚进可见区域; 属性表达式的问题取消选中关键帧, 游标不动 (错误就是在游标处求出的);</item>
    /// <item>缓动的问题: 把这个关键帧的缓动载入缓动面板 (切到对应的分栏, 面板上显示同样的提示);
    /// 表达式的问题: 打开对应的表达式编辑框。</item>
    /// </list>
    /// 问题指向的东西已经不在谱面里时尽量跳到还在的那一层 (例如关键帧已改动时只跳到属性)。返回是否找到了属性行。
    /// </summary>
    public bool NavigateTo(Problem? problem)
    {
        IsOpen = false;
        if (problem is null) return false;
        var loc = problem.Location;
        var t = _timeline;
        var selection = t.Selection;
        var chart = t.Chart;
        var line = loc.Line is { } l && chart.Lines.Contains(l) ? l : null;
        if (loc.Line is not null && line is null) return false;
        var note = loc.Note is { } n && line is not null && line.IndexOfNote(n) >= 0 ? n : null;
        if (loc.Note is not null && note is null) return false;

        if (note is not null) selection.Notes.Set([note]);
        else
        {
            selection.Notes.Clear();
            if (line is not null) selection.SelectLine(line, toggle: false);
        }

        if (loc.Site is not null) return NavigateToSite(loc, line);
        if (loc.Property is null) return false;
        var row = t.RevealPropertyRow(loc.Property, line, note, loc.PropertyId);
        if (row is null) return false;

        var keyframe = loc.Keyframe is { } k && TimelineViewModel.ContainsKeyframe(loc.Property, k) ? k : null;
        if (keyframe is not null)
        {
            selection.SelectKeyframes([new KeyframeRef(loc.Property, keyframe)]);
            double ms = t.Rulers.ToMs(keyframe.Time);
            if (double.IsFinite(ms)) t.Playhead.Ms = ms;
            else if (loc.TimeMs is { } reachable && double.IsFinite(reachable)) t.Playhead.Ms = reachable;
            t.EnsurePlayheadVisible();
        }
        else
        {
            selection.ClearKeyframes();
        }

        switch (problem.Source)
        {
            case ProblemSource.EasingFormula or ProblemSource.EasingConflict when keyframe is not null:
                _easing?.LoadCurve(keyframe.Easing);
                break;
            case ProblemSource.PropertyExpression:
                t.RequestExpressionEdit(loc.Property);
                break;
            case ProblemSource.KeyframeExpression when keyframe is not null:
                t.RequestKeyframeExpressionEdit(row, keyframe, loc.InSlot);
                break;
        }
        return true;
    }

    /// <summary>
    /// 跳到不是属性的时间位置 (见 <see cref="ProblemLocation.Site"/>; 所属的 note / 判定线已经选中): 拍号点只选中它 (展开音频行);
    /// 游标移到它的时刻并滚进可见区域。
    /// </summary>
    private bool NavigateToSite(ProblemLocation loc, Core.Model.JudgeLine? line)
    {
        var t = _timeline;
        t.Selection.ClearKeyframes();
        if (loc.Site == Core.Model.TimeRefKind.MeterPoint && loc.Time is { } mt)
        {
            if (!t.Meters.Points.Any(p => p.Time == mt)) return false;
            t.ExpandAudio();
            t.SelectOnlyMeter(mt);
        }
        if (loc.Time is not { } time || !t.Rulers.Contains(time.Ruler)) return false;
        double ms = t.Rulers.ToMs(time);
        if (!double.IsFinite(ms)) return false;
        t.Playhead.Ms = ms;
        t.EnsurePlayheadVisible();
        return line is not null || loc.Line is null;
    }
}
