using Axphi.Core.Timing;

namespace Axphi.Core.Animation;

/// <summary>
/// 速度对拍的积分 F(b) = ∫ speed db / 2（以 120 BPM 的原流速单位表示）, 用于积分模式下的 note 距离:
/// 距离 = F(打击拍) - F(当前拍)。
/// <para>预计算每个关键帧处的前缀和; 查询时二分定位区间, 区间内用缓动的积分 (线性/常值有解析解, 其余数值积分)。
/// 复杂度 O(log n), 不再像旧版那样每帧现场采样。</para>
/// <para>关键帧表达式: 一端带表达式的段 (以及第一个关键帧之前 / 最后一个之后, 那一端带表达式时) 没有解析解,
/// 改成对求出的值按固定步长数值积分 (同属性表达式), 采样表按需建立。前缀和也按需向后推进。</para>
/// <para>F 的零点是任意的, 只有差值有意义。</para>
/// </summary>
public sealed class SpeedIntegrator(AnimatedProperty<double> speed)
{
    private double[] _beats = [];
    private double[] _values = [];
    private double[] _inValues = [];
    private Easing[] _easings = [];
    private double[] _prefix = [];
    /// <summary>_prefix[0.._prefixValid] 已经算好。</summary>
    private int _prefixValid;
    /// <summary>第 i 段 (关键帧 i → i+1) 的数值积分表; 能用解析解的段为 null。</summary>
    private Sampled?[] _segments = [];
    /// <summary>第一个关键帧之前 / 最后一个之后的数值积分表 (那一端带表达式时)。</summary>
    private Sampled? _before, _after;
    private long _resolvedVersion = -1;
    private long _resolvedRevision = -1;
    private IKeyframeExpressionBinding? _resolvedBinding;
    private long _resolvedGeneration = -1;

    public AnimatedProperty<double> Speed { get; } = speed;

    /// <summary>从 <paramref name="fromMs"/> 到 <paramref name="toMs"/> 走过的距离 (可为负)。</summary>
    public double Distance(double fromMs, double toMs, ITimeResolver time) => Integral(toMs, time) - Integral(fromMs, time);

    public const double ReferenceBpm = 120;
    public const double BeatsPerUnit = ReferenceBpm / 60;

    public double Integral(double milliseconds, ITimeResolver time) =>
        IntegralAtBeat(time.ToBeat(TimeRef.Ms(milliseconds)), time);

    public double IntegralAtBeat(double beat, ITimeResolver time)
    {
        if (Speed.HasActiveExpression) return NumericIntegral(beat, time);
        if (!Speed.IsAnimated) return Speed.InitialValue * beat / BeatsPerUnit;
        EnsureBuilt(time);

        var t = _beats;
        int n = t.Length;
        if (beat <= t[0])
        {
            if (_before is { } b) return double.IsFinite(beat) ? -b.Integrate(t[0] - beat) : 0;
            return _inValues[0] * (beat - t[0]) / BeatsPerUnit;
        }
        if (beat >= t[n - 1])
        {
            if (_after is { } a) return Prefix(n - 1) + (double.IsFinite(beat) ? a.Integrate(beat - t[n - 1]) : 0);
            return Prefix(n - 1) + _values[n - 1] * (beat - t[n - 1]) / BeatsPerUnit;
        }

        int lo = 0, hi = n - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) >>> 1;
            if (t[mid] <= beat) lo = mid; else hi = mid;
        }
        return Prefix(lo) + Partial(lo, beat);
    }

    /// <summary>F(t[i]) (按需向后推进前缀和)。</summary>
    private double Prefix(int i)
    {
        while (_prefixValid < i)
        {
            int k = _prefixValid;
            _prefix[k + 1] = _prefix[k] + Partial(k, _beats[k + 1]);
            _prefixValid = k + 1;
        }
        return _prefix[i];
    }

    /// <summary>区间 i 内从 t[i] 到 beat 的积分。</summary>
    private double Partial(int i, double beat)
    {
        double t0 = _beats[i], t1 = _beats[i + 1];
        double span = t1 - t0;
        if (span <= 0 || double.IsInfinity(span)) return _values[i] * (beat - t0) / BeatsPerUnit;
        if (_segments[i] is { } sampled) return sampled.Integrate(Math.Min(beat, t1) - t0);
        double v0 = _values[i], v1 = _inValues[i + 1]; // 到下一个关键帧的进入值 (双向关键帧)
        double u = (beat - t0) / span;
        // 两端值相同的公式曲线、前后速度相同: ∫ (v0 + k·(f(x(s)) − f(a))) dt = v0·Δb + k·span·∫Offset (见 MathEasing.Mix)
        if (_easings[i] is MathEasing { HasFlatEnds: true } flat && MathEasing.SameValue(v0, v1))
            return (v0 * (beat - t0) + flat.AmplitudeX * span * flat.OffsetIntegral(u)) / BeatsPerUnit;
        // ∫ (v0 + (v1 - v0) e(s)) db = v0·Δb + (v1 - v0)·span·E(u)
        return (v0 * (beat - t0) + (v1 - v0) * span * _easings[i].Integral(u)) / BeatsPerUnit;
    }

    // ---- 有属性表达式时: 数值积分 (按固定步长采样的前缀和表, 按需向两侧扩展) ----

    private const double SampleBeats = 0.008;
    private Sampled? _numericPos, _numericNeg;
    private object? _numericKey;
    private long _numericVersion = -1, _numericRevision = -1, _numericGeneration = -1, _numericKfGeneration = -1;

    private double NumericIntegral(double beat, ITimeResolver time)
    {
        var binding = Speed.ExpressionBinding!;
        long kfGeneration = Speed.KeyframeExpressionBinding?.Generation ?? -1;
        if (_numericPos is null || !ReferenceEquals(_numericKey, binding) || _numericGeneration != binding.Generation
            || _numericKfGeneration != kfGeneration || _numericVersion != time.Version || _numericRevision != Speed.Revision)
        {
            ResetNumeric(time, binding, kfGeneration);
        }
        if (!double.IsFinite(beat)) return 0;
        return beat < 0 ? -_numericNeg!.Integrate(-beat) : _numericPos!.Integrate(beat);
    }

    // 与 NumericIntegral 分开: lambda 捕获参数, 闭包在方法开头就分配, 放在一起时每次查询都要分配一次
    private void ResetNumeric(ITimeResolver time, IExpressionBinding binding, long kfGeneration)
    {
        _numericGeneration = binding.Generation;
        _numericKfGeneration = kfGeneration;
        _numericPos = new Sampled(d => Speed.Evaluate(time.ToMs(TimeRef.Beat(d)), time), SampleBeats, double.PositiveInfinity);
        _numericNeg = new Sampled(d => Speed.Evaluate(time.ToMs(TimeRef.Beat(-d)), time), SampleBeats, double.PositiveInfinity);
        _numericKey = binding;
        _numericVersion = time.Version;
        _numericRevision = Speed.Revision;
    }

    private void EnsureBuilt(ITimeResolver time)
    {
        var binding = Speed.KeyframeExpressionBinding;
        long generation = binding?.Generation ?? -1;
        if (_resolvedVersion == time.Version && _resolvedRevision == Speed.Revision
            && ReferenceEquals(_resolvedBinding, binding) && _resolvedGeneration == generation) return;
        Build(time, binding, generation);
    }

    // 与 EnsureBuilt 分开: 这里的 lambda 捕获局部变量, 闭包在方法开头就分配, 放在一起时每次查询都要分配一次
    private void Build(ITimeResolver time, IKeyframeExpressionBinding? binding, long generation)
    {
        var (kfs, _) = Speed.Resolve(time);
        int n = kfs.Count;
        _beats = kfs.Select(k => time.ToBeat(k.Time)).ToArray();
        _values = kfs.Select(k => k.Value).ToArray();
        _inValues = kfs.Select(k => k.ValueIn).ToArray();
        // 第 i 段 (关键帧 i → i+1) 用的缓动
        bool fromPrevious = time.EasingDirection == EasingDirection.FromPrevious;
        _easings = kfs.Select((k, i) => fromPrevious && i + 1 < n ? kfs[i + 1].Easing : k.Easing).ToArray();

        // 带表达式的段: 对求出的值数值积分 (没挂接表达式时值就是常量, 解析解照样精确)
        _segments = new Sampled?[Math.Max(0, n - 1)];
        _before = _after = null;
        if (binding is not null && Speed.HasKeyframeExpressions)
        {
            for (int i = 0; i + 1 < n; i++)
            {
                double t0 = _beats[i], t1 = _beats[i + 1];
                double span = t1 - t0;
                if (!(span > 0) || double.IsInfinity(span)) continue;
                // 定格只用到起点那一端
                bool sampled = kfs[i].ValueExpression is not null
                               || (_easings[i] is not HoldEasing && kfs[i + 1].ValueInExpression is not null);
                if (!sampled) continue;
                double last = Math.BitDecrement(time.ToMs(kfs[i + 1].Time)); // 段内取左极限: 终点处是进入值, 不是下一段的离开值
                _segments[i] = new Sampled(d => Speed.EvaluateKeyframes(Math.Min(time.ToMs(TimeRef.Beat(t0 + d)), last), time), Math.Min(SampleBeats, span / 8), span);
            }
            if (n > 0 && kfs[0].ValueInExpression is not null)
            {
                double first = Math.BitDecrement(time.ToMs(kfs[0].Time));
                _before = new Sampled(d => Speed.EvaluateKeyframes(Math.Min(time.ToMs(TimeRef.Beat(_beats[0] - d)), first), time), SampleBeats, double.PositiveInfinity);
            }
            if (n > 0 && kfs[n - 1].ValueExpression is not null)
            {
                double end = _beats[n - 1];
                _after = new Sampled(d => Speed.EvaluateKeyframes(time.ToMs(TimeRef.Beat(end + d)), time), SampleBeats, double.PositiveInfinity);
            }
        }

        _prefix = new double[n];
        _prefixValid = 0;
        _resolvedVersion = time.Version;
        _resolvedRevision = Speed.Revision;
        _resolvedBinding = binding;
        _resolvedGeneration = generation;
    }

    /// <summary>
    /// 从某处起沿一个方向按固定步长采样的积分表 (梯形法): <c>Integrate(d)</c> = ∫₀ᵈ f(s) ds / 2,
    /// f 的自变量是离起点的距离 (毫秒)。表按需扩展, 最远到 <c>limit</c>。
    /// </summary>
    private sealed class Sampled(Func<double, double> f, double step, double limit)
    {
        private double[] _prefix = [0];
        private double[] _samples = [];

        public double Integrate(double d)
        {
            if (!(d > 0)) return 0;
            d = Math.Min(d, limit);
            int k = (int)Math.Floor(d / step);
            Ensure(k);
            double frac = d - k * step;
            if (frac <= 0) return _prefix[k];
            double v0 = _samples[k], v1 = f(k * step + frac);
            return _prefix[k] + (v0 + v1) / 2 * frac / BeatsPerUnit;
        }

        /// <summary>保证 _prefix[0..k] 与 _samples[0..k] 已算好。</summary>
        private void Ensure(int k)
        {
            int old = _prefix.Length;
            if (_samples.Length == 0)
            {
                _samples = [f(0)];
            }
            if (k < old) return;
            int size = Math.Max(k + 1, old * 2);
            // 有上限时不必超出 (再多一格给终点)
            if (double.IsFinite(limit)) size = Math.Min(size, (int)Math.Floor(limit / step) + 2);
            size = Math.Max(size, k + 1);
            Array.Resize(ref _prefix, size);
            Array.Resize(ref _samples, size);
            for (int i = old; i < size; i++)
            {
                double cur = f(i * step);
                _samples[i] = cur;
                _prefix[i] = _prefix[i - 1] + (_samples[i - 1] + cur) / 2 * step / BeatsPerUnit;
            }
        }
    }
}
