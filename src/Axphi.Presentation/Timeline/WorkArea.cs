using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Presentation.Timeline;

/// <summary>工作区 (循环播放的区间, 存在工程元数据里)。没设置的一端取合成的开头 / 结尾。</summary>
public static class WorkArea
{
    /// <summary>工作区的毫秒区间 (保证 Start ≤ End)。<paramref name="rulers"/>: 按哪份尺子换算 (默认谱面的; 时间线拖动 BPM 关键帧时用冻结的)。</summary>
    public static (double Start, double End) Resolve(Project project, RulerGraph? rulers = null)
    {
        rulers ??= project.Chart.Rulers;
        var m = project.Metadata;
        double duration = rulers.ToMs(project.Chart.Duration);
        double s = m.WorkAreaStart is { } a ? rulers.ToMs(a) : 0;
        double e = m.WorkAreaEnd is { } b ? rulers.ToMs(b) : duration;
        if (!double.IsFinite(s)) s = 0;
        if (!double.IsFinite(e)) e = duration;
        return s <= e ? (s, e) : (e, s);
    }

    /// <summary>工作区起点的 <see cref="TimeRef"/> (没设置时为 T0:0)。</summary>
    public static TimeRef StartRef(Project project) => project.Metadata.WorkAreaStart ?? TimeRef.Ms(0);

    /// <summary>工作区终点的 <see cref="TimeRef"/> (没设置时为合成结尾)。</summary>
    public static TimeRef EndRef(Project project) => project.Metadata.WorkAreaEnd ?? project.Chart.Duration;
}
