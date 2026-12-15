namespace Axphi.Presentation.Audio;

/// <summary>解码后的音频: 交错排列的 float 采样 (左右左右…)。</summary>
public sealed class AudioClip
{
    public AudioClip(float[] samples, int sampleRate, int channels)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentOutOfRangeException.ThrowIfLessThan(sampleRate, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);
        Samples = samples;
        SampleRate = sampleRate;
        Channels = channels;
    }

    public float[] Samples { get; }
    public int SampleRate { get; }
    public int Channels { get; }

    /// <summary>帧数 (每帧含每个声道各一个采样)。</summary>
    public long FrameCount => Samples.Length / Channels;

    public double DurationMs => FrameCount * 1000.0 / SampleRate;
}
