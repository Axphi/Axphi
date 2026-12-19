using Axphi.Core.Timing;

namespace Axphi.Core.Animation;

/// <summary>
/// 把谱面的 <see cref="TempoMap"/> 包装成可动画属性, 让时间线的 BPM 图层直接复用关键帧的选择、拖动、删除和数值编辑。
/// <list type="bullet">
/// <item>值是 BPM (非负)。新建的关键帧默认定格，横幅内插入时沿用原段设置; 缓动可以改 (缓动面板), 不是定格时到下一个关键帧之间是 BPM 曲线 (按阶梯生效, 见 <see cref="TempoCurve"/>)。</item>
/// <item>没有关键帧时改的是初始 BPM; 第一个关键帧之前也是初始 BPM (与普通属性不同)。</item>
/// <item>关键帧只能在 B0 / T0 上: 其他尺子上的时间会被换成 B0 (见 <see cref="CoerceTime"/>)。</item>
/// </list>
/// </summary>
public sealed class TempoProperty(TempoMap tempo, ITimeResolver time) : IAnimatedProperty
{
    public TempoMap Tempo { get; } = tempo;

    public Type ValueType => typeof(double);

    public bool IsAnimated => Tempo.Keyframes.Count > 0;

    public long Revision => Tempo.Version;

    public IReadOnlyList<IKeyframe> KeyframeList => Tempo.Keyframes;

    public object BoxedInitialValue
    {
        get => Tempo.InitialBpm;
        set => Tempo.InitialBpm = ClampBpm(Convert.ToDouble(value));
    }

    public (IReadOnlyList<IKeyframe> Keyframes, IReadOnlyList<double> Times) ResolveSorted(ITimeResolver resolver)
    {
        var sorted = Tempo.Keyframes.Select(k => (Keyframe: (IKeyframe)k, Ms: resolver.ToMs(k.Time)))
            .OrderBy(p => p.Ms).ToList();
        return (sorted.Select(p => p.Keyframe).ToList(), sorted.Select(p => p.Ms).ToList());
    }

    public object EvaluateBoxed(double ms, ITimeResolver resolver) => Tempo.CurveAtMs(ms);

    public IKeyframe CreateKeyframe(TimeRef t, object value, Easing easing)
    {
        var key = new TempoKeyframe(CoerceTime(t), ClampBpm(Convert.ToDouble(value)));
        double ms = time.ToMs(key.Time);
        var segment = Tempo.Ramps.FirstOrDefault(r => r.StartMs < ms && ms < r.EndMs);
        if (segment == null) return key;
        var left = segment.From;
        return key with { Basis = left.Basis, Easing = left.Easing, Steps = left.Steps, Blend = left.Blend };
    }

    /// <summary>派生尺落回母尺。冻结里拍数不可逆，必须保留毫秒落点。</summary>
    public TimeRef CoerceTime(TimeRef t)
    {
        if (t.Ruler.IsRoot) return t;
        return time is RulerGraph graph ? graph.ToRootRef(t) : TimeRef.Beat(time.ToBeat(t));
    }

    public void AddKeyframe(IKeyframe keyframe) => Tempo.AddKeyframe(Cast(keyframe));

    public bool RemoveKeyframe(IKeyframe keyframe) => keyframe is TempoKeyframe k && Tempo.RemoveKeyframe(k);

    public bool ReplaceKeyframe(IKeyframe oldKeyframe, IKeyframe newKeyframe)
    {
        if (oldKeyframe is not TempoKeyframe old) return false;
        int i = Tempo.IndexOf(old);
        if (i < 0) return false;
        Tempo.ReplaceKeyframe(i, Cast(newKeyframe));
        return true;
    }

    public int IndexOfKeyframe(IKeyframe keyframe) => keyframe is TempoKeyframe k ? Tempo.IndexOf(k) : -1;

    public void InsertKeyframe(int index, IKeyframe keyframe) => Tempo.InsertKeyframe(index, Cast(keyframe));

    /// <summary>关键帧按引用存取, 这里不能换成新对象: 时间不在 B0/T0 上由 <see cref="TempoMap"/> 报错, 调用方先 <see cref="CoerceTime"/>。</summary>
    private static TempoKeyframe Cast(IKeyframe k) =>
        k as TempoKeyframe ?? throw new ArgumentException("不是 BPM 关键帧。", nameof(k));

    private static double ClampBpm(double bpm) => double.IsFinite(bpm) ? Math.Clamp(bpm, 0, 100000) : 120;
}
