using Axphi.Core.Model;
using Axphi.Presentation.Editing;

namespace Axphi.Presentation.Timeline;

/// <summary>
/// 属性行轨道头上的模式开关 (属性名和导航按钮之间的蓝字, 单击切换): 判定线速度行的流速模式和 Hold 尾部,
/// note 锚点行的锚点模式。<see cref="Warn"/>: 用警示的黄色 (官谱表达不了的设置)。
/// </summary>
public readonly record struct HeaderSwitch(HeaderZone Zone, double X, double Width, string Text, bool Warn, double FontSize, string Tooltip);

public sealed partial class TimelineViewModel
{
    /// <summary>note 锚点行的锚点模式开关的宽度 (右边缘同流速模式开关)。</summary>
    public const double NoteAnchorModeWidth = 40;

    /// <summary>note 的锚点属性行 (轨道头上显示锚点模式开关)。</summary>
    public static bool IsNoteAnchorRow(PropertyRow row) => row is { Id: "anchor", NoteOwner: not null };

    /// <summary>这一行轨道头上的模式开关 (从右往左; 没有时为空)。视图按它画, 点击按它判断。</summary>
    public IReadOnlyList<HeaderSwitch> HeaderSwitches(PropertyRow row)
    {
        var l = Layout;
        if (IsSpeedModeRow(row))
        {
            var line = row.Owner!;
            var speed = new HeaderSwitch(HeaderZone.SpeedMode, l.SpeedModeX, HeaderLayout.SpeedModeWidth,
                SpeedModeName(line.SpeedMode), false, 11, "流速模式: 积分 / 实时 (单击切换)");
            if (!ShowsHoldTail(row)) return [speed];
            return [speed, new(HeaderZone.HoldTail, l.HoldTailX, HeaderLayout.HoldTailWidth,
                HoldTailName(line.HoldTail), line.HoldTail == HoldTailMode.Varying, 10, HoldTailTooltip(line.HoldTail))];
        }
        if (IsNoteAnchorRow(row))
        {
            var mode = row.NoteOwner!.AnchorMode;
            return [new(HeaderZone.NoteAnchorMode, l.SpeedModeX + HeaderLayout.SpeedModeWidth - NoteAnchorModeWidth, NoteAnchorModeWidth,
                NoteAnchorModes.ShortName(mode), false, 11, NoteAnchorModes.Tooltip(mode))];
        }
        return [];
    }

    /// <summary>
    /// 切换 note 的锚点模式 (自身 → 落点 → 线中心, 一步撤销)。这个 note 在选中的 note 里时, 选中的 note 一起改成它的下一个模式。
    /// </summary>
    public void CycleNoteAnchorMode(Note note)
    {
        var next = NoteAnchorModes.Next(note.AnchorMode);
        NoteAnchorModes.Apply(Session, Notes.Contains(note) ? Notes.Items.ToList() : [note], next);
    }
}
