using System.Numerics;
using Axphi.Core.IO;

namespace Axphi.Presentation.Audio;

/// <summary>BPM 分析建议里的一段恒定 BPM: 从第 <see cref="StartBeat"/> 拍 (相对第一拍, 第一拍是 0) 开始。</summary>
public readonly record struct TempoSegmentProposal(double StartBeat, double Bpm);

/// <summary>
/// 一种 BPM 建议: 一段或几段恒定 BPM, 和第一拍在音频里的时刻 (毫秒, 相对音频开头)。
/// 第一段之前按第一段的 BPM 往前延伸, 最后一段一直延续到结尾。
/// </summary>
public sealed record BpmProposal(IReadOnlyList<TempoSegmentProposal> Segments, double FirstBeatMs)
{
    /// <summary>说明 (例如 "一半"、"忽略变速"); 主建议为空。</summary>
    public string Note { get; init; } = string.Empty;

    /// <summary>开头的 BPM。</summary>
    public double Bpm => Segments[0].Bpm;

    public bool IsConstant => Segments.Count == 1;

    /// <summary>BPM 变化几次。</summary>
    public int ChangeCount => Segments.Count - 1;

    public double MinBpm => Segments.Min(s => s.Bpm);
    public double MaxBpm => Segments.Max(s => s.Bpm);

    /// <summary>BPM 乘以 <paramref name="factor"/> (一半 / 两倍): 拍子数跟着变, 节拍网格的时刻不变 (一半时是隔一拍取一拍)。</summary>
    public BpmProposal Scaled(double factor, string note) =>
        new(Segments.Select(s => new TempoSegmentProposal(s.StartBeat * factor, s.Bpm * factor)).ToList(), FirstBeatMs) { Note = note };

    /// <summary>第 <paramref name="beat"/> 拍 (相对第一拍, 可以是负数或小数) 在音频里的时刻 (毫秒)。</summary>
    public double BeatToMs(double beat)
    {
        if (beat <= 0) return FirstBeatMs + beat * 60000 / Segments[0].Bpm;
        double ms = FirstBeatMs;
        for (int i = 0; i < Segments.Count; i++)
        {
            double from = i == 0 ? 0 : Segments[i].StartBeat;
            double end = i + 1 < Segments.Count ? Segments[i + 1].StartBeat : double.PositiveInfinity;
            double to = Math.Min(beat, end);
            if (to > from) ms += (to - from) * 60000 / Segments[i].Bpm;
            if (beat <= end) break;
        }
        return ms;
    }
}

/// <summary>BPM 分析的结果: 主建议 + 其他可能 (一半、两倍、忽略变速), 可信度。</summary>
public sealed class BpmAnalysisResult
{
    public required BpmProposal Primary { get; init; }

    public IReadOnlyList<BpmProposal> Alternatives { get; init; } = [];

    /// <summary>可信度 0~1: 节拍上有明显起音的比例与节奏周期性的综合。</summary>
    public double Confidence { get; init; }

    /// <summary>检测到的拍数。</summary>
    public int BeatCount { get; init; }

    /// <summary>检测到的节拍 (音频毫秒), 测试和调试用。</summary>
    public IReadOnlyList<double> Beats { get; init; } = [];
}

/// <summary>
/// 从音频估计 BPM 和第一拍 (纯计算, 不涉及界面):
/// <list type="number">
/// <item>起音强度包络: 短时傅里叶变换 (约 46ms 窗, 5.8ms 步长) 的对数频带能量的正向变化 (spectral flux)。</item>
/// <item>整体速度: 包络的自相关, 在 45~320 BPM 里找峰, 按 "节奏游戏常见速度" 的先验 (以 140 BPM 为中心) 加权。</item>
/// <item>局部速度: 8 秒窗的自相关 (限定在整体速度附近, 不跳八度), 得到随时间变化的拍长。</item>
/// <item>节拍跟踪: 动态规划 (Ellis 2007), 节拍落在起音强的地方, 相邻节拍间隔接近局部拍长。</item>
/// <item>细调: 按 1ms 精度的能量上升函数, 先整体平移, 再逐拍微调到真正的起音处。</item>
/// <item>恒定速度: 对节拍做稳健的直线拟合 (容许漏拍), 残差小就是一个 BPM (尽量取整数); 否则按容差把节拍切成几段恒定 BPM。</item>
/// </list>
/// </summary>
public static class BpmAnalyzer
{
    /// <summary>少于这么多秒的音频不分析。</summary>
    public const double MinSeconds = 4;

    /// <summary>分段时每拍允许偏离的毫秒数。</summary>
    public const double SegmentToleranceMs = 20;

    private const double MinBpm = 45, MaxBpm = 320;
    private const double PriorCenterBpm = 140, PriorOctaves = 0.9;
    private const double Tightness = 100;

    /// <summary>分析解码后的音频 (交错的多声道采样)。没有可用的节拍时返回 null。</summary>
    public static BpmAnalysisResult? Analyze(AudioClip clip, IProgress<ImportProgress>? progress = null, CancellationToken ct = default)
    {
        int ch = clip.Channels;
        var mono = new float[clip.FrameCount];
        var s = clip.Samples;
        for (long i = 0; i < mono.Length; i++)
        {
            float sum = 0;
            for (int c = 0; c < ch; c++) sum += s[i * ch + c];
            mono[i] = sum / ch;
        }
        return Analyze(mono, clip.SampleRate, progress, ct);
    }

    /// <summary>分析单声道采样。没有可用的节拍时返回 null。</summary>
    public static BpmAnalysisResult? Analyze(float[] mono, int sampleRate, IProgress<ImportProgress>? progress = null, CancellationToken ct = default)
    {
        int dec = Math.Max(1, (int)Math.Round(sampleRate / 22050.0));
        double sr = (double)sampleRate / dec;
        var x = Decimate(mono, dec);
        if (x.Length < sr * MinSeconds) return null;

        progress?.Report(new("计算起音强度", 0));
        var onset = OnsetEnvelope(x, sr, out double fr, progress, ct);
        if (onset is null) return null;
        var fine = FineOnset(x, sr);
        ct.ThrowIfCancellationRequested();

        // ---- 整体速度 ----
        progress?.Report(new("估计速度", 0.55));
        int minLag = (int)Math.Floor(fr * 60 / MaxBpm), maxLag = (int)Math.Ceiling(fr * 60 / MinBpm);
        if (maxLag * 2 >= onset.Length) return null;
        var acf = Autocorrelation(onset, 0, maxLag + 1);
        double r0 = acf[0];
        if (!(r0 > 0)) return null;
        var peaks = new List<(double Lag, double Strength)>();
        for (int l = Math.Max(1, minLag); l < maxLag; l++)
            if (acf[l] > acf[l - 1] && acf[l] >= acf[l + 1] && acf[l] > 0)
            {
                var (lag, v) = Parabolic(acf, l);
                peaks.Add((lag, v / r0));
            }
        if (peaks.Count == 0) return null;
        var main = peaks.MaxBy(p => p.Strength * Prior(60 * fr / p.Lag));
        double lag0 = main.Lag;
        double acfStrength = Math.Clamp(main.Strength, 0, 1);

        // ---- 局部速度 + 节拍跟踪 ----
        progress?.Report(new("跟踪节拍", 0.65));
        var tau = LocalPeriods(onset, fr, lag0, ct);
        var beatFrames = TrackBeats(onset, tau, ct);
        if (beatFrames.Count < 4) return null;

        // ---- 细调到 1ms ----
        progress?.Report(new("细调节拍", 0.85));
        var beats = beatFrames.Select(b => b / fr * 1000).ToArray();
        double shift = BestShift(fine, beats, 60);
        var refined = new double[beats.Length];
        int hits = 0;
        double thr = FineThreshold(fine, beats, shift);
        for (int i = 0; i < beats.Length; i++)
        {
            double g = beats[i] + shift;
            var (t, v) = LocalPeak(fine, g, 15);
            if (v >= thr)
            {
                refined[i] = t;
                hits++;
            }
            else refined[i] = g;
        }
        double hitRate = (double)hits / beats.Length;
        ct.ThrowIfCancellationRequested();

        // ---- 恒定 / 变速 ----
        progress?.Report(new("拟合 BPM", 0.95));
        double period0 = Median(Diffs(refined));
        var constant = FitConstant(refined, period0, fine);
        BpmProposal primary;
        var alternatives = new List<BpmProposal>();
        if (constant.IsConstant)
        {
            primary = constant.Proposal;
            AddOctaves(primary, alternatives, fine);
        }
        else
        {
            primary = Segment(refined);
            if (primary.IsConstant) AddOctaves(primary, alternatives, fine);
            else
            {
                AddOctaves(primary, alternatives, fine);
                alternatives.Add(constant.Proposal with { Note = "忽略变速" });
            }
        }

        double confidence = Math.Clamp(0.6 * hitRate + 0.4 * Math.Clamp(acfStrength / 0.5, 0, 1), 0, 1);
        progress?.Report(new("完成", 1));
        return new BpmAnalysisResult
        {
            Primary = primary,
            Alternatives = alternatives,
            Confidence = confidence,
            BeatCount = refined.Length,
            Beats = refined,
        };
    }

    // ================= 起音强度 =================

    private static float[] Decimate(float[] x, int d)
    {
        if (d == 1) return x;
        var y = new float[x.Length / d];
        for (int i = 0; i < y.Length; i++)
        {
            float s = 0;
            for (int j = 0; j < d; j++) s += x[i * d + j];
            y[i] = s / d;
        }
        return y;
    }

    /// <summary>对数频带能量的正向变化 (减去 1 秒滑动平均, 除以标准差)。帧 t 的中心在 t × 步长 处。全静音时返回 null。</summary>
    private static double[]? OnsetEnvelope(float[] x, double sr, out double frameRate, IProgress<ImportProgress>? progress, CancellationToken ct)
    {
        int hop = Math.Max(16, (int)Math.Round(sr / 172.0));
        int n = (int)BitOperations.RoundUpToPowerOf2((uint)(hop * 8));
        frameRate = sr / hop;
        int frames = x.Length / hop;
        const int bands = 40;
        double fLo = 30, fHi = Math.Min(11000, sr / 2 * 0.95);
        var bandOf = new int[n / 2 + 1];
        for (int k = 0; k <= n / 2; k++)
        {
            double f = k * sr / n;
            bandOf[k] = f < fLo || f > fHi ? -1 : Math.Min(bands - 1, (int)(Math.Log(f / fLo) / Math.Log(fHi / fLo) * bands));
        }
        var window = new double[n];
        for (int i = 0; i < n; i++) window[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / n);

        var energy = new float[frames * bands];
        var re = new double[n];
        var im = new double[n];
        var fft = new Fft(n);
        double max = 0;
        // 两帧拼成一次复数 FFT (实部一帧、虚部一帧), 再按共轭对称拆开
        for (int t = 0; t < frames; t += 2)
        {
            if ((t & 1022) == 0)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(new("计算起音强度", 0.5 * t / frames));
            }
            int startA = t * hop - n / 2, startB = startA + hop;
            bool hasB = t + 1 < frames;
            for (int i = 0; i < n; i++)
            {
                int ja = startA + i, jb = startB + i;
                re[i] = ja >= 0 && ja < x.Length ? x[ja] * window[i] : 0;
                im[i] = hasB && jb >= 0 && jb < x.Length ? x[jb] * window[i] : 0;
            }
            fft.Transform(re, im);
            int rowA = t * bands, rowB = rowA + bands;
            for (int k = 0; k <= n / 2; k++)
            {
                int b = bandOf[k];
                if (b < 0) continue;
                int nk = (n - k) & (n - 1);
                // A[k] = (Z[k] + conj Z[n−k]) / 2, B[k] = (Z[k] − conj Z[n−k]) / 2i
                double ar = 0.5 * (re[k] + re[nk]), ai = 0.5 * (im[k] - im[nk]);
                double br = 0.5 * (im[k] + im[nk]), bi = -0.5 * (re[k] - re[nk]);
                energy[rowA + b] += (float)(ar * ar + ai * ai);
                if (hasB) energy[rowB + b] += (float)(br * br + bi * bi);
            }
            for (int b = 0; b < bands; b++)
            {
                max = Math.Max(max, energy[rowA + b]);
                if (hasB) max = Math.Max(max, energy[rowB + b]);
            }
        }
        if (!(max > 0)) return null;

        // 分贝, 最低到最大值以下 80dB
        double floor = max * 1e-8;
        for (int i = 0; i < energy.Length; i++) energy[i] = (float)(10 * Math.Log10(Math.Max(energy[i], floor)));
        var flux = new double[frames];
        for (int t = 1; t < frames; t++)
        {
            double s = 0;
            int cur = t * bands, prev = cur - bands;
            for (int b = 0; b < bands; b++)
            {
                double diff = energy[cur + b] - energy[prev + b];
                if (diff > 0) s += diff;
            }
            flux[t] = s / bands;
        }

        // 去掉缓慢变化的部分 (1 秒滑动平均), 只留起音
        int half = (int)(frameRate / 2);
        var prefix = new double[frames + 1];
        for (int t = 0; t < frames; t++) prefix[t + 1] = prefix[t] + flux[t];
        var o = new double[frames];
        for (int t = 0; t < frames; t++)
        {
            int a = Math.Max(0, t - half), b = Math.Min(frames, t + half + 1);
            o[t] = Math.Max(0, flux[t] - (prefix[b] - prefix[a]) / (b - a));
        }
        double mean = o.Average();
        double sd = Math.Sqrt(o.Sum(v => (v - mean) * (v - mean)) / frames);
        if (!(sd > 1e-12)) return null;
        for (int t = 0; t < frames; t++) o[t] /= sd;
        return o;
    }

    /// <summary>
    /// 1ms 精度的起音函数: 每毫秒的能量, 4ms 内求和, 取对数后的正向变化。下标 m 表示 [m, m+1) 毫秒;
    /// 起音落在哪一毫秒, 那一格的值最大。
    /// </summary>
    private static double[] FineOnset(float[] x, double sr)
    {
        int ms = (int)(x.Length / sr * 1000);
        var e = new double[ms];
        for (int m = 0; m < ms; m++)
        {
            int a = (int)(m * sr / 1000), b = Math.Min(x.Length, (int)((m + 1) * sr / 1000));
            double s = 0;
            for (int i = a; i < b; i++) s += x[i] * x[i];
            e[m] = s;
        }
        var es = new double[ms];
        double acc = 0;
        for (int m = 0; m < ms; m++)
        {
            acc += e[m];
            if (m >= 4) acc -= e[m - 4];
            es[m] = Math.Max(0, acc);
        }
        double eps = es.Average() * 1e-4 + 1e-15;
        var d = new double[ms];
        double prev = Math.Log(eps);
        for (int m = 0; m < ms; m++)
        {
            double l = Math.Log(es[m] + eps);
            d[m] = Math.Max(0, l - prev);
            prev = l;
        }
        return d;
    }

    // ================= 速度 =================

    /// <summary>自相关 r[l] = Σ o[t]·o[t+l], l 从 <paramref name="from"/> 到 <paramref name="to"/> (不含)。</summary>
    private static double[] Autocorrelation(double[] o, int from, int to)
    {
        var r = new double[to];
        for (int l = from; l < to; l++)
        {
            double s = 0;
            for (int t = 0; t + l < o.Length; t++) s += o[t] * o[t + l];
            r[l] = s;
        }
        return r;
    }

    /// <summary>抛物线插值求峰的位置和高度。</summary>
    private static (double X, double Y) Parabolic(double[] y, int i)
    {
        if (i <= 0 || i >= y.Length - 1) return (i, y[i]);
        double a = y[i - 1], b = y[i], c = y[i + 1];
        double den = a - 2 * b + c;
        if (den >= 0) return (i, b);
        double dx = Math.Clamp(0.5 * (a - c) / den, -0.5, 0.5);
        return (i + dx, b - 0.25 * (a - c) * dx);
    }

    /// <summary>速度的先验: 以 140 BPM 为中心的对数高斯 (节奏游戏的歌偏快)。</summary>
    private static double Prior(double bpm)
    {
        double z = Math.Log2(bpm / PriorCenterBpm) / PriorOctaves;
        return Math.Exp(-0.5 * z * z);
    }

    /// <summary>每帧的局部拍长 (帧): 8 秒窗、1 秒步长的自相关, 只在整体拍长的 0.6~1.6 倍里找, 再取 5 个窗的中位数。</summary>
    private static double[] LocalPeriods(double[] o, double fr, double lag0, CancellationToken ct)
    {
        int frames = o.Length;
        int win = (int)(8 * fr), hop = Math.Max(1, (int)fr);
        int lo = Math.Max(2, (int)Math.Floor(lag0 * 0.6)), hi = (int)Math.Ceiling(lag0 * 1.6);
        var centers = new List<int>();
        var lags = new List<double>();
        for (int c = 0; c < frames; c += hop)
        {
            ct.ThrowIfCancellationRequested();
            int a = Math.Max(0, c - win / 2), b = Math.Min(frames, c + win / 2);
            if (b - a <= hi + 2)
            {
                centers.Add(c);
                lags.Add(lag0);
                continue;
            }
            var r = new double[hi + 2];
            for (int l = lo - 1; l <= hi + 1; l++)
            {
                double s = 0;
                for (int t = a; t + l < b; t++) s += o[t] * o[t + l];
                r[l] = s;
            }
            int best = -1;
            for (int l = lo; l <= hi; l++)
                if (r[l] > 0 && r[l] >= r[l - 1] && r[l] >= r[l + 1] && (best < 0 || r[l] > r[best])) best = l;
            centers.Add(c);
            lags.Add(best < 0 ? lag0 : Parabolic(r, best).X);
        }
        // 中位数平滑
        var smooth = new double[lags.Count];
        for (int i = 0; i < lags.Count; i++)
        {
            var w = new List<double>();
            for (int j = Math.Max(0, i - 2); j <= Math.Min(lags.Count - 1, i + 2); j++) w.Add(lags[j]);
            smooth[i] = Median(w);
        }
        var tau = new double[frames];
        for (int t = 0; t < frames; t++)
        {
            double pos = (double)t / hop;
            int i = Math.Min(smooth.Length - 1, (int)pos);
            int j = Math.Min(smooth.Length - 1, i + 1);
            double f = Math.Clamp(pos - i, 0, 1);
            tau[t] = smooth[i] + (smooth[j] - smooth[i]) * f;
        }
        return tau;
    }

    /// <summary>动态规划节拍跟踪 (Ellis 2007), 拍长随时间变化。返回节拍所在的帧 (升序), 去掉了开头结尾没有起音的拍。</summary>
    private static List<int> TrackBeats(double[] o, double[] tau, CancellationToken ct)
    {
        int frames = o.Length;
        var score = new double[frames];
        var back = new int[frames];
        for (int t = 0; t < frames; t++)
        {
            if ((t & 4095) == 0) ct.ThrowIfCancellationRequested();
            double p = tau[t];
            int from = Math.Max(0, t - (int)Math.Round(2 * p)), to = t - (int)Math.Round(p / 2);
            double best = double.NegativeInfinity;
            int arg = -1;
            for (int q = from; q <= to; q++)
            {
                double lr = Math.Log((t - q) / p);
                double s = score[q] - Tightness * lr * lr;
                if (s > best)
                {
                    best = s;
                    arg = q;
                }
            }
            if (arg >= 0 && best > 0)
            {
                score[t] = o[t] + best;
                back[t] = arg;
            }
            else
            {
                score[t] = o[t];
                back[t] = -1;
            }
        }
        // 最后一拍: 结尾两拍内得分最高的帧
        int lastFrom = Math.Max(0, frames - (int)Math.Round(2 * tau[^1]));
        int last = lastFrom;
        for (int t = lastFrom; t < frames; t++) if (score[t] > score[last]) last = t;
        var beats = new List<int>();
        for (int t = last; t >= 0; t = back[t])
        {
            beats.Add(t);
            if (back[t] < 0) break;
        }
        beats.Reverse();

        // 去掉开头结尾的弱拍 (静音里补出来的拍)
        var strength = beats.Select(b => MaxAround(o, b, 2)).ToList();
        double thr = 0.3 * Median(strength);
        int s0 = 0, s1 = beats.Count - 1;
        while (s0 <= s1 && strength[s0] < thr) s0++;
        while (s1 >= s0 && strength[s1] < thr) s1--;
        return s0 > s1 ? [] : beats.GetRange(s0, s1 - s0 + 1);
    }

    private static double MaxAround(double[] o, int i, int r)
    {
        double m = 0;
        for (int j = Math.Max(0, i - r); j <= Math.Min(o.Length - 1, i + r); j++) m = Math.Max(m, o[j]);
        return m;
    }

    // ================= 细调 =================

    /// <summary>1ms 起音函数在 <paramref name="ms"/> 处的值 (线性插值; 下标 m 的值代表 m + 0.5 毫秒)。</summary>
    private static double FineAt(double[] d, double ms)
    {
        double p = ms - 0.5;
        int i = (int)Math.Floor(p);
        if (i < 0 || i + 1 >= d.Length) return 0;
        double f = p - i;
        return d[i] * (1 - f) + d[i + 1] * f;
    }

    /// <summary>整体平移多少毫秒 (±<paramref name="range"/>) 能让节拍最对准起音。</summary>
    private static double BestShift(double[] d, IReadOnlyList<double> beats, double range)
    {
        int n = (int)range;
        var score = new double[2 * n + 1];
        for (int k = -n; k <= n; k++)
        {
            double s = 0;
            foreach (double b in beats) s += FineAt(d, b + k);
            score[k + n] = s;
        }
        int best = 0;
        for (int i = 1; i < score.Length; i++) if (score[i] > score[best]) best = i;
        return Parabolic(score, best).X - n;
    }

    /// <summary>逐拍微调时认作 "有起音" 的门槛: 各拍附近最大值的中位数的 0.25 倍。</summary>
    private static double FineThreshold(double[] d, IReadOnlyList<double> beats, double shift) =>
        0.25 * Median(beats.Select(b => LocalPeak(d, b + shift, 15).Value).ToList());

    /// <summary><paramref name="center"/> ± <paramref name="radius"/> 毫秒内起音函数的峰 (时刻, 值)。</summary>
    private static (double Ms, double Value) LocalPeak(double[] d, double center, double radius)
    {
        int a = Math.Max(1, (int)Math.Floor(center - radius)), b = Math.Min(d.Length - 2, (int)Math.Ceiling(center + radius));
        if (a > b) return (center, 0);
        int best = a;
        for (int i = a; i <= b; i++) if (d[i] > d[best]) best = i;
        return (Parabolic(d, best).X + 0.5, d[best]);
    }

    // ================= 拟合 =================

    private sealed record ConstantFit(bool IsConstant, BpmProposal Proposal);

    /// <summary>
    /// 稳健的直线拟合 t = a + n·P: 按当前拍长给每拍编号 (容许漏拍、多拍), 去掉离群的拍再拟合, 迭代几次。
    /// 残差小 (内点占 85% 以上, 均方根 ≤ 12ms) 时是恒定速度。BPM 尽量取整数 / 0.5 / 0.1, 只要残差几乎不变大。
    /// </summary>
    private static ConstantFit FitConstant(double[] t, double period, double[] fine)
    {
        int m = t.Length;
        var idx = new double[m];
        var inlier = Enumerable.Repeat(true, m).ToArray();
        double a = t[0], p = period;
        for (int iter = 0; iter < 6; iter++)
        {
            for (int i = 0; i < m; i++) idx[i] = Math.Round((t[i] - a) / p);
            (a, p) = LineFit(t, idx, inlier);
            var res = Enumerable.Range(0, m).Select(i => t[i] - (a + idx[i] * p)).ToArray();
            double rms = Rms(res, inlier);
            double cut = Math.Max(30, 3 * rms);
            for (int i = 0; i < m; i++) inlier[i] = Math.Abs(res[i]) <= cut;
            if (inlier.Count(b => b) < 2) inlier = Enumerable.Repeat(true, m).ToArray();
        }
        var finalRes = Enumerable.Range(0, m).Select(i => t[i] - (a + idx[i] * p)).ToArray();
        int inliers = finalRes.Count(r => Math.Abs(r) <= 30);
        for (int i = 0; i < m; i++) inlier[i] = Math.Abs(finalRes[i]) <= 30;
        double exactRms = Rms(finalRes, inlier);
        bool isConstant = inliers >= 0.85 * m && exactRms <= 12;

        // 取好看的 BPM
        double bpm = 60000 / p;
        double chosenBpm = Math.Round(bpm, 2), chosenA = a;
        foreach (double nice in new[] { Math.Round(bpm), Math.Round(bpm * 2) / 2, Math.Round(bpm, 1), Math.Round(bpm, 2) })
        {
            if (Math.Abs(nice - bpm) > 0.6 || nice <= 0) continue;
            double pn = 60000 / nice;
            double an = 0;
            int cnt = 0;
            for (int i = 0; i < m; i++)
                if (inlier[i]) { an += t[i] - idx[i] * pn; cnt++; }
            if (cnt == 0) continue;
            an /= cnt;
            var res = Enumerable.Range(0, m).Select(i => t[i] - (an + idx[i] * pn)).ToArray();
            double rms = Rms(res, inlier);
            double maxAbs = Enumerable.Range(0, m).Where(i => inlier[i]).Select(i => Math.Abs(res[i])).DefaultIfEmpty(0).Max();
            if (rms <= Math.Max(exactRms * 1.2, exactRms + 1.5) && maxAbs <= 30)
            {
                chosenBpm = nice;
                chosenA = an;
                break;
            }
        }
        double first = chosenA + idx.Where((_, i) => inlier[i]).DefaultIfEmpty(0).Min() * 60000 / chosenBpm;
        return new(isConstant, new BpmProposal([new TempoSegmentProposal(0, chosenBpm)], first));
    }

    private static (double A, double P) LineFit(double[] t, double[] n, bool[] use)
    {
        double sn = 0, st = 0, snn = 0, snt = 0;
        int c = 0;
        for (int i = 0; i < t.Length; i++)
        {
            if (!use[i]) continue;
            sn += n[i]; st += t[i]; snn += n[i] * n[i]; snt += n[i] * t[i]; c++;
        }
        double den = c * snn - sn * sn;
        if (c < 2 || Math.Abs(den) < 1e-12) return (t[0], t.Length > 1 ? (t[^1] - t[0]) / Math.Max(1, n[^1] - n[0]) : 500);
        double p = (c * snt - sn * st) / den;
        return ((st - p * sn) / c, p);
    }

    private static double Rms(double[] r, bool[] use)
    {
        double s = 0;
        int c = 0;
        for (int i = 0; i < r.Length; i++)
            if (use[i]) { s += r[i] * r[i]; c++; }
        return c == 0 ? double.PositiveInfinity : Math.Sqrt(s / c);
    }

    /// <summary>
    /// 把节拍切成几段恒定 BPM: 每段从上一段的终点 (按取整后的 BPM 推出的时刻) 开始, 一直延伸到某一拍偏离超过容差为止。
    /// 第一段的起点也参与拟合。相邻两段 BPM 相同就合并。
    /// </summary>
    private static BpmProposal Segment(double[] t)
    {
        int m = t.Length;
        var segs = new List<TempoSegmentProposal>();
        int start = 0;
        double anchor = t[0];
        double firstBeat = t[0];
        bool first = true;
        while (start < m - 1)
        {
            int end = start + 1;
            double bestP = t[end] - anchor, bestA = anchor;
            for (int j = start + 1; j < m; j++)
            {
                var (a, p) = first ? FitFree(t, start, j) : (anchor, FitThrough(t, start, j, anchor));
                bool ok = p > 0;
                for (int i = start; i <= j && ok; i++)
                    ok = Math.Abs(a + (i - start) * p - t[i]) <= SegmentToleranceMs;
                if (!ok && j > start + 1) break;
                end = j;
                bestP = p;
                bestA = a;
            }
            // 取好看的 BPM (仍在容差内), 否则保留两位小数
            double bpm = 60000 / bestP;
            double chosen = Math.Round(bpm, 2);
            foreach (double nice in new[] { Math.Round(bpm), Math.Round(bpm * 2) / 2, Math.Round(bpm, 1) })
            {
                double pn = 60000 / nice;
                bool ok = nice > 0;
                for (int i = start; i <= end && ok; i++)
                    ok = Math.Abs(bestA + (i - start) * pn - t[i]) <= SegmentToleranceMs;
                if (ok)
                {
                    chosen = nice;
                    break;
                }
            }
            if (first) firstBeat = bestA;
            if (segs.Count > 0 && segs[^1].Bpm == chosen) { /* 与上一段相同: 合并 */ }
            else segs.Add(new TempoSegmentProposal(start, chosen));
            anchor = bestA + (end - start) * 60000 / chosen;
            start = end;
            first = false;
        }
        if (segs.Count == 0) segs.Add(new TempoSegmentProposal(0, 120));
        return new BpmProposal(segs, firstBeat);
    }

    /// <summary>第 <paramref name="from"/>~<paramref name="to"/> 拍的最小二乘直线 (起点和拍长都自由)。</summary>
    private static (double A, double P) FitFree(double[] t, int from, int to)
    {
        int c = to - from + 1;
        double sn = 0, st = 0, snn = 0, snt = 0;
        for (int i = from; i <= to; i++)
        {
            double n = i - from;
            sn += n; st += t[i]; snn += n * n; snt += n * t[i];
        }
        double den = c * snn - sn * sn;
        double p = Math.Abs(den) < 1e-12 ? t[to] - t[from] : (c * snt - sn * st) / den;
        return ((st - p * sn) / c, p);
    }

    /// <summary>过定点 (第 <paramref name="from"/> 拍在 <paramref name="anchor"/>) 的最小二乘拍长。</summary>
    private static double FitThrough(double[] t, int from, int to, double anchor)
    {
        double num = 0, den = 0;
        for (int i = from + 1; i <= to; i++)
        {
            double n = i - from;
            num += n * (t[i] - anchor);
            den += n * n;
        }
        return den > 0 ? num / den : 0;
    }

    /// <summary>一半、两倍 (在 40~400 BPM 之内)。恒定速度取一半时, 从起音更强的那一拍开始隔拍取。</summary>
    private static void AddOctaves(BpmProposal primary, List<BpmProposal> list, double[] fine)
    {
        if (primary.MinBpm / 2 >= 40)
        {
            var half = primary.Scaled(0.5, "一半");
            if (primary.IsConstant)
            {
                double p = 60000 / primary.Bpm;
                double even = 0, odd = 0;
                for (int k = 0; k < 4096; k++)
                {
                    double ms = primary.FirstBeatMs + k * p;
                    if (ms >= fine.Length) break;
                    if (k % 2 == 0) even += LocalPeak(fine, ms, 10).Value;
                    else odd += LocalPeak(fine, ms, 10).Value;
                }
                if (odd > even) half = half with { FirstBeatMs = primary.FirstBeatMs + p };
            }
            list.Add(half);
        }
        if (primary.MaxBpm * 2 <= 400) list.Add(primary.Scaled(2, "两倍"));
    }

    // ================= 小工具 =================

    private static IEnumerable<double> Diffs(double[] t)
    {
        for (int i = 1; i < t.Length; i++) yield return t[i] - t[i - 1];
    }

    private static double Median(IEnumerable<double> values)
    {
        var a = values.ToArray();
        if (a.Length == 0) return 0;
        Array.Sort(a);
        return a.Length % 2 == 1 ? a[a.Length / 2] : 0.5 * (a[a.Length / 2 - 1] + a[a.Length / 2]);
    }

    /// <summary>基 2 复数 FFT (原地)。</summary>
    private sealed class Fft
    {
        private readonly int _n;
        private readonly double[] _cos, _sin;
        private readonly int[] _rev;

        public Fft(int n)
        {
            _n = n;
            _cos = new double[n / 2];
            _sin = new double[n / 2];
            for (int i = 0; i < n / 2; i++)
            {
                _cos[i] = Math.Cos(-2 * Math.PI * i / n);
                _sin[i] = Math.Sin(-2 * Math.PI * i / n);
            }
            _rev = new int[n];
            int bits = BitOperations.Log2((uint)n);
            for (int i = 0; i < n; i++)
            {
                int r = 0;
                for (int b = 0; b < bits; b++) if ((i & (1 << b)) != 0) r |= 1 << (bits - 1 - b);
                _rev[i] = r;
            }
        }

        public void Transform(double[] re, double[] im)
        {
            int n = _n;
            for (int i = 0; i < n; i++)
            {
                int j = _rev[i];
                if (j > i)
                {
                    (re[i], re[j]) = (re[j], re[i]);
                    (im[i], im[j]) = (im[j], im[i]);
                }
            }
            for (int size = 2; size <= n; size <<= 1)
            {
                int half = size >> 1, step = n / size;
                for (int s = 0; s < n; s += size)
                {
                    for (int k = 0; k < half; k++)
                    {
                        double wr = _cos[k * step], wi = _sin[k * step];
                        int a = s + k, b = a + half;
                        double tr = re[b] * wr - im[b] * wi;
                        double ti = re[b] * wi + im[b] * wr;
                        re[b] = re[a] - tr;
                        im[b] = im[a] - ti;
                        re[a] += tr;
                        im[a] += ti;
                    }
                }
            }
        }
    }
}
