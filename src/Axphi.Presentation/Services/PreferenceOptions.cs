// 设置里的选项 (见 UserPreferences), 各处的行为按它们走。
namespace Axphi.Presentation.Services;

/// <summary>设置父级时怎么处理判定线的位置、缩放、旋转。</summary>
public enum ParentingBehavior
{
    /// <summary>保持判定线在画面上不动 (同 AE): 换算成新父级坐标里的数值。</summary>
    KeepPlacement,
    /// <summary>保留数值: 数值不变, 按新父级的坐标解释, 线会跳。</summary>
    KeepValues,
}

/// <summary>
/// 拖动 BPM 关键帧时时间线怎么动 (设置 → 编辑器 → 时间线, 本机)。拖动 BPM 关键帧会改变它前后的速度,
/// 按拍放置的东西 (小节线、拍线、note、其他关键帧) 都会跟着移动。三种方式都是一步撤销, Esc 全部恢复 (包括时间游标)。
/// </summary>
public enum TempoDragMode
{
    /// <summary>
    /// 实时 B (默认): 每次移动都改谱面, 时间线按新的速度画, 时间游标保持在原来的拍上 (跟着小节走);
    /// 关键帧放在"放上去以后它画在鼠标下"的位置。吸附: 每条候选线按"关键帧放在它上面以后它画在哪里"比较。
    /// </summary>
    KeyframeFollowsPointer,

    /// <summary>
    /// 实验功能, 暂不可选 (设置里灰掉, 存过的回到实时 B; 手感不好, 也还没适配尺子)。
    /// 实时 A: 同样实时改、实时画, 游标保持在原来的拍上; 关键帧放在鼠标下 (按当前画出来的网格, 吸附到它), 网格移动后程序把鼠标移到关键帧上。
    /// </summary>
    PointerFollowsKeyframe,

    /// <summary>
    /// 冻结网格: 拖动中时间线按拖动开始时的速度画, 网格不动, 关键帧沿着这个网格移动、吸附; 松开后按新的速度重新排布,
    /// 视图横向滚动让抓着的关键帧留在鼠标下, 时间游标保持在原来的拍上。
    /// </summary>
    FrozenGrid,
}

/// <summary>拖动多个关键帧 (或 note) 时吸附哪一个 (设置 → 编辑器 → 时间线, 本机)。</summary>
public enum GroupDragSnap
{
    /// <summary>只吸附抓着的那个, 其他的等量平移 (默认)。</summary>
    Grabbed,

    /// <summary>谁离吸附点近就吸谁: 整组平移, 让离吸附点最近的那个 (在吸附距离内) 落上去。</summary>
    Nearest,
}
