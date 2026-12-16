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
/// 打开"自由"后游标按毫秒移动 (只是视觉上的, 方便查看单位之间的画面)。播放时游标连续走 (画面按毫秒渲染, 不会一卡一卡), 暂停时落到最近的单位上。
/// 关键帧、note、图层等物体不受"自由"影响, 松开时总是落在最近的单位上 (见 <see cref="Snapper.Place"/>);
/// 在自由游标处加关键帧也落到最近的单位上。
/// </summary>
public sealed partial class TimelineViewModel
{
    /// <summary>自由游标: 游标按毫秒移动, 可以停在拍尺的最小单位之间 (只影响游标, 不影响物体的位置)。</summary>
    [ObservableProperty] private bool _freePlayhead;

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

    partial void OnFreePlayheadChanged(bool value)
    {
        if (!value && !Playback.IsPlaying) Playhead.Ms = ClampTime(QuantizeTime(Playhead.Ms));
    }

    /// <summary>
    /// 把时刻落到游标能停的位置: 默认取拍尺上最近的最小单位; 自由游标时取整毫秒。
    /// BPM 为 0 的冻结区间里拍子分不出时刻, 也取整毫秒。
    /// </summary>
    public double QuantizeTime(double ms) => Snapper.PlaceMs(ms, Rulers, FreePlayhead);

    /// <summary>游标处的时刻 (加关键帧用): 游标在最小单位上时精确地取那个拍; 否则吸附到半像素内的刻度。</summary>
    public TimeRef PlayheadTimeRef()
    {
        if (!FreePlayhead)
        {
            double beat = Rulers.ToLocal(RulerId.Beat, Playhead.Ms);
            int units = UnitsPerBeat;
            double k = Math.Round(beat * units);
            var t = TimeRef.Beat(Snapper.Normalize(k / units));
            if (Math.Abs(Rulers.ToMs(t) - Playhead.Ms) < 0.01) return t;
        }
        return Snapper.Snap(Playhead.Ms, Rulers, PxPerMs, thresholdPx: 0.5);
    }

    /// <summary>
    /// 播放时跟着游标滚动 (正在拖动时不滚, 免得画面跳走)。
    /// 翻页: 只有上一刻游标在 (当前视图的) 可见范围里才翻, 用户缩放 / 滚动把游标移出视图后就不再跟随, 直到游标自己走回视图里。
    /// </summary>
    private void FollowPlayhead()
    {
        double prev = _lastFollowMs, now = Playhead.Ms;
        _lastFollowMs = now;
        if (IsInteracting) return;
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
