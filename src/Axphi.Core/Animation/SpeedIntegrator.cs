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
    private double[] _inValues = [];
    private Easing[] _easings = [];
    private double[] _prefix = [];
    private long _resolvedVersion = -1;
    private long _resolvedRevision = -1;

    public AnimatedProperty<double> Speed { get; } = speed;

    /// <summary>从 <paramref name="fromMs"/> 到 <paramref name="toMs"/> 走过的距离 (可为负)。</summary>
    public double Distance(double fromMs, double toMs, ITimeResolver time) => Integral(toMs, time) - Integral(fromMs, time);

    public double Integral(double ms, ITimeResolver time)
    {
        if (Speed.HasActiveExpression) return NumericIntegral(ms, time);
        if (!Speed.IsAnimated) return Speed.InitialValue * ms / 1000.0;
        EnsureBuilt(time);

        var t = _times;
        int n = t.Length;
        if (ms <= t[0]) return _inValues[0] * (ms - t[0]) / 1000.0;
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
        double v0 = _values[i], v1 = _inValues[i + 1]; // 到下一个关键帧的进入值 (双向关键帧)
        double u = (ms - t0) / span;
        // ∫ (v0 + (v1 - v0) e(s)) dt = v0·Δt + (v1 - v0)·span·E(u)
        return (v0 * (ms - t0) + (v1 - v0) * span * _easings[i].Integral(u)) / 1000.0;
    }

    // ---- 有表达式时: 数值积分 (按固定步长采样的前缀和表, 按需向两侧扩展) ----

    private const double SampleMs = 4;
    private double[] _posPrefix = [0];   // _posPrefix[k] = ∫_0^{k·h}
    private double[] _negPrefix = [0];   // _negPrefix[k] = ∫_{-k·h}^0
    private object? _numericKey;
    private long _numericVersion = -1, _numericRevision = -1, _numericGeneration = -1;

    private double NumericIntegral(double ms, ITimeResolver time)
    {
        var binding = Speed.ExpressionBinding!;
        if (!ReferenceEquals(_numericKey, binding) || _numericGeneration != binding.Generation
            || _numericVersion != time.Version || _numericRevision != Speed.Revision)
        {
            _numericGeneration = binding.Generation;
            _posPrefix = [0];
            _negPrefix = [0];
            _numericKey = Speed.ExpressionBinding;
            _numericVersion = time.Version;
            _numericRevision = Speed.Revision;
        }
        if (!double.IsFinite(ms)) return 0;
        bool neg = ms < 0;
        double a = Math.Abs(ms);
        int k = (int)Math.Floor(a / SampleMs);
        ref double[] table = ref neg ? ref _negPrefix : ref _posPrefix;
        if (k + 1 >= table.Length) Extend(ref table, k + 2, neg ? -1 : 1, time);
        double frac = a - k * SampleMs;
        double v0 = Sample(k * SampleMs * (neg ? -1 : 1), time), v1 = Sample((k * SampleMs + frac) * (neg ? -1 : 1), time);
        double partial = (v0 + v1) / 2 * frac / 1000.0;
        double total = table[k] + partial;
        return neg ? -total : total;
    }

    private void Extend(ref double[] table, int count, int dir, ITimeResolver time)
    {
        int old = table.Length;
        int size = Math.Max(count, old * 2);
        Array.Resize(ref table, size);
        double prev = Sample((old - 1) * SampleMs * dir, time);
        for (int i = old; i < size; i++)
        {
            double cur = Sample(i * SampleMs * dir, time);
            table[i] = table[i - 1] + (prev + cur) / 2 * SampleMs / 1000.0;
            prev = cur;
        }
    }

    private double Sample(double ms, ITimeResolver time) => Speed.Evaluate(ms, time);

    private void EnsureBuilt(ITimeResolver time)
    {
        if (_resolvedVersion == time.Version && _resolvedRevision == Speed.Revision) return;
        var (kfs, times) = Speed.Resolve(time);
        int n = kfs.Count;
        _times = times.ToArray();
        _values = kfs.Select(k => k.Value).ToArray();
        _inValues = kfs.Select(k => k.ValueIn).ToArray();
        // 第 i 段 (关键帧 i → i+1) 用的缓动
        bool fromPrevious = time.EasingDirection == EasingDirection.FromPrevious;
        _easings = kfs.Select((k, i) => fromPrevious && i + 1 < n ? kfs[i + 1].Easing : k.Easing).ToArray();
        _prefix = new double[n];
        for (int i = 1; i < n; i++)
            _prefix[i] = _prefix[i - 1] + Partial(i - 1, _times[i]);
        _resolvedVersion = time.Version;
        _resolvedRevision = Speed.Revision;
    }
}
