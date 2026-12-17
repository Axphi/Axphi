namespace Axphi.Presentation.Timeline;

/// <summary>
/// note 行上画成一个图形的一簇 note: 同一道 (<see cref="BandOffset"/>, <see cref="BandHeight"/>) 里, 从 <see cref="AnchorMs"/>
/// (簇里最早的 note) 起不到一个菱形宽度以内的 note。整簇画在 <see cref="AnchorMs"/> 处; 两个以上时画成错开叠放的两个菱形,
/// 旁边放得下时标出个数 (悬停的 "×N" 是同一个数)。<see cref="Members"/> 是 note 行区间 (<see cref="TimelineViewModel.NoteSpansOf"/>) 的下标, 按时间先后。
/// </summary>
public sealed record NoteCluster(double AnchorMs, double BandOffset, double BandHeight, double Scale, int[] Members)
{
    public int Count => Members.Length;

    /// <summary>菱形的宽 (= 高, 像素)。</summary>
    public double DiamondSize => NoteClusters.DiamondSize * Scale;

    /// <summary>叠放时后面那个菱形向右上错开多少像素。</summary>
    public double StackOffset => Count >= 2 ? NoteClusters.StackOffset * Scale : 0;
}

/// <summary>
/// note 行的"簇": 决定哪些 note 叠成一个图形。绘制 (菱形、个数标签)、命中、悬停的 "×N"、单击 / Alt+单击轮流选中都用这一份结果,
/// 所以标签上的数和悬停显示的数永远一样。
/// <list type="bullet">
/// <item>只在同一道里归簇 (分道显示时每道单独算; 不分道或收起的簇都是整行)。</item>
/// <item>按时间从左到右: 第一个还没归簇的 note 开一簇, 和它相距不到一个菱形宽度 (当前缩放下) 的 note 都归进来; 之后的 note 开下一簇。
/// 这样每簇的宽度有上限 (缩小后一长串密集的 note 不会连成一个), 相邻两簇画出来的菱形也不会重叠。</item>
/// </list>
/// </summary>
public static class NoteClusters
{
    /// <summary>note 菱形的宽 / 高 (像素, 缩放为 1 时)。</summary>
    public const double DiamondSize = 11;

    /// <summary>两个以上的簇画成两个菱形, 后面那个向右上错开的距离 (像素, 缩放为 1 时)。</summary>
    public const double StackOffset = 3;

    /// <summary>
    /// 归簇。<paramref name="spans"/> 按打击时间排序 (同 <see cref="TimelineViewModel.NoteSpansOf"/>), <paramref name="rowHeight"/> 决定分道的位置和菱形大小,
    /// <paramref name="pxPerMs"/> 是当前缩放。返回的簇按 <see cref="NoteCluster.AnchorMs"/> 排序 (同一时刻按道从上到下)。
    /// </summary>
    public static NoteCluster[] Build(IReadOnlyList<NoteSpan> spans, double rowHeight, double pxPerMs)
    {
        var result = new List<NoteCluster>();
        if (spans.Count == 0 || !(pxPerMs > 0)) return [];
        // 每道正在收集的簇
        var open = new Dictionary<(double Offset, double Height), (double Anchor, double Scale, List<int> Members)>();
        for (int i = 0; i < spans.Count; i++)
        {
            var s = spans[i];
            var (off, h) = NoteLanes.Band(rowHeight, s.Lane, s.LaneCount);
            double scale = ScaleOf(rowHeight, s);
            double reachMs = DiamondSize * scale / pxPerMs;
            var key = (off, h);
            if (open.TryGetValue(key, out var c) && s.HitMs - c.Anchor < reachMs)
            {
                c.Members.Add(i);
                continue;
            }
            if (open.TryGetValue(key, out c)) result.Add(new NoteCluster(c.Anchor, off, h, c.Scale, c.Members.ToArray()));
            open[key] = (s.HitMs, scale, [i]);
        }
        foreach (var ((off, h), c) in open) result.Add(new NoteCluster(c.Anchor, off, h, c.Scale, c.Members.ToArray()));
        // 稳定排序 (List.Sort 不稳定): 按开始时间, 同一时刻按道, 再按第一个成员
        return result.OrderBy(c => c.AnchorMs).ThenBy(c => c.BandOffset).ThenBy(c => c.Members[0]).ToArray();
    }

    /// <summary>note 图形的缩放: 整行 (不分道或收起) 为 1; 分道时按道高缩小 (最小 0.3, 最大 1)。</summary>
    public static double ScaleOf(double rowHeight, in NoteSpan s)
    {
        if (s.LaneCount <= 1 || NoteLanes.IsCollapsed(rowHeight, s.LaneCount)) return 1;
        var (_, h) = NoteLanes.Band(rowHeight, s.Lane, s.LaneCount);
        return Math.Clamp(h / DiamondSize, 0.3, 1);
    }

    /// <summary>第一个 <see cref="NoteCluster.AnchorMs"/> 不小于 <paramref name="ms"/> 的簇的下标。</summary>
    public static int LowerBound(NoteCluster[] clusters, double ms)
    {
        int lo = 0, hi = clusters.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (clusters[mid].AnchorMs < ms) lo = mid + 1; else hi = mid;
        }
        return lo;
    }
}
