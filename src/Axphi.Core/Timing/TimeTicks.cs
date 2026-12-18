namespace Axphi.Core.Timing;

/// <summary>
/// 时间引用是否落在它的尺子的刻度上 (离散点上): 一切位置平时都落在刻度上 (见 <see cref="TimePlacement"/>),
/// 不在刻度上的 (例如删除尺子时改挂到母尺上的三连音刻度) 时间是准确的, 但不能再通过放置得到, 问题栏里给出警告。
/// </summary>
public static class TimeTicks
{
    /// <summary>判断用的容差 (局部坐标里)。</summary>
    public const double Tolerance = 1e-6;

    /// <summary>
    /// <paramref name="time"/> 落在刻度上: 母尺 B0 是最小单位 (每拍 <see cref="TimePlacement.UnitsPerBeat"/> 份),
    /// 毫秒根 T0 和自由尺是整毫秒, 等分尺是整数格。尺子不存在时算在刻度上 (不归这里管)。
    /// </summary>
    public static bool IsOnTick(TimeRef time, RulerGraph rulers)
    {
        double local = time.Ruler == RulerId.Beat ? time.Local * TimePlacement.UnitsPerBeat : time.Local;
        if (!double.IsFinite(local)) return false;
        if (time.Ruler != RulerId.Beat && time.Ruler != RulerId.Time && !rulers.Contains(time.Ruler)) return true;
        return Math.Abs(local - Math.Round(local)) < Tolerance;
    }
}
