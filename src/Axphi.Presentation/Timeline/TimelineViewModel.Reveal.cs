using Axphi.Core.Animation;
using Axphi.Core.Model;
using Axphi.Presentation.Editing;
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
/// 时间线: U / UU 和 A P S R T (同 AE), 以及 N (note 行)。选中的图层 (没选图层时所有图层) 只显示有动画的属性 (UU: 改过的属性), 其他属性隐藏;
/// 再按一次 U 折叠。点小三角展开/折叠会清除这个筛选 (展开后显示全部属性和 note 行)。
/// </summary>
public sealed partial class TimelineViewModel
{
    /// <summary>两次 U 相隔不超过这么多毫秒算作 UU。</summary>
    public const int RevealDoublePressMs = 400;

    /// <summary>
    /// note 行在显示筛选里的 Id (N 键, 同 P 之于位置): 和判定线的属性一起筛选, 展开且没筛选的线也显示 note 行。
    /// U / UU 只筛选属性, 不含 note 行。
    /// </summary>
    public const string NotesRevealId = "notes";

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
    public void RevealProperties(RevealMode mode, bool toggle = true, bool additive = false)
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
                // Shift+U 保留当前可见的行（包括 N 打开的 note 行）；完全展开的线不用筛选。
                if (additive && _expandedLines.Contains(l.Id) && !_revealFilters.ContainsKey(l.Id)) continue;
                var ids = props.Where(d => IsRevealed(d, l, defaults, mode)).Select(d => d.Id).ToHashSet();
                if (additive && _revealFilters.TryGetValue(l.Id, out var shown)) ids.UnionWith(shown);
                _revealFilters[l.Id] = ids;
                if (ids.Count > 0) _expandedLines.Add(l.Id);
                else _expandedLines.Remove(l.Id);
            }
        }
        _rowsDirty = true;
        Invalidate();
    }

    [RelayCommand]
    private void AddAnimatedProperties() => RevealProperties(RevealMode.Animated, toggle: false, additive: true);

    // ================= A / P / S / R / T: 只显示某个属性 =================

    /// <summary>
    /// 菜单 "视图 → 显示属性": 只显示某个属性 (参数是属性 Id), 同 A P S R T。
    /// 快捷键 (A P S R T 和 Shift+键; 速度没有 AE 的键, 可以在快捷键设置里绑定) 直接调用 <see cref="RevealProperty(string, bool)"/>。
    /// </summary>
    [RelayCommand]
    private void ShowOnlyProperty(string? propertyId)
    {
        if (propertyId is not null) RevealProperty(propertyId, additive: false);
    }

    /// <summary>
    /// 对 U 作用的判定线 (选中的; 没选图层时所有判定线) 显示属性 <paramref name="propertyId"/> (同 AE 的 P、Shift+P 等;
    /// <see cref="NotesRevealId"/> 是 note 行, N、Shift+N):
    /// <list type="bullet">
    /// <item>不加 Shift: 只显示这一个属性 (其他属性隐藏); 这些线都已经只显示它时折叠 (再按一次收起)。</item>
    /// <item>Shift (<paramref name="additive"/>): 这些线都已经显示它时把它移出, 否则加入当前显示的属性 (折叠着的线算没有显示任何属性,
    /// 展开且没筛选的线算显示全部属性); 一个都不剩时折叠。</item>
    /// </list>
    /// 和 U 用同一套筛选: 点小三角清除筛选, 再按 U 折叠。
    /// </summary>
    public void RevealProperty(string propertyId, bool additive)
    {
        var all = PropertyCatalog.Visible(PropertyCatalog.Line, Chart.IsIllegalMode).Select(d => d.Id).Append(NotesRevealId).ToList();
        if (!all.Contains(propertyId)) return;
        var targets = RevealTargets();
        if (targets.Count == 0) return;

        IReadOnlySet<string> Shown(JudgeLine l) =>
            !_expandedLines.Contains(l.Id) ? new HashSet<string>()
            : _revealFilters.TryGetValue(l.Id, out var ids) ? ids
            : all.ToHashSet();

        if (additive)
        {
            bool remove = targets.All(l => Shown(l).Contains(propertyId));
            foreach (var l in targets)
            {
                var ids = new HashSet<string>(Shown(l));
                if (remove) ids.Remove(propertyId);
                else ids.Add(propertyId);
                SetRevealed(l, ids);
            }
        }
        else
        {
            bool collapse = targets.All(l => Shown(l) is { Count: 1 } s && s.Contains(propertyId));
            foreach (var l in targets) SetRevealed(l, collapse ? [] : [propertyId]);
        }
        _rowsDirty = true;
        Invalidate();
    }

    /// <summary>判定线只显示 <paramref name="ids"/> 这些属性 (展开并筛选); 为空时折叠, 清除筛选。</summary>
    private void SetRevealed(JudgeLine line, HashSet<string> ids)
    {
        if (ids.Count == 0)
        {
            _revealFilters.Remove(line.Id);
            _expandedLines.Remove(line.Id);
            return;
        }
        _revealFilters[line.Id] = ids;
        _expandedLines.Add(line.Id);
    }

    /// <summary>U 作用的判定线: 选中的 (线组展开成里面的线), 都没选时所有线; 按时间线上的顺序。</summary>
    private List<JudgeLine> RevealTargets()
    {
        var tracks = Chart.Layout.Descendants().OfType<LineTrack>();
        if (Selection.Nodes.Count > 0)
            tracks = tracks.Where(t => Selection.IsSelected(t) || SelectionService.Ancestors(t).Any(Selection.IsSelected));
        return tracks.Select(t => Chart.FindLine(t.LineId)).OfType<JudgeLine>().ToList();
    }

    /// <summary>
    /// 属性是否要显示: 有动画 = 有关键帧或有表达式 (停用的也算, 同 AE); 改过 = 有动画, 或初始值不是默认值
    /// (速度属性的流速模式、Hold 尾部改过也算)。
    /// </summary>
    private static bool IsRevealed(PropertyDescriptor<JudgeLine> d, JudgeLine line, JudgeLine defaults, RevealMode mode)
    {
        var prop = d.Get(line);
        bool animated = prop.IsAnimated || prop is IExpressionTarget t && HasExpression(t);
        if (animated || mode == RevealMode.Animated) return animated;
        if (!Equals(prop.BoxedInitialValue, d.Get(defaults).BoxedInitialValue)) return true;
        return d.Id == "speed" && (line.SpeedMode != defaults.SpeedMode || line.HoldTail != defaults.HoldTail);
    }
}
