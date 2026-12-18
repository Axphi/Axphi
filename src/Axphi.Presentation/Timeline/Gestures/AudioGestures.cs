using Axphi.Core.History;
using Axphi.Core.Timing;
using Axphi.Presentation.Input;

namespace Axphi.Presentation.Timeline.Gestures;

/// <summary>拖动关键帧区域里的音频条: 移动音频 (改偏移), 起点吸附到网格、关键帧、note 等 (同旧版, 按住 Shift)。一步撤销。</summary>
internal sealed class AudioDragGesture : TimelineGesture
{
    private readonly double _startMs;
    private bool _started;
    private Transaction? _tx;

    public AudioDragGesture(TimelineViewModel timeline, double pressX, double pressY)
        : base(timeline, TimelineSurface.Graph, pressX, pressY)
    {
        _startMs = timeline.Audio.OffsetMs;
    }

    public override bool FollowsPointer => _started;

    public override void Move(double x, double y, InputModifiers mods)
    {
        if (!_started)
        {
            if (!PastThresholdX(x)) return;
            _started = true;
            _tx = T.Session.BeginInteractiveEdit("移动音频");
            SnapTargets = T.CollectSnapTargets();
        }
        double start = _startMs + (x - PressX) / T.PxPerMs;
        if (T.Snapper.ShouldSnap(mods) && T.Snapper.TrySnap(start, T.Rulers, T.PxPerMs, out var at, out _, T.Playhead.Ms, targets: SnapTargets))
            start = T.Rulers.ToMs(at);
        T.Audio.SetOffset(Math.Round(start));
    }

    public override void Release(double x, double y, InputModifiers mods)
    {
        if (_started) _tx?.Commit();
    }

    public override void Cancel() => _tx?.Rollback();
}

/// <summary>
/// 轨道头上拖动音频行的偏移 / 音量行的音量 (Shift ×10, Ctrl ×0.1); 没拖动就松开时输入数值。
/// 偏移的修改是一步撤销; 音量不进撤销栈, 取消时恢复。
/// </summary>
internal sealed class AudioScrubGesture : TimelineGesture
{
    private readonly HeaderZone _zone;
    private double _start;
    private bool _started;
    private Transaction? _tx;

    public AudioScrubGesture(TimelineViewModel timeline, HeaderZone zone, double pressX, double pressY)
        : base(timeline, TimelineSurface.Header, pressX, pressY)
    {
        _zone = zone;
    }

    public override bool IsHeaderScrub => true;

    public override void Move(double x, double y, InputModifiers mods)
    {
        var audio = T.Audio;
        if (!_started)
        {
            if (!PastThresholdX(x)) return;
            _started = true;
            _start = _zone == HeaderZone.AudioOffset ? audio.OffsetMs : audio.Volume;
            if (_zone == HeaderZone.AudioOffset) _tx = T.Session.BeginInteractiveEdit("修改音频偏移");
        }
        double f = mods.HasFlag(InputModifiers.Shift) ? 10 : mods.HasFlag(InputModifiers.Ctrl) ? 0.1 : 1;
        double dx = x - PressX;
        if (_zone == HeaderZone.AudioOffset) audio.SetOffset(Math.Round(_start + dx * f, f < 1 ? 1 : 0));
        else audio.SetVolume(_start + dx * 0.005 * f);
    }

    public override void Release(double x, double y, InputModifiers mods)
    {
        if (_started) _tx?.Commit();
        else T.RequestAudioValueEdit(_zone);
    }

    public override void Cancel()
    {
        if (_started && _zone == HeaderZone.AudioVolume) T.Audio.SetVolume(_start);
        _tx?.Rollback();
    }
}
