using Axphi.Core.Animation;
using Axphi.Core.Model;

namespace Axphi.Presentation.Timeline;

/// <summary>时间线: 跳到某个属性 (问题栏点一条问题时用): 展开到能看见它的属性行, 滚到它。</summary>
public sealed partial class TimelineViewModel
{
    /// <summary>
    /// 让属性 <paramref name="property"/> 的行出现并滚进可见区域, 返回这一行 (属性已不在谱面里时为 null)。不改选择。
    /// <list type="bullet">
    /// <item>BPM (<paramref name="line"/> 为 null): 展开音频行。</item>
    /// <item>判定线的属性: 展开所在的线组和判定线; 按 U 筛选过属性的线把这个属性 (<paramref name="propertyId"/>) 加进筛选。</item>
    /// <item>note 的属性: 展开所在的线组, 让这个 note 的属性显示在 note 行下面 (同恰好选中它时) 并展开 note 行。</item>
    /// </list>
    /// 竖直方向滚到属性行 (有表达式行时连同表达式行)。
    /// </summary>
    public PropertyRow? RevealPropertyRow(IAnimatedProperty property, JudgeLine? line, Note? note, string? propertyId)
    {
        if (line is null)
        {
            ExpandAudio();
        }
        else
        {
            if (Chart.Layout.FindTrack(line.Id) is { } track)
                for (var g = track.Parent; g is not null && !ReferenceEquals(g, Chart.Layout); g = g.Parent)
                    g.IsExpanded = true;
            if (note is null)
            {
                ExpandLine(line, propertyId);
            }
            else if (line.IndexOfNote(note) >= 0)
            {
                _propertiesNote = note;
                _noteRowsExpanded = true;
            }
        }
        _rowsDirty = true;
        Session.NotifyViewStateChanged();
        if (PropertyRowOf(property) is not { } row) return null;
        double bottom = ExpressionRowOf(property) is { } er ? er.Bottom : row.Bottom;
        ScrollIntoView(row.Top, bottom);
        Invalidate();
        return row;
    }
}
