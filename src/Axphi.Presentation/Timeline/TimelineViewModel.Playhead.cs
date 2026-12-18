using Axphi.Core.Timing;
using Axphi.Presentation.Inspector;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Axphi.Presentation.Timeline;

/// <summary>播放时时间轴怎么跟着游标滚动 (同 FL Studio 的自动滚动开关)。</summary>
public enum PlaybackFollowMode
{
    /// <summary>游标走出视图时翻页。</summary>
    Page,
    /// <summary>游标固定在视图左侧三分之一处, 内容平滑滚动。</summary>
    Smooth,
    /// <summary>不滚动。</summary>
    Off,
}

/// <summary>
/// 游标的离散化 (同 AE 的帧): 游标依附在拍尺上, 默认只能停在最小单位 (1/128 小节, 见 <see cref="UnitsPerBeat"/>) 上;
/// 打开"自由" (<see cref="TimeGrid.FreePlayhead"/>) 后游标按毫秒移动 (只是视觉上的, 方便查看单位之间的画面)。
/// 播放时游标连续走 (画面按毫秒渲染, 不会一卡一卡), 暂停时落到最近的单位上 (见 <see cref="TimeGrid.QuantizeTime"/>)。
/// 关键帧、note、图层等物体不受"自由"影响, 松开时总是落在最近的单位上 (见 <see cref="Snapper.Place"/>);
/// 在自由游标处加关键帧也落到最近的单位上 (见 <see cref="TimeGrid.PlayheadTimeRef"/>)。
/// </summary>
public sealed partial class TimelineViewModel
{
    [ObservableProperty] private PlaybackFollowMode _followMode = PlaybackFollowMode.Page;

    public static IReadOnlyList<ChoiceOption<PlaybackFollowMode>> FollowModes { get; } =
    [
        new(PlaybackFollowMode.Page, "翻页"),
        new(PlaybackFollowMode.Smooth, "平滑"),
        new(PlaybackFollowMode.Off, "关闭"),
    ];

    /// <summary>下拉框用的选项 (与 <see cref="FollowMode"/> 同步)。</summary>
    public ChoiceOption<PlaybackFollowMode>? SelectedFollowMode
    {
        get => FollowModes.FirstOrDefault(o => o.Value == FollowMode);
        set
        {
            if (value is not null) FollowMode = value.Value;
        }
    }

    partial void OnFollowModeChanged(PlaybackFollowMode value) => OnPropertyChanged(nameof(SelectedFollowMode));

    /// <summary>
    /// 按住 Shift 拖动游标时的落点: 阈值 (<see cref="Snapper.DefaultThresholdPx"/>) 内有吸附目标 (所有关键帧 —— 包括折叠着看不见的、note、
    /// 图层入点/出点、拍号点、工作区两端、合成结尾, 见 <see cref="CollectSnapTargets"/>) 时停在离指针最近的那个上 (精确地停在它的时刻, 不再取到最小单位, 否则不在单位上的关键帧吸不上);
    /// 否则吸到最近的网格线 (不限距离)。
    /// </summary>
    private double SnapPlayhead(double ms)
    {
        double best = Snapper.DefaultThresholdPx / PxPerMs, target = double.NaN;
        foreach (var t in _snapTargets ??= CollectSnapTargets())
        {
            double tm = Rulers.ToMs(t), d = Math.Abs(tm - ms);
            if (double.IsFinite(tm) && d <= best)
            {
                best = d;
                target = tm;
            }
        }
        if (double.IsFinite(target)) return target;
        return Grid.QuantizeTime(Rulers.ToMs(Snapper.Snap(ms, Rulers, PxPerMs, thresholdPx: 1e9)));
    }

    /// <summary>
    /// 播放时跟着游标滚动 (正在拖动时不滚, 免得画面跳走; 与时间无关的纵向拖动除外, 见 <see cref="InteractionIgnoresTime"/>)。
    /// 翻页: 只有上一刻游标在 (当前视图的) 可见范围里才翻, 用户缩放 / 滚动把游标移出视图后就不再跟随, 直到游标自己走回视图里。
    /// </summary>
    private void FollowPlayhead()
    {
        double prev = _lastFollowMs, now = Playhead.Ms;
        _lastFollowMs = now;
        if (IsInteracting && !InteractionIgnoresTime) return;
        switch (FollowMode)
        {
            case PlaybackFollowMode.Page:
                if (IsVisibleX(MsToX(now)) || !IsVisibleX(MsToX(prev))) return;
                ScrollTo(ms: now - ViewportWidth * 0.02 / PxPerMs);
                break;
            case PlaybackFollowMode.Smooth:
                ScrollTo(ms: now - ViewportWidth / 3 / PxPerMs);
                break;
        }
    }
}
