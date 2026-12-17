namespace Axphi.Core.Model;

/// <summary>Note 种类。数值与官谱一致。</summary>
public enum NoteKind
{
    Tap = 1,
    Drag = 2,
    Hold = 3,
    Flick = 4,
}

/// <summary>Note 锚点 (变换原点) 的位置。</summary>
public enum NoteAnchorMode
{
    /// <summary>Note 自身中心 (Hold 为判定头的中心)。默认。</summary>
    Self,

    /// <summary>Note 在判定线上的垂直落点。</summary>
    LandingPoint,

    /// <summary>所属判定线的中心。</summary>
    LineCenter,
}

/// <summary>判定线流速的计算方式。</summary>
public enum SpeedMode
{
    /// <summary>实时: note 距离 = 当前速度 × 剩余时间, 速度一变所有 note 立刻整体伸缩。</summary>
    Realtime,

    /// <summary>积分: note 距离 = 速度对时间的积分, 与官谱的 floorPosition 一致。</summary>
    Integral,
}

/// <summary>
/// 实时模式下 Hold 的长度 (尾部) 怎么随流速变化。积分模式不受影响。
/// </summary>
public enum HoldTailMode
{
    /// <summary>
    /// 不变 (默认): 从打击开始按官谱规则 (同积分模式): Hold 的长度 = 打击时刻的 note 速度 × 线速从打击到结束的积分,
    /// 打击前不随流速变化; 按住期间剩下的部分按线的当前速度消耗, 结束时正好消耗完。与导出的官谱一致。
    /// </summary>
    Fixed,

    /// <summary>
    /// 变化: 长度 = 当前流速 × 剩余时间, 跟着当前流速伸缩 (按住期间也是)。
    /// 官谱表达不了, 导出官谱时按 <see cref="Fixed"/> 烘焙并给出提示。
    /// </summary>
    Varying,
}

public enum Difficulty
{
    EZ,
    HD,
    IN,
    AT,
    SP,
    Legacy,
}
