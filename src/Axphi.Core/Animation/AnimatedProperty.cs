using Axphi.Core.Timing;

namespace Axphi.Core.Animation;

/// <summary>
/// 可动画属性: 初始值 + 关键帧 + 可选表达式。
/// <list type="bullet">
/// <item>没有关键帧时, 值恒为 <see cref="InitialValue"/>。</item>
/// <item>有关键帧时, 第一个关键帧之前取第一个关键帧的值, 最后一个之后取最后一个的值 (同 AE)。</item>
/// <item>关键帧之间用左侧关键帧的缓动插值, 从左侧关键帧的离开值到右侧关键帧的进入值 (双向关键帧见 <see cref="Keyframe{T}.InValue"/>)。</item>
/// <item>恰好在关键帧时刻取它的离开值; 第一个关键帧之前取它的进入值。</item>
/// </list>
/// 关键帧的时间是 <see cref="TimeRef"/>, 排序依赖尺子解析结果, 因此按 <see cref="ITimeResolver.Version"/> 懒缓存排序后的毫秒数组。
/// 表达式 (第 4 阶段接入) 目前只保存, 不参与求值。
/// </summary>
public sealed class AnimatedProperty<T> : IAnimatedProperty, IExpressionTarget where T : struct
{
    private readonly List<Keyframe<T>> _keyframes = [];
    private Keyframe<T>[] _sorted = [];
    private double[] _times = [];
    private long _resolvedVersion = -1;
    private bool _dirty = true;

    public AnimatedProperty(T defaultValue = default)
    {
        DefaultValue = defaultValue;
        InitialValue = defaultValue;
    }

    /// <summary>属性的出厂默认值 (例如缩放为 1)。用于"重置"和存文件时省略未修改的属性。</summary>
    public T DefaultValue { get; }

    public T InitialValue { get; set; }

    /// <summary>属性的角色 (约束和单位, 见 <see cref="PropertyRole"/>)。</summary>
    public PropertyRole Role { get; init; }

    public bool ExpressionEnabled { get; set; }

    public string ExpressionText { get; set; } = string.Empty;

    /// <summary>引擎挂上的已编译表达式 (运行时对象)。<see cref="ExpressionEnabled"/> 为 true 且已挂接时, 求值结果由表达式决定。</summary>
    public IExpressionBinding? ExpressionBinding { get; set; }

    /// <summary>表达式当前是否生效。</summary>
    public bool HasActiveExpression => ExpressionEnabled && ExpressionBinding is not null;

    /// <summary>关键帧, 按添加顺序 (不保证按时间排序, 排序结果见 <see cref="Resolve"/>)。</summary>
    public IReadOnlyList<Keyframe<T>> Keyframes => _keyframes;

    public bool IsAnimated => _keyframes.Count > 0;

    /// <summary>内容变化计数, 供上层 (缓存、积分器) 判断是否需要重算。</summary>
    public long Revision { get; private set; }

    public void Add(Keyframe<T> keyframe) { _keyframes.Add(keyframe); Touch(); }

    public void Insert(int index, Keyframe<T> keyframe) { _keyframes.Insert(index, keyframe); Touch(); }

    // 注意: 关键帧按引用区分。内容相同的两个关键帧是不同的关键帧。

    public bool Remove(Keyframe<T> keyframe)
    {
        int i = IndexOfReference(keyframe);
        if (i < 0) return false;
        RemoveAt(i);
        return true;
    }

    public void RemoveAt(int index) { _keyframes.RemoveAt(index); Touch(); }

    public void Replace(int index, Keyframe<T> keyframe) { _keyframes[index] = keyframe; Touch(); }

    public bool Replace(Keyframe<T> oldKeyframe, Keyframe<T> newKeyframe)
    {
        int i = IndexOfReference(oldKeyframe);
        if (i < 0) return false;
        Replace(i, newKeyframe);
        return true;
    }

    public int IndexOf(Keyframe<T> keyframe) => IndexOfReference(keyframe);

    public void SetAll(IEnumerable<Keyframe<T>> keyframes)
    {
        _keyframes.Clear();
        _keyframes.AddRange(keyframes);
        Touch();
    }

    public void Clear() { _keyframes.Clear(); Touch(); }

    /// <summary>按时间排序后的关键帧及其毫秒时间 (两个数组一一对应)。同一时刻的关键帧保持添加顺序。</summary>
    public (IReadOnlyList<Keyframe<T>> Keyframes, IReadOnlyList<double> Times) Resolve(ITimeResolver time)
    {
        EnsureSorted(time);
        return (_sorted, _times);
    }

    /// <summary>属性在 <paramref name="ms"/> 处的值 (有生效的表达式时取表达式的结果)。</summary>
    public T Evaluate(double ms, ITimeResolver time)
    {
        var value = EvaluateKeyframes(ms, time);
        if (ExpressionEnabled && ExpressionBinding is { } binding && binding.Apply(ms, time, value) is T result) return result;
        return value;
    }

    /// <summary>只按初始值和关键帧求值 (不经过表达式; 表达式里的 value 就是它)。</summary>
    public T EvaluateKeyframes(double ms, ITimeResolver time)
    {
        if (_keyframes.Count == 0) return InitialValue;
        EnsureSorted(time);

        var times = _times;
        int n = times.Length;
        if (ms < times[0]) return _sorted[0].ValueIn;
        if (ms >= times[n - 1]) return _sorted[n - 1].Value;

        int i = UpperBound(times, ms) - 1; // 最后一个 times[i] <= ms
        var k = _sorted[i];
        double t0 = times[i], t1 = times[i + 1];
        if (Interpolation.IsDiscrete<T>() || t1 <= t0) return k.Value;
        var easing = time.EasingDirection == EasingDirection.FromPrevious ? _sorted[i + 1].Easing : k.Easing;
        double p = easing.Evaluate((ms - t0) / (t1 - t0));
        return Interpolation.Lerp(k.Value, _sorted[i + 1].ValueIn, p);
    }

    private static int UpperBound(double[] a, double v)
    {
        int lo = 0, hi = a.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (a[mid] <= v) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    private void Touch()
    {
        _dirty = true;
        Revision++;
    }

    private void EnsureSorted(ITimeResolver time)
    {
        if (!_dirty && _resolvedVersion == time.Version) return;
        int n = _keyframes.Count;
        var sorted = _keyframes.ToArray();
        var times = new double[n];
        for (int i = 0; i < n; i++) times[i] = time.ToMs(sorted[i].Time);
        // Array.Sort 不稳定, 用索引做次关键字保证同一时刻的关键帧保持添加顺序
        var idx = Enumerable.Range(0, n).ToArray();
        Array.Sort(idx, (a, b) => times[a] != times[b] ? times[a].CompareTo(times[b]) : a.CompareTo(b));
        _sorted = idx.Select(i => sorted[i]).ToArray();
        _times = idx.Select(i => times[i]).ToArray();
        _resolvedVersion = time.Version;
        _dirty = false;
    }

    // ---- IAnimatedProperty (按引用操作关键帧) ----

    Type IAnimatedProperty.ValueType => typeof(T);

    bool IAnimatedProperty.SupportsSplitKeyframes => !Interpolation.IsDiscrete<T>();

    IReadOnlyList<IKeyframe> IAnimatedProperty.KeyframeList => _keyframes;

    object IAnimatedProperty.BoxedInitialValue
    {
        get => InitialValue;
        set => InitialValue = (T)value;
    }

    (IReadOnlyList<IKeyframe> Keyframes, IReadOnlyList<double> Times) IAnimatedProperty.ResolveSorted(ITimeResolver time)
    {
        EnsureSorted(time);
        return (_sorted, _times);
    }

    object IAnimatedProperty.EvaluateBoxed(double ms, ITimeResolver time) => Evaluate(ms, time);

    IKeyframe IAnimatedProperty.CreateKeyframe(TimeRef time, object value, Easing easing) =>
        new Keyframe<T>(time, (T)value, Interpolation.IsDiscrete<T>() ? Easing.Hold : easing);

    void IAnimatedProperty.AddKeyframe(IKeyframe keyframe) => Add((Keyframe<T>)keyframe);

    bool IAnimatedProperty.RemoveKeyframe(IKeyframe keyframe)
    {
        int i = IndexOfReference(keyframe);
        if (i < 0) return false;
        RemoveAt(i);
        return true;
    }

    bool IAnimatedProperty.ReplaceKeyframe(IKeyframe oldKeyframe, IKeyframe newKeyframe)
    {
        int i = IndexOfReference(oldKeyframe);
        if (i < 0) return false;
        Replace(i, (Keyframe<T>)newKeyframe);
        return true;
    }

    int IAnimatedProperty.IndexOfKeyframe(IKeyframe keyframe) => IndexOfReference(keyframe);

    void IAnimatedProperty.InsertKeyframe(int index, IKeyframe keyframe) => Insert(index, (Keyframe<T>)keyframe);

    private int IndexOfReference(IKeyframe keyframe)
    {
        for (int i = 0; i < _keyframes.Count; i++)
            if (ReferenceEquals(_keyframes[i], keyframe)) return i;
        return -1;
    }
}
