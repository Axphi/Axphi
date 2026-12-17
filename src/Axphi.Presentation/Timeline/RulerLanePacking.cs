namespace Axphi.Presentation.Timeline;

/// <summary>
/// 尺子道里的摆放 (同俄罗斯方块, "重力"向上): 母尺在最上面 (不在这里排), 派生尺子挂在它下面。每把尺子是一根横条,
/// 放进它的父尺子 (端点所在的尺子) 下面最高的、放得下的一排; 和已经放好的横条重叠时再往下一排。
/// 先排父尺子再排子尺子 (按 DAG 的深度), 同一深度按开始时间从左到右 (同时开始时长的在前)。首尾正好相接不算重叠。
/// </summary>
public static class RulerLanePacking
{
    /// <summary>每把尺子放在第几排 (0 在最上面, 紧挨着母尺), 和 <paramref name="spans"/> 一一对应。<see cref="double.NaN"/> 的区间放在第 0 排。</summary>
    public static int[] Pack(IReadOnlyList<(double Start, double End)> spans) => Pack(spans, null);

    /// <summary>
    /// 同 <see cref="Pack(IReadOnlyList{ValueTuple{double, double}})"/>, 每把尺子放在它所有父尺子的下面:
    /// <paramref name="parents"/>[i] 是第 i 把尺子的父尺子的下标 (端点在母尺上时不列出, 或者是负数)。
    /// </summary>
    public static int[] Pack(IReadOnlyList<(double Start, double End)> spans, IReadOnlyList<IReadOnlyList<int>>? parents)
    {
        int n = spans.Count;
        var rows = new int[n];
        var depth = new int[n];
        var state = new int[n]; // 0 未算, 1 正在算 (防环), 2 算好
        int Depth(int i)
        {
            if (state[i] == 2) return depth[i];
            if (state[i] == 1) return 0;
            state[i] = 1;
            int d = 0;
            foreach (int p in ParentsOf(i)) d = Math.Max(d, Depth(p) + 1);
            state[i] = 2;
            return depth[i] = d;
        }
        IEnumerable<int> ParentsOf(int i) =>
            parents is null || i >= parents.Count ? [] : parents[i].Where(p => p >= 0 && p < n && p != i);

        var order = Enumerable.Range(0, n)
            .OrderBy(Depth)
            .ThenBy(i => Lo(spans[i]))
            .ThenByDescending(i => Hi(spans[i]) - Lo(spans[i]))
            .ThenBy(i => i)
            .ToArray();
        var placed = new List<List<(double Start, double End)>>();
        foreach (int i in order)
        {
            double s = Lo(spans[i]), e = Hi(spans[i]);
            int row = 0;
            foreach (int p in ParentsOf(i)) row = Math.Max(row, rows[p] + 1);
            while (row < placed.Count && placed[row].Any(p => s < p.End && p.Start < e)) row++;
            while (row >= placed.Count) placed.Add([]);
            placed[row].Add((s, e));
            rows[i] = row;
        }
        return rows;
    }

    private static double Lo((double Start, double End) x) => double.IsNaN(x.Start) || double.IsNaN(x.End) ? 0 : Math.Min(x.Start, x.End);

    private static double Hi((double Start, double End) x) => double.IsNaN(x.Start) || double.IsNaN(x.End) ? 0 : Math.Max(x.Start, x.End);
}
