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

    /// <summary>换进入值; null 变回普通关键帧 (进入值的表达式一起去掉)。不支持双向的类型原样返回。</summary>
    IKeyframe WithInValue(object? inValue) => this;

    /// <summary>离开值的表达式 (见 <see cref="Keyframe{T}.ValueExpression"/>); 常量为 null。</summary>
    string? ValueExpression => null;

    /// <summary>双向关键帧进入值的表达式; 常量或普通关键帧为 null。</summary>
    string? InValueExpression => null;

    /// <summary>有值槽带表达式。</summary>
    bool HasExpression => ValueExpression is not null || InValueExpression is not null;

    /// <summary>某个值槽 (<paramref name="inSlot"/>: 进入值) 的表达式。</summary>
    string? ExpressionOf(bool inSlot) => inSlot ? InValueExpression : ValueExpression;

    /// <summary>换某个值槽的表达式 (null 或空白去掉)。不支持关键帧表达式的类型、普通关键帧的进入值槽原样返回。</summary>
    IKeyframe WithExpression(bool inSlot, string? expression) => this;
}

/// <summary>
/// 属性在谱面里的角色: 决定数值的约束 (不透明度 0~1, 合法模式下判定线缩放只能 ±1, 见 <see cref="Model.PropertyRules"/>)
/// 和界面上的单位 (百分比、角度)、坐标写法 (界面可以换成左上角原点、Y 向下的写法, 见 Presentation 的 CoordinateDisplay)。
/// </summary>
public enum PropertyRole
{
    None,
    /// <summary>判定线缩放 (合法模式下只能是 ±1, 即翻转)。</summary>
    LineScale,
    /// <summary>note 缩放 (非法属性)。</summary>
    NoteScale,
    /// <summary>不透明度 (判定线、note), 0~1。</summary>
    Opacity,
    /// <summary>角度 (判定线、note), 逆时针为正。</summary>
    Rotation,
    /// <summary>判定线位置: 没有父线时是世界坐标 (画面中心为原点, Y 向上), 有父线时在父线的局部坐标里。</summary>
    LinePosition,
    /// <summary>锚点 (判定线、note): 自身局部坐标里的偏移。</summary>
    Anchor,
    /// <summary>note 位置: 相对自然下落位置的偏移, 在所属判定线的局部坐标里 (X 沿线, Y 垂直于线、指向 note 来的一侧)。</summary>
    NotePosition,
    /// <summary>判定线流速 (距离 / 时间): 速度 1 时 note 每秒走 <see cref="Scene.SceneMetrics.FlowPerSecond"/> 单位。note 的速度倍率不是它。</summary>
    LineSpeed,
}

/// <summary>不带泛型的可动画属性视图。关键帧以引用区分 (记录类型的值相等不代表是同一个关键帧)。</summary>
public interface IAnimatedProperty
{
    Type ValueType { get; }

    /// <summary>属性的角色 (约束和单位); 普通属性为 <see cref="PropertyRole.None"/>。</summary>
    PropertyRole Role => PropertyRole.None;

    bool IsAnimated { get; }
    long Revision { get; }
    IReadOnlyList<IKeyframe> KeyframeList { get; }
    object BoxedInitialValue { get; set; }

    /// <summary>按时间排序后的关键帧及其毫秒时间。</summary>
    (IReadOnlyList<IKeyframe> Keyframes, IReadOnlyList<double> Times) ResolveSorted(ITimeResolver time);

    object EvaluateBoxed(double ms, ITimeResolver time);

    /// <summary>
    /// 关键帧某个值槽在 <paramref name="ms"/> 处的值: 有表达式 (且已挂接) 时是表达式的结果, 否则是存的常量。
    /// <paramref name="inSlot"/> 为 true 时取进入值 (普通关键帧就是离开值)。
    /// </summary>
    object EvaluateSlotBoxed(IKeyframe keyframe, bool inSlot, double ms, ITimeResolver time) =>
        inSlot ? keyframe.BoxedInValue ?? keyframe.BoxedValue : keyframe.BoxedValue;

    /// <summary>关键帧能否带表达式 (只有连续数值类型: double、Vec2; 离散类型和 BPM 不能)。</summary>
    bool SupportsKeyframeExpressions => false;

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
