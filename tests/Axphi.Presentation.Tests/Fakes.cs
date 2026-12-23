using Axphi.Core.Audio;
using Axphi.Presentation.Audio;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Preview;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>假的音频引擎: "解码" 时把数据的每个字节当作一个立体声帧; 播放位置由测试设定。</summary>
internal sealed class FakeAudioEngine : IAudioEngine
{
    public AudioOutput? Output { get; set; }
    public bool IsAvailable { get; set; } = true;
    public int SampleRate { get; set; } = 1000;
    public AudioClip? Clip { get; private set; }
    public bool IsPlaying { get; private set; }
    public double? LastPlayMs { get; private set; }
    public int PlayCount { get; private set; }
    public double PositionMs { get; set; }
    public float Volume { get; set; } = 1;
    public double Speed { get; set; } = 1;
    public bool PreservePitch { get; set; } = true;
    public bool FailDecode { get; set; }
    public float HitsoundVolume { get; set; } = 1;
    public float MetronomeVolume { get; set; } = 1;
    public IReadOnlyList<HitsoundEvent> Hitsounds { get; private set; } = [];

    public void SetHitsounds(IReadOnlyList<HitsoundEvent> events) => Hitsounds = events;

    public AudioClip Decode(string fileName, byte[] data, CancellationToken ct)
    {
        if (FailDecode) throw new InvalidDataException("坏文件");
        var samples = new float[data.Length * 2];
        for (int i = 0; i < data.Length; i++) samples[i * 2] = samples[i * 2 + 1] = (data[i] - 128) / 128f;
        return new AudioClip(samples, SampleRate, 2);
    }

    public void SetClip(AudioClip? clip)
    {
        Clip = clip;
        IsPlaying = false;
    }

    public void Play(double clipMs)
    {
        LastPlayMs = clipMs;
        PositionMs = clipMs;
        PlayCount++;
        IsPlaying = true;
    }

    public void Pause() => IsPlaying = false;

    public void Dispose()
    {
    }
}

/// <summary>手动推进的时钟 (1 tick = 1ms)。</summary>
internal sealed class ManualTime : TimeProvider
{
    public long Ms { get; set; }
    public override long TimestampFrequency => 1000;
    public override long GetTimestamp() => Ms;
}

internal static class Fakes
{
    public static TimelineViewModel CreateTimeline(DocumentSession s, IAudioEngine? engine = null, TimeProvider? time = null)
    {
        engine ??= new FakeAudioEngine();
        var playhead = new Playhead();
        var audio = new AudioTrack(s, engine);
        var playback = new PlaybackController(s, playhead, audio, engine, time);
        var grid = new TimeGrid(s, playhead, playback);
        var selection = new Editing.SelectionService(s, new Editing.NoteSelection(s));
        var preferences = new Services.UserPreferences();
        var t = new TimelineViewModel(s, playhead, grid, selection, new RulerService(s, grid, selection, playhead, preferences), audio,
            playback, new FrameCache(s), preferences);
        // 大部分交互测试按"一直吸附"写 (按住 Shift 临时不吸附); 默认关闭 (同旧版: 按住 Shift 才吸附) 的行为见 SnapModifierTests
        t.Snapper.Enabled = true;
        return t;
    }

    /// <summary>时间线的假视图 (没有时创建一个并设给 <see cref="TimelineViewModel.Host"/>)。</summary>
    public static FakeTimelineHost HostOf(TimelineViewModel t)
    {
        if (t.Host is FakeTimelineHost h) return h;
        h = new FakeTimelineHost();
        t.Host = h;
        return h;
    }

    /// <summary>预览 (视口 1600×900: 每单位 96 像素, 世界原点在 (800, 450))。</summary>
    public static PreviewViewModel CreatePreview(DocumentSession s)
    {
        var t = CreateTimeline(s);
        var p = new PreviewViewModel(s, t.Playhead, t.Cache, t.Selection, t, t.Notes);
        p.SetViewport(1600, 900);
        return p;
    }
}
