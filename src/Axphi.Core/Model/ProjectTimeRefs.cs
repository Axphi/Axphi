using Axphi.Core.Animation;
using Axphi.Core.Timing;

namespace Axphi.Core.Model;

/// <summary>
/// 工程里所有时间引用 (<see cref="TimeRef"/>) 的唯一清单: 判断尺子能不能删 (<see cref="Chart.RulerInUse"/>)、
/// 修改尺子时保持位置不变 (<see cref="Editing.EditRulerCommand"/>)、删除尺子时把元数据里的引用挪开 (<see cref="Editing.RemoveRulerCommand"/>)
/// 都从这里取, 加了新的带时间的东西只要在这里加一处。尺子的端点不在这里 (尺子之间的依赖由 <see cref="RulerGraph"/> 管)。
/// </summary>
public static class ProjectTimeRefs
{
    /// <summary>
    /// 谱面里的时间引用 (算"用到了这把尺子", 挡住删除): 合成时长、拍号点、判定线入点 / 出点、note 的时刻和 Hold 尾,
    /// 以及所有动画属性 (<see cref="AnimatedProperties"/>: BPM、判定线和 note 的属性) 的关键帧。
    /// </summary>
    public static IEnumerable<TimeRef> InChart(Chart chart)
    {
        yield return chart.Duration;
        foreach (var m in chart.Meters.Points) yield return m.Time;
        foreach (var line in chart.Lines)
        {
            if (line.Start is { } s) yield return s;
            if (line.End is { } e) yield return e;
            foreach (var note in line.Notes)
            {
                yield return note.HitTime;
                if (note.HoldEnd is { } h) yield return h;
            }
        }
        foreach (var p in AnimatedProperties(chart))
            foreach (var k in p.KeyframeList)
                yield return k.Time;
    }

    /// <summary>谱面里所有的动画属性: BPM, 每条判定线的属性 (<see cref="PropertyCatalog.Line"/>) 和它的 note 的属性 (<see cref="PropertyCatalog.Note"/>)。</summary>
    public static IEnumerable<IAnimatedProperty> AnimatedProperties(Chart chart)
    {
        yield return chart.TempoProperty;
        foreach (var line in chart.Lines)
        {
            foreach (var p in PropertyCatalog.Line) yield return p.Get(line);
            foreach (var note in line.Notes)
                foreach (var p in PropertyCatalog.Note)
                    yield return p.Get(note);
        }
    }

    /// <summary>
    /// 工程元数据里的时间引用: 工作区两端。不算"用到了这把尺子" (它们只是编辑器状态): 删除尺子时改挂到拍子上的同一时刻,
    /// 修改尺子时同谱面里的引用一样保持位置不变。
    /// </summary>
    public static IEnumerable<TimeRef> InMetadata(ProjectMetadata metadata)
    {
        if (metadata.WorkAreaStart is { } s) yield return s;
        if (metadata.WorkAreaEnd is { } e) yield return e;
    }

    /// <summary>元数据里提到的尺子标识: 工作区两端所在的尺子和指定的显示尺 (可能已经不存在)。</summary>
    public static IEnumerable<RulerId> RulerIdsInMetadata(ProjectMetadata metadata) =>
        InMetadata(metadata).Select(t => t.Ruler)
            .Concat((metadata.DisplayRulers ?? []).Where(RulerId.IsValid).Select(v => new RulerId(v)));

    /// <summary>把元数据里的时间引用 (<see cref="InMetadata"/>) 按 <paramref name="map"/> 换掉, 返回换回原样的操作 (撤销用)。</summary>
    public static Action RewriteMetadata(ProjectMetadata metadata, Func<TimeRef, TimeRef> map)
    {
        TimeRef? oldStart = metadata.WorkAreaStart, oldEnd = metadata.WorkAreaEnd;
        metadata.WorkAreaStart = oldStart is { } s ? map(s) : null;
        metadata.WorkAreaEnd = oldEnd is { } e ? map(e) : null;
        return () =>
        {
            metadata.WorkAreaStart = oldStart;
            metadata.WorkAreaEnd = oldEnd;
        };
    }
}
