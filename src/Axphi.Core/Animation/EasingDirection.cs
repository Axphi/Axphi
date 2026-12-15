namespace Axphi.Core.Animation;

/// <summary>关键帧上的缓动作用于哪一段 (谱面级设置)。</summary>
public enum EasingDirection
{
    /// <summary>向后 (默认): 关键帧的缓动决定它到下一个关键帧的那一段。</summary>
    ToNext = 0,

    /// <summary>向前: 关键帧的缓动决定上一个关键帧到它的那一段。</summary>
    FromPrevious = 1,
}
