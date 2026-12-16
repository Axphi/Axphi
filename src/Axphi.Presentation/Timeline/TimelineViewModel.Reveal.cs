using Axphi.Core.Animation;
using Axphi.Core.Model;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.Timeline;

/// <summary>按 U 显示的属性。</summary>
public enum RevealMode
{
    /// <summary>U: 有动画的属性 (有关键帧或表达式)。</summary>
    Animated,

    /// <summary>UU (快速按两次): 改过的属性 (有动画, 或值不是默认值)。</summary>
    Modified,
}

/// <summary>
/// 时间线: U / UU (同 AE)。选中的图层 (没选图层时所有图层) 只显示有动画的属性 (UU: 改过的属性), 其他属性隐藏;
/// 再按一次 U 折叠。点小三角展开/折叠会清除这个筛选 (展开后显示全部属性)。
/// </summary>
public sealed partial class TimelineViewModel
{
    /// <summary>两次 U 相隔不超过这么多毫秒算作 UU。</summary>
    public const int RevealDoublePressMs = 400;

    /// <summary>判定线 Id → 按 U 显示的属性 Id (空集合表示按 U 时没有可显示的属性, 折叠着)。</summary>
    private readonly Dictionary<string, HashSet<string>> _revealFilters = [];

    private long _lastRevealTick = long.MinValue / 2;

    /// <summary>当前时刻 (毫秒), 用来识别 UU。测试里替换。</summary>
    internal Func<long> RevealClock { get; set; } = () => Environment.TickCount64;

    /// <summary>这条线是否处于 U 筛选状态 (只显示部分属性)。</summary>
    public bool IsRevealFiltered(JudgeLine line) => _revealFilters.ContainsKey(line.Id);

    /// <summary>判定线展开时显示的属性: 按 U 筛选过的只显示筛选出来的。</summary>
    private bool IsPropertyShown(JudgeLine line, string propertyId) =>
        !_revealFilters.TryGetValue(line.Id, out var ids) || ids.Contains(propertyId);

    /// <summary>U 键: 快速按两次 (UU) 显示改过的属性, 否则显示有动画的属性 (已经在 U 筛选状态时折叠)。</summary>
    [RelayCommand]
    private void RevealAnimatedProperties()
    {
        long now = RevealClock();
        bool twice = now - _lastRevealTick <= RevealDoublePressMs;
        // 第二下用掉后重新计时, 第三下算新的一次
        _lastRevealTick = twice ? long.MinValue / 2 : now;
        RevealProperties(twice ? RevealMode.Modified : RevealMode.Animated, toggle: !twice);
    }

    /// <summary>
    /// 对选中的图层 (选中线组时为组里的判定线; 没选图层时所有判定线) 只显示 <paramref name="mode"/> 的属性。
    /// <paramref name="toggle"/> 为 true 且这些线都已处于筛选状态时改为折叠 (再按一次 U 收起, 同 AE)。
    /// 没有可显示属性的线折叠。
    /// </summary>
    public void RevealProperties(RevealMode mode, bool toggle = true)
    {
        var targets = RevealTargets();
        if (targets.Count == 0) return;
        if (toggle && targets.All(l => _revealFilters.ContainsKey(l.Id)))
        {
            foreach (var l in targets)
            {
                _revealFilters.Remove(l.Id);
                _expandedLines.Remove(l.Id);
            }
        }
        else
        {
            var props = PropertyCatalog.Visible(PropertyCatalog.Line, Chart.IsIllegalMode).ToList();
            var defaults = new JudgeLine();
            foreach (var l in targets)
            {
                var ids = props.Where(d => IsRevealed(d, l, defaults, mode)).Select(d => d.Id).ToHashSet();
                _revealFilters[l.Id] = ids;
                if (ids.Count > 0) _expandedLines.Add(l.Id);
                else _expandedLines.Remove(l.Id);
            }
        }
        _rowsDirty = true;
        Session.NotifyViewStateChanged();
        Invalidate();
    }

    /// <summary>U 作用的判定线: 选中的 (线组展开成里面的线), 都没选时所有线; 按时间线上的顺序。</summary>
    private List<JudgeLine> RevealTargets()
    {
        var tracks = Chart.Layout.Descendants().OfType<LineTrack>();
        if (_selectedNodes.Count > 0)
            tracks = tracks.Where(t => _selectedNodes.Contains(t) || Ancestors(t).Any(_selectedNodes.Contains));
        return tracks.Select(t => Chart.FindLine(t.LineId)).OfType<JudgeLine>().ToList();
    }

    /// <summary>
    /// 属性是否要显示: 有动画 = 有关键帧或有表达式 (停用的也算, 同 AE); 改过 = 有动画, 或初始值不是默认值
    /// (速度属性的流速模式改过也算)。
    /// </summary>
    private static bool IsRevealed(PropertyDescriptor<JudgeLine> d, JudgeLine line, JudgeLine defaults, RevealMode mode)
    {
        var prop = d.Get(line);
        bool animated = prop.IsAnimated || prop is IExpressionTarget t && HasExpression(t);
        if (animated || mode == RevealMode.Animated) return animated;
        if (!Equals(prop.BoxedInitialValue, d.Get(defaults).BoxedInitialValue)) return true;
        return d.Id == "speed" && line.SpeedMode != defaults.SpeedMode;
    }
}
