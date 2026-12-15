using Axphi.Core.Timing;

namespace Axphi.Core.Animation;

/// <summary>
/// 速度对时间的积分 F(ms) = ∫ speed dt (单位: 速度 × 秒), 用于积分模式下的 note 距离:
/// 距离 = F(打击时间) - F(当前时间)。
/// <para>预计算每个关键帧处的前缀和; 查询时二分定位区间, 区间内用缓动的积分 (线性/常值有解析解, 其余数值积分)。
/// 复杂度 O(log n), 不再像旧版那样每帧现场采样。</para>
/// <para>F 的零点是任意的, 只有差值有意义。</para>
/// </summary>
public sealed class SpeedIntegrator(AnimatedProperty<double> speed)
{
    private double[] _times = [];
    private double[] _values = [];
    private Easing[] _easings = [];
    private double[] _prefix = [];
    private long _resolvedVersion = -1;
    private long _resolvedRevision = -1;

    public AnimatedProperty<double> Speed { get; } = speed;

    /// <summary>从 <paramref name="fromMs"/> 到 <paramref name="toMs"/> 走过的距离 (可为负)。</summary>
    public double Distance(double fromMs, double toMs, ITimeResolver time) => Integral(toMs, time) - Integral(fromMs, time);

    public double Integral(double ms, ITimeResolver time)
    {
        if (!Speed.IsAnimated) return Speed.InitialValue * ms / 1000.0;
        EnsureBuilt(time);

        var t = _times;
        int n = t.Length;
        if (ms <= t[0]) return _values[0] * (ms - t[0]) / 1000.0;
        if (ms >= t[n - 1]) return _prefix[n - 1] + _values[n - 1] * (ms - t[n - 1]) / 1000.0;

        int lo = 0, hi = n - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) >>> 1;
            if (t[mid] <= ms) lo = mid; else hi = mid;
        }
        return _prefix[lo] + Partial(lo, ms);
    }

    /// <summary>区间 i 内从 t[i] 到 ms 的积分。</summary>
    private double Partial(int i, double ms)
    {
        double t0 = _times[i], t1 = _times[i + 1];
        double span = t1 - t0;
        if (span <= 0 || double.IsInfinity(span)) return _values[i] * (ms - t0) / 1000.0;
        double v0 = _values[i], v1 = _values[i + 1];
        double u = (ms - t0) / span;
        // ∫ (v0 + (v1 - v0) e(s)) dt = v0·Δt + (v1 - v0)·span·E(u)
        return (v0 * (ms - t0) + (v1 - v0) * span * _easings[i].Integral(u)) / 1000.0;
    }

    private void EnsureBuilt(ITimeResolver time)
    {
        if (_resolvedVersion == time.Version && _resolvedRevision == Speed.Revision) return;
        var (kfs, times) = Speed.Resolve(time);
        int n = kfs.Count;
        _times = times.ToArray();
        _values = kfs.Select(k => k.Value).ToArray();
        _easings = kfs.Select(k => k.Easing).ToArray();
        _prefix = new double[n];
        for (int i = 1; i < n; i++)
            _prefix[i] = _prefix[i - 1] + Partial(i - 1, _times[i]);
        _resolvedVersion = time.Version;
        _resolvedRevision = Speed.Revision;
    }
}
