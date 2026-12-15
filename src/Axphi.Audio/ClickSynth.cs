namespace Axphi.Audio;

/// <summary>合成节拍器的"嘀"声 (不需要音效文件)。</summary>
public static class ClickSynth
{
    /// <summary>普通拍的频率。</summary>
    public const double NormalHz = 1000;

    /// <summary>小节第一拍 (重音) 的频率。</summary>
    public const double AccentHz = 1500;

    public const double DurationMs = 50;

    /// <summary>
    /// 一段指数衰减的正弦波 (立体声交错采样)。开头 1 毫秒淡入, 结尾淡出到 0, 避免爆音。
    /// </summary>
    public static float[] Generate(int sampleRate, double frequency, double durationMs = DurationMs, float amplitude = 0.6f)
    {
        int frames = Math.Max(1, (int)Math.Round(sampleRate * durationMs / 1000));
        int attack = Math.Max(1, sampleRate / 1000);
        double decay = durationMs / 1000 / 5; // 到结尾衰减到约 e^-5
        var samples = new float[frames * 2];
        for (int i = 0; i < frames; i++)
        {
            double t = (double)i / sampleRate;
            double env = Math.Exp(-t / decay) * Math.Min(1, (double)i / attack) * (1 - (double)i / frames);
            float v = (float)(amplitude * env * Math.Sin(2 * Math.PI * frequency * t));
            samples[i * 2] = samples[i * 2 + 1] = v;
        }
        return samples;
    }
}
