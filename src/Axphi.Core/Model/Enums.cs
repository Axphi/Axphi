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

public enum Difficulty
{
    EZ,
    HD,
    IN,
    AT,
    SP,
    Legacy,
}
