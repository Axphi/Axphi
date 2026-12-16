using Axphi.Core.Timing;

namespace Axphi.Core.Animation;

/// <summary>不带泛型的关键帧视图, 供时间线、贝塞尔面板等统一操作各种值类型的关键帧。</summary>
public interface IKeyframe
{
    TimeRef Time { get; }
    Easing Easing { get; }
    /// <summary>离开值 (这一时刻及之后的值)。</summary>
    object BoxedValue { get; }

    /// <summary>双向关键帧的进入值 (到达这一时刻之前的值); 普通关键帧为 null。</summary>
    object? BoxedInValue => null;

    /// <summary>是否双向关键帧 (这一时刻瞬间跳变)。</summary>
    bool IsSplit => BoxedInValue is not null;

    IKeyframe WithTime(TimeRef time);
    IKeyframe WithEasing(Easing easing);

    /// <summary>换离开值 (双向关键帧保留进入值)。</summary>
    IKeyframe WithValue(object value);

    /// <summary>换进入值; null 变回普通关键帧。不支持双向的类型原样返回。</summary>
    IKeyframe WithInValue(object? inValue) => this;
}

/// <summary>不带泛型的可动画属性视图。关键帧以引用区分 (记录类型的值相等不代表是同一个关键帧)。</summary>
public interface IAnimatedProperty
{
    Type ValueType { get; }
    bool IsAnimated { get; }
    long Revision { get; }
    IReadOnlyList<IKeyframe> KeyframeList { get; }
    object BoxedInitialValue { get; set; }

    /// <summary>按时间排序后的关键帧及其毫秒时间。</summary>
    (IReadOnlyList<IKeyframe> Keyframes, IReadOnlyList<double> Times) ResolveSorted(ITimeResolver time);

    object EvaluateBoxed(double ms, ITimeResolver time);

    /// <summary>在 <paramref name="ms"/> 处新建关键帧时应取的值 (即该时刻的当前值)。</summary>
    IKeyframe CreateKeyframe(TimeRef time, object value, Easing easing);

    void AddKeyframe(IKeyframe keyframe);
    bool RemoveKeyframe(IKeyframe keyframe);

    /// <summary>按引用替换。</summary>
    bool ReplaceKeyframe(IKeyframe oldKeyframe, IKeyframe newKeyframe);

    /// <summary>按引用查找下标, 找不到返回 -1。</summary>
    int IndexOfKeyframe(IKeyframe keyframe);

    void InsertKeyframe(int index, IKeyframe keyframe);

    /// <summary>关键帧能否是双向的 (离散类型和 BPM 不能)。</summary>
    bool SupportsSplitKeyframes => false;

    /// <summary>把时间换成这个属性允许的形式 (BPM 只允许 B0/T0)。拖动关键帧时对目标时间调用。</summary>
    TimeRef CoerceTime(TimeRef time) => time;
}
