namespace Axphi.Core.Timing;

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

/// <summary>
/// 尺子道的排法 (不可变): 所有派生尺子 (按添加顺序) 和各自所在的排 (见 <see cref="RulerLanePacking"/>, 挂在父尺子下面);
/// 母尺在第 <see cref="MotherRow"/> 排。<see cref="AttachRow"/>: 尺子的端点挂在哪一排的尺子上
/// (不是正上方一排时, 那只脚是"悬空"的, 见 <see cref="IsHanging"/>)。
/// </summary>
public sealed class RulerLaneLayout
{
    /// <summary>母尺所在的排 (派生尺子从第 0 排起排在它下面)。</summary>
    public const int MotherRow = -1;

    private readonly Dictionary<RulerId, int> _rowOf = [];

    private RulerLaneLayout(long version, int count, Ruler[] rulers, int[] rows)
    {
        Version = version;
        Count = count;
        Rulers = rulers;
        Rows = rows;
        RowCount = rows.Length == 0 ? 0 : rows.Max() + 1;
        for (int i = 0; i < rulers.Length; i++) _rowOf.TryAdd(rulers[i].Id, rows[i]);
    }

    /// <summary>排的时候尺子图的版本号和尺子把数 (含母尺), 见 <see cref="IsCurrentFor"/>。</summary>
    public long Version { get; }

    public int Count { get; }

    /// <summary>派生尺子 (按添加顺序)。</summary>
    public IReadOnlyList<Ruler> Rulers { get; }

    /// <summary>每把派生尺子所在的排, 和 <see cref="Rulers"/> 一一对应。</summary>
    public IReadOnlyList<int> Rows { get; }

    /// <summary>派生尺子一共占几排。</summary>
    public int RowCount { get; }

    /// <summary>按尺子图现在的样子排。</summary>
    public static RulerLaneLayout Of(RulerGraph graph)
    {
        var rulers = graph.Rulers.Where(r => !r.IsRoot).ToArray();
        var index = new Dictionary<RulerId, int>();
        for (int i = 0; i < rulers.Length; i++) index[rulers[i].Id] = i;
        var spans = rulers.Select(r => (graph.ToMs(r.Start), graph.ToMs(r.End))).ToArray();
        var parents = rulers.Select(r => (IReadOnlyList<int>)new[] { r.Start.Ruler, r.End.Ruler }
            .Select(id => index.GetValueOrDefault(id, -1)).Where(p => p >= 0).Distinct().ToArray()).ToArray();
        return new RulerLaneLayout(graph.Version, graph.Rulers.Count(), rulers, RulerLanePacking.Pack(spans, parents));
    }

    /// <summary>尺子图从排的时候起没有变过 (版本号和尺子把数都相同)。</summary>
    public bool IsCurrentFor(RulerGraph graph) => Version == graph.Version && Count == graph.Rulers.Count();

    /// <summary>派生尺子所在的排 (不在尺子道里时为 null)。</summary>
    public int? RowOf(RulerId id) => _rowOf.TryGetValue(id, out int row) ? row : null;

    /// <summary>端点 <paramref name="end"/> 所在的尺子在哪一排: 母尺 (或不在尺子道里的尺子) 是 <see cref="MotherRow"/>。</summary>
    public int AttachRow(TimeRef end) => end.Ruler.IsRoot ? MotherRow : RowOf(end.Ruler) ?? MotherRow;

    /// <summary>第 <paramref name="row"/> 排的尺子的端点 <paramref name="end"/> 是"悬空"的: 它所在的尺子不在正上方一排。</summary>
    public bool IsHanging(int row, TimeRef end) => AttachRow(end) != row - 1;
}
