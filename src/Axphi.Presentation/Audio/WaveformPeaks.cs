using Axphi.Core.Audio;

namespace Axphi.Presentation.Audio;

/// <summary>
/// 波形的多级峰值 (各声道合并的最小/最大值)。第 0 级每格 <see cref="BaseBucketFrames"/> 帧, 每上一级格子加倍。
/// 绘制时按每像素的毫秒数选一级, 每个像素只需合并一两个格子, 与缩放无关地保持便宜。
/// </summary>
public sealed class WaveformPeaks
{
    public const int BaseBucketFrames = 32;

    private readonly float[][] _min;
    private readonly float[][] _max;

    private WaveformPeaks(float[][] min, float[][] max, int sampleRate, double durationMs)
    {
        _min = min;
        _max = max;
        SampleRate = sampleRate;
        DurationMs = durationMs;
    }

    public int SampleRate { get; }
    public double DurationMs { get; }
    public int LevelCount => _min.Length;

    public double BucketMs(int level) => BaseBucketFrames * (double)(1L << level) * 1000 / SampleRate;

    public static WaveformPeaks Build(AudioClip clip, CancellationToken ct = default)
    {
        var s = clip.Samples;
        int ch = clip.Channels;
        long frames = clip.FrameCount;
        int count = (int)Math.Max(1, (frames + BaseBucketFrames - 1) / BaseBucketFrames);
        var min = new float[count];
        var max = new float[count];
        for (int b = 0; b < count; b++)
        {
            if ((b & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
            long f0 = (long)b * BaseBucketFrames, f1 = Math.Min(frames, f0 + BaseBucketFrames);
            float lo = 0, hi = 0;
            for (long i = f0 * ch, end = f1 * ch; i < end; i++)
            {
                float v = s[i];
                if (v < lo) lo = v;
                if (v > hi) hi = v;
            }
            min[b] = lo;
            max[b] = hi;
        }

        var mins = new List<float[]> { min };
        var maxs = new List<float[]> { max };
        while (mins[^1].Length > 1)
        {
            ct.ThrowIfCancellationRequested();
            var pm = mins[^1];
            var px = maxs[^1];
            int n = (pm.Length + 1) / 2;
            var nm = new float[n];
            var nx = new float[n];
            for (int i = 0; i < n; i++)
            {
                int a = i * 2, b = Math.Min(a + 1, pm.Length - 1);
                nm[i] = Math.Min(pm[a], pm[b]);
                nx[i] = Math.Max(px[a], px[b]);
            }
            mins.Add(nm);
            maxs.Add(nx);
        }
        return new WaveformPeaks([.. mins], [.. maxs], clip.SampleRate, clip.DurationMs);
    }

    /// <summary>
    /// 取第 i 列 [startMs + i·msPerPx, startMs + (i+1)·msPerPx) 的最小/最大值 (音频时间), 范围外为 0。
    /// </summary>
    public void Sample(double startMs, double msPerPx, Span<float> min, Span<float> max)
    {
        if (min.Length != max.Length) throw new ArgumentException("min 与 max 长度不一致。");
        if (!(msPerPx > 0)) throw new ArgumentOutOfRangeException(nameof(msPerPx));

        int level = 0;
        while (level + 1 < LevelCount && BucketMs(level + 1) <= msPerPx) level++;
        var mn = _min[level];
        var mx = _max[level];
        double bucketMs = BucketMs(level);
        int count = mn.Length;

        for (int i = 0; i < min.Length; i++)
        {
            double a = (startMs + i * msPerPx) / bucketMs, b = (startMs + (i + 1) * msPerPx) / bucketMs;
            long ia = (long)Math.Floor(a), ib = Math.Max((long)Math.Ceiling(b), ia + 1);
            ia = Math.Max(ia, 0);
            ib = Math.Min(ib, count);
            float lo = 0, hi = 0;
            for (long k = ia; k < ib; k++)
            {
                if (mn[k] < lo) lo = mn[k];
                if (mx[k] > hi) hi = mx[k];
            }
            min[i] = lo;
            max[i] = hi;
        }
    }

    /// <summary>
    /// 取第 i 列 [startMs + i·msPerPx, startMs + (i+1)·msPerPx) 的平均响度 (0~1, 音频时间), 范围外为 0:
    /// 每列分成至少 <paramref name="detail"/> 个细格, 取各细格峰值 (正负取大) 的平均。
    /// 压缩得很响的歌峰值几乎处处满幅, 平均值更能看出鼓点、段落的起伏。
    /// </summary>
    public void SampleAverage(double startMs, double msPerPx, Span<float> average, int detail = 8)
    {
        if (!(msPerPx > 0)) throw new ArgumentOutOfRangeException(nameof(msPerPx));
        detail = Math.Max(1, detail);

        int level = 0;
        while (level + 1 < LevelCount && BucketMs(level + 1) * detail <= msPerPx) level++;
        var mn = _min[level];
        var mx = _max[level];
        double bucketMs = BucketMs(level);
        int count = mn.Length;

        for (int i = 0; i < average.Length; i++)
        {
            double a = (startMs + i * msPerPx) / bucketMs, b = (startMs + (i + 1) * msPerPx) / bucketMs;
            long ia = (long)Math.Floor(a), ib = Math.Max((long)Math.Ceiling(b), ia + 1);
            long n = ib - ia; // 范围外的格子算作静音
            ia = Math.Max(ia, 0);
            ib = Math.Min(ib, count);
            double sum = 0;
            for (long k = ia; k < ib; k++) sum += Math.Max(mx[k], -mn[k]);
            average[i] = n > 0 ? (float)Math.Clamp(sum / n, 0, 1) : 0;
        }
    }
}
