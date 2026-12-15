using CommunityToolkit.Mvvm.ComponentModel;

namespace Axphi.Presentation.Timeline;

/// <summary>时间游标 (当前时间, 毫秒)。时间线、预览、播放共用一个实例。</summary>
public sealed partial class Playhead : ObservableObject
{
    [ObservableProperty]
    private double _ms;
}
