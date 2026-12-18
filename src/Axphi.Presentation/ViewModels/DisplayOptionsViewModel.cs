using Axphi.Core.Scene;
using Axphi.Presentation.Audio;
using Axphi.Presentation.Inspector;
using Axphi.Presentation.Preview;

namespace Axphi.Presentation.ViewModels;

/// <summary>
/// 右侧"显示"面板 (同旧版的 Display Controls): 播放速度与保持音高、预览的显示开关、背景暗度、打击音与节拍器。
/// 开关直接绑定 <see cref="Preview"/> 与 <see cref="Playback"/>; 这里只补上可拖动数值框需要的两个数值。
/// 都是视图设置 (工程里的, 或者本机的 note 剔除范围), 不进撤销栈。
/// </summary>
public sealed class DisplayOptionsViewModel
{
    public DisplayOptionsViewModel(PreviewViewModel preview, PlaybackController playback)
    {
        Preview = preview;
        Playback = playback;
        PlaybackSpeed = new ScrubNumber(() => playback.Speed, v => playback.SetSpeedCommand.Execute(v), 0.1, 4, 0.01, "0.00", "x");
        MetronomeVolume = new ScrubNumber(() => playback.MetronomeVolume * 100, v => playback.MetronomeVolume = v / 100, 0, 200, 1, "0", "%");
        BackgroundDim = new ScrubNumber(() => preview.BackgroundDim, v => preview.BackgroundDim = v, 0, 1, 0.01, "0.00");
        var prefs = preview.Timeline.Preferences;
        NoteCullScale = new ScrubNumber(() => prefs.NoteCullScale, v => prefs.NoteCullScale = v,
            SceneMetrics.MinCullScale, SceneMetrics.MaxCullScale, 0.1, "0.0", "x");
        prefs.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Services.UserPreferences.NoteCullScale) or null or "") NoteCullScale.Refresh();
        };
        playback.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PlaybackController.Speed) or null or "") PlaybackSpeed.Refresh();
            if (e.PropertyName is nameof(PlaybackController.MetronomeVolume) or null or "") MetronomeVolume.Refresh();
        };
        preview.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PreviewViewModel.BackgroundDim) or null or "") BackgroundDim.Refresh();
        };
    }

    public PreviewViewModel Preview { get; }

    public PlaybackController Playback { get; }

    /// <summary>播放速度 (0.1x ~ 4x)。</summary>
    public ScrubNumber PlaybackSpeed { get; }

    /// <summary>节拍器音量 (0% ~ 200%)。</summary>
    public ScrubNumber MetronomeVolume { get; }

    /// <summary>背景暗度 (0 ~ 1)。</summary>
    public ScrubNumber BackgroundDim { get; }

    /// <summary>note 剔除范围: 画面的几倍 (本机设置, 所有工程共用; 见 <see cref="Services.UserPreferences.NoteCullScale"/>)。</summary>
    public ScrubNumber NoteCullScale { get; }
}
