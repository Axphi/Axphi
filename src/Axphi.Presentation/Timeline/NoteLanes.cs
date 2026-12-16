namespace Axphi.Presentation.Timeline;

/// <summary>
/// 要分道的一个区间 [<see cref="Start"/>, <see cref="End"/>] (Tap 的 End 等于 Start)。
/// <see cref="Order"/> 是同一时刻开始时的先后 (稳定的身份, 例如 note 在判定线里的下标)。
/// </summary>
public readonly record struct LaneInterval(double Start, double End, long Order);

/// <summary>分到的道: 第 <see cref="Lane"/> 道 (0 在最上面), 共 <see cref="Count"/> 道。不重叠的 note 是 (0, 1), 占满整行。</summary>
public readonly record struct LaneSlot(int Lane, int Count)
{
    public static LaneSlot Full => new(0, 1);
}

/// <summary>
/// 时间线 note 行的分道 (行高固定, 只在重叠处分道):
/// 按时间 (传递地) 重叠的 note 归成一簇, 簇内把行高分成 k 道, k 为簇内同时存在的 note 的最大个数; 不重叠的 note 占满整行。
/// 区间是闭区间: Tap 是 [hit, hit], 同一时刻的两个 note 算重叠, Hold 的结尾和下一个 note 的打击时刻相同时也算。
/// 按 (开始时间, <see cref="LaneInterval.Order"/>) 排序后逐个放进最低的空闲道, 所以一个 note 在第几道只取决于比它先开始的 note:
/// 编辑后面的 note 不会让前面的 note 换道 (簇的道数 k 可能变)。
/// </summary>
public static class NoteLanes
{
    /// <summary>时间比较的容差 (毫秒): 差在这以内算同一时刻。</summary>
    public const double Epsilon = 1e-6;

    /// <summary>给每个区间分道。返回的数组和 <paramref name="items"/> 一一对应。</summary>
    public static LaneSlot[] Layout(IReadOnlyList<LaneInterval> items)
    {
        int n = items.Count;
        var result = new LaneSlot[n];
        if (n == 0) return result;

        var order = new int[n];
        for (int i = 0; i < n; i++) order[i] = i;
        Array.Sort(order, (a, b) =>
        {
            int c = SortKey(items[a].Start).CompareTo(SortKey(items[b].Start));
            if (c != 0) return c;
            c = items[a].Order.CompareTo(items[b].Order);
            return c != 0 ? c : a.CompareTo(b);
        });

        var laneEnds = new List<double>(); // 当前簇里每一道最后一个 note 的结束时间
        int clusterStart = 0;
        double clusterEnd = double.NegativeInfinity;
        for (int pos = 0; pos < n; pos++)
        {
            var it = items[order[pos]];
            double start = SortKey(it.Start);
            double end = double.IsNaN(it.End) ? start : Math.Max(start, it.End);
            if (pos > 0 && !(start <= clusterEnd + Epsilon))
            {
                Finish(clusterStart, pos);
                laneEnds.Clear();
                clusterStart = pos;
                clusterEnd = double.NegativeInfinity;
            }

            // 最低的空闲道: 那一道上的 note 在这个 note 开始之前就结束了 (相同时刻算重叠)
            int lane = 0;
            while (lane < laneEnds.Count && !(laneEnds[lane] < start - Epsilon)) lane++;
            if (lane == laneEnds.Count) laneEnds.Add(end);
            else laneEnds[lane] = end;
            result[order[pos]] = new LaneSlot(lane, 0);
            if (end > clusterEnd) clusterEnd = end;
        }
        Finish(clusterStart, n);
        return result;

        void Finish(int from, int to)
        {
            int count = laneEnds.Count;
            for (int p = from; p < to; p++) result[order[p]] = result[order[p]] with { Count = count };
        }
    }

    /// <summary>NaN 排到最后 (不会和别的 note 重叠)。</summary>
    private static double SortKey(double ms) => double.IsNaN(ms) ? double.PositiveInfinity : ms;

    /// <summary>行里第 <paramref name="lane"/> 道 (共 <paramref name="count"/> 道) 相对行顶的位置和高度。只有一道时就是整行。</summary>
    public static (double Offset, double Height) Band(double rowHeight, int lane, int count)
    {
        if (count <= 1) return (0, rowHeight);
        double h = (rowHeight - 2 * LanePadding) / count;
        return (LanePadding + lane * h, h);
    }

    /// <summary>分道时上下各留的空白。</summary>
    public const double LanePadding = 1;
}
