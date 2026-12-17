namespace Axphi.Presentation.Timeline;

/// <summary>
/// 尺子道里的摆放 (同俄罗斯方块往下落): 每把尺子是一根横条, 按开始时间从左到右 (同时开始时长的在前), 放进最上面一排里放得下的位置;
/// 和已经放好的横条重叠时往下一排落。所以嵌套 / 重叠的尺子一层层往下叠, 一眼能看出哪里重叠。首尾正好相接不算重叠。
/// </summary>
public static class RulerLanePacking
{
    /// <summary>每把尺子放在第几排 (0 在最上面), 和 <paramref name="spans"/> 一一对应。<see cref="double.NaN"/> 的区间放在第 0 排。</summary>
    public static int[] Pack(IReadOnlyList<(double Start, double End)> spans)
    {
        int n = spans.Count;
        var rows = new int[n];
        var order = Enumerable.Range(0, n)
            .OrderBy(i => Lo(spans[i]))
            .ThenByDescending(i => Hi(spans[i]) - Lo(spans[i]))
            .ThenBy(i => i)
            .ToArray();
        var placed = new List<List<(double Start, double End)>>();
        foreach (int i in order)
        {
            double s = Lo(spans[i]), e = Hi(spans[i]);
            int row = 0;
            while (row < placed.Count && placed[row].Any(p => s < p.End && p.Start < e)) row++;
            if (row == placed.Count) placed.Add([]);
            placed[row].Add((s, e));
            rows[i] = row;
        }
        return rows;
    }

    private static double Lo((double Start, double End) x) => double.IsNaN(x.Start) || double.IsNaN(x.End) ? 0 : Math.Min(x.Start, x.End);

    private static double Hi((double Start, double End) x) => double.IsNaN(x.Start) || double.IsNaN(x.End) ? 0 : Math.Max(x.Start, x.End);
}
