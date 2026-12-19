namespace Axphi.Core.Audio;

/// <summary>系统提供的稳定输出设备标识，显示名称可以重名。</summary>
public sealed record AudioOutput(string Id, string Name);

public enum HitsoundKind
{
    Tap,
    Drag,
    Flick,
    /// <summary>节拍器 (普通拍)。</summary>
    Metronome,
    /// <summary>节拍器 (小节第一拍, 音高更高)。</summary>
    MetronomeAccent,
}

/// <summary>在音频时间 <see cref="ClipMs"/> 处播放的打击音。</summary>
public readonly record struct HitsoundEvent(double ClipMs, HitsoundKind Kind);

/// <summary>
/// 音频解码与输出 (平台相关, 由各前端实现)。
/// 播放位置是“音频时间”(毫秒, 相对于音频开头); 谱面时间 = 音频时间 + 偏移, 由界面层的播放控制换算。
/// </summary>
public interface IAudioEngine : IDisposable
{
    /// <summary>输出设备是否可用。不可用时播放改用系统时钟, 没有声音。</summary>
    bool IsAvailable { get; }
    AudioOutput? Output => null;

    /// <summary>输出采样率。<see cref="Decode"/> 得到的音频都会重采样到这个采样率。</summary>
    int SampleRate { get; }

    /// <summary>解码 (耗时, 应在后台线程调用)。格式不支持或文件损坏时抛异常。</summary>
    AudioClip Decode(string fileName, byte[] data, CancellationToken ct);

    /// <summary>设置要播放的音频 (null 表示无)。正在播放时会停止。</summary>
    void SetClip(AudioClip? clip);

    /// <summary>从音频时间 <paramref name="clipMs"/> 开始播放, 可以是负数 (先静音一段)。</summary>
    void Play(double clipMs);

    void Pause();

    bool IsPlaying { get; }

    /// <summary>当前正在发声的音频时间 (已扣除输出延迟)。</summary>
    double PositionMs { get; }

    /// <summary>音量 0~1, 立即生效。</summary>
    float Volume { get; set; }

    /// <summary>播放速度, 下次 <see cref="Play"/> 时生效。</summary>
    double Speed { get; set; }

    /// <summary>变速时是否保持音高, 下次 <see cref="Play"/> 时生效。</summary>
    bool PreservePitch { get; set; }

    /// <summary>
    /// 设置打击音 (按 <see cref="HitsoundEvent.ClipMs"/> 升序)。播放经过这些时刻时混入对应的音效, 精确到采样。
    /// 没有音频 (<see cref="SetClip"/> 为 null) 时照样按时间推进并发声。
    /// </summary>
    void SetHitsounds(IReadOnlyList<HitsoundEvent> events);

    /// <summary>打击音音量 0~1, 立即生效。</summary>
    float HitsoundVolume { get; set; }

    /// <summary>节拍器音量 0~2 (1 即 100%), 立即生效; 与打击音音量分开。</summary>
    float MetronomeVolume { get; set; }
}
