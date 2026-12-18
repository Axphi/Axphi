namespace Axphi.Core.Timing;

/// <summary>时间线上的一段 [<see cref="StartMs"/>, <see cref="EndMs"/>], 这一段的显示尺是 <see cref="Ruler"/>。</summary>
public readonly record struct DisplaySpan(double StartMs, double EndMs, RulerId Ruler);

/// <summary>显示尺的一个刻度: 时间引用和它的毫秒。</summary>
public readonly record struct DisplayTick(TimeRef Time, double Ms);

/// <summary>
/// 显示尺: 时间线上每个位置用哪把尺子 —— 画哪把尺子的刻度、吸附到哪把尺子的刻度、物体落在哪把尺子的刻度上。
/// <para>
/// 默认是覆盖这一位置的尺子里 DAG 的终点 (嵌套最深的, 没有被同样覆盖这里的别的尺子依赖的那把; 有多把时越后创建的越优先),
/// 没有派生尺子时是母尺 (<see cref="RulerId.Beat"/>)。它的刻度在这一段里代替母尺的刻度, 被盖住的尺子不显示、不吸附、不能落上去。
/// </para>
/// <para>
/// 用户可以指定几把尺子为显示尺 (<paramref name="chosen"/>, 可以有多把, 也可以是母尺): 在指定的尺子的范围里用它,
/// 盖过默认的选择; 几把指定的尺子重叠时按同样的规则 (嵌套最深的, 再按后创建的) 取一把。
/// 两段的交界处 ("悬崖") 不一定是刻度: 只有是这一段显示尺的刻度时才能落上去。
/// </para>
/// BPM 曲线生成的等分尺不是尺子对象, 不参与 (显示优先级最低, 不吸附)。不可见的、退化的 (两端重合) 尺子不参与。
/// </summary>
public sealed class DisplayRulerMap
{
    private readonly RulerGraph _graph;
    private readonly DisplaySpan[] _spans;

    private DisplayRulerMap(RulerGraph graph, DisplaySpan[] spans)
    {
        _graph = graph;
        _spans = spans;
    }

    /// <summary>这张显示尺所属的尺子 (按它换算毫秒)。</summary>
    public RulerGraph Rulers => _graph;

    /// <summary>从 -∞ 到 +∞ 首尾相接的各段, 按时间排序; 相邻两段的显示尺不同。</summary>
    public IReadOnlyList<DisplaySpan> Spans => _spans;

    /// <param name="chosen">用户指定的显示尺 (不存在、不可见的忽略); null 或空表示都用默认的。</param>
    /// <param name="include">
    /// 只用这些派生尺子 (返回 false 的当作不存在, 例如拖动尺子端点时排除它自己和挂在它上面的, 见 <see cref="RulerEdits.LandingTargets"/>); null 表示都用。
    /// </param>
    public static DisplayRulerMap Build(RulerGraph graph, IReadOnlyCollection<RulerId>? chosen = null, Func<Ruler, bool>? include = null)
    {
        var order = new List<Ruler>();
        var range = new Dictionary<RulerId, (double A, double B)>();
        var breaks = new SortedSet<double>();
        foreach (var r in graph.Rulers)
        {
            if (r.Id == RulerId.Beat)
            {
                order.Add(r);
                continue;
            }
            if (r.IsRoot || !r.Visible || r.Segments <= 0 || include is not null && !include(r)) continue;
            double a = graph.ToMs(r.Start), b = graph.ToMs(r.End);
            if (!double.IsFinite(a) || !double.IsFinite(b)) continue;
            if (b < a) (a, b) = (b, a);
            if (!(b - a > 1e-9)) continue;
            order.Add(r);
            range[r.Id] = (a, b);
            breaks.Add(a);
            breaks.Add(b);
        }

        var chosenSet = chosen is null ? new HashSet<RulerId>() : chosen.Where(id => id == RulerId.Beat || range.ContainsKey(id)).ToHashSet();
        var points = breaks.ToArray();
        var spans = new List<DisplaySpan>();
        void Push(double s, double e, RulerId id)
        {
            if (spans.Count > 0 && spans[^1].Ruler == id) spans[^1] = spans[^1] with { EndMs = e };
            else spans.Add(new DisplaySpan(s, e, id));
        }

        if (points.Length == 0)
        {
            Push(double.NegativeInfinity, double.PositiveInfinity, RulerId.Beat);
            return new DisplayRulerMap(graph, spans.ToArray());
        }
        Push(double.NegativeInfinity, points[0], RulerId.Beat);
        for (int i = 0; i + 1 < points.Length; i++)
        {
            double mid = (points[i] + points[i + 1]) / 2;
            var covering = order.Where(r => r.Id == RulerId.Beat || range[r.Id].A <= mid && mid <= range[r.Id].B).ToList();
            var picked = covering.Where(r => chosenSet.Contains(r.Id)).ToList();
            Push(points[i], points[i + 1], Terminal(graph, picked.Count > 0 ? picked : covering));
        }
        Push(points[^1], double.PositiveInfinity, RulerId.Beat);
        return new DisplayRulerMap(graph, spans.ToArray());
    }

    /// <summary>一组 (都覆盖同一位置的) 尺子里 DAG 的终点: 没有被组里别的尺子依赖的那些里最后创建的。</summary>
    private static RulerId Terminal(RulerGraph graph, List<Ruler> set)
    {
        RulerId result = RulerId.Beat;
        foreach (var r in set)
            if (!set.Any(o => o.Id != r.Id && graph.DependsOn(o.Id, r.Id))) result = r.Id;
        return result;
    }

    /// <summary>
    /// <paramref name="ms"/> 所在的段的下标。正好在两段交界处时取后面那段 (例如游标正好在一把尺子的起点上时是这把尺子)。
    /// </summary>
    public int IndexAt(double ms)
    {
        int lo = 0, hi = _spans.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >>> 1;
            if (_spans[mid].StartMs <= ms) lo = mid;
            else hi = mid - 1;
        }
        return lo;
    }

    /// <summary><paramref name="ms"/> 处的显示尺 (交界处取后面那段的)。</summary>
    public RulerId At(double ms) => _spans[IndexAt(ms)].Ruler;

    /// <summary>
    /// <paramref name="ms"/> 前后最近的显示刻度: 从 <paramref name="ms"/> 所在的段往两边找, 每段只取它范围内的刻度,
    /// 直到前后各找到一个 (所在的段的在前面)。母尺的刻度是每拍 <paramref name="beatDivision"/> 份。
    /// <paramref name="include"/> 返回 false 的段 (例如不吸附的尺子) 跳过。
    /// 不处理 BPM=0 的冻结 (那里拍子分不出时刻; 冻结里的落点和冻结结束点见 <see cref="TimePlacement"/>)。
    /// </summary>
    public List<DisplayTick> TicksAround(double ms, int beatDivision, Func<RulerId, bool>? include = null)
    {
        var result = new List<DisplayTick>();
        if (!double.IsFinite(ms)) return result;
        int at = IndexAt(ms);
        bool left = false, right = false;
        Collect(at);
        for (int i = at - 1; i >= 0 && !left; i--) Collect(i);
        for (int i = at + 1; i < _spans.Length && !right; i++) Collect(i);
        return result;

        void Collect(int index)
        {
            var span = _spans[index];
            if (include is not null && !include(span.Ruler)) return;
            foreach (var t in SpanTicksNear(span, ms, beatDivision))
            {
                if (result.Any(x => x.Time == t.Time)) continue;
                result.Add(t);
                if (t.Ms <= ms + 1e-9) left = true;
                if (t.Ms >= ms - 1e-9) right = true;
            }
        }
    }

    /// <summary>一段里离 <paramref name="ms"/> 最近的前后两个刻度 (<paramref name="ms"/> 在段外时是段里离它最近的那个)。</summary>
    private IEnumerable<DisplayTick> SpanTicksNear(DisplaySpan span, double ms, int beatDivision)
    {
        const double eps = 1e-6;
        double Local(double t) => span.Ruler == RulerId.Beat
            ? _graph.ToLocal(RulerId.Beat, t) * Math.Max(1, beatDivision)
            : _graph.ToLocal(span.Ruler, t);
        TimeRef Tick(double k) => span.Ruler == RulerId.Beat ? TimeRef.Beat(k / Math.Max(1, beatDivision)) : new TimeRef(span.Ruler, k);

        double kMin = double.IsNegativeInfinity(span.StartMs) ? double.NegativeInfinity : Math.Ceiling(Local(span.StartMs) - eps);
        double kMax = double.IsPositiveInfinity(span.EndMs) ? double.PositiveInfinity : Math.Floor(Local(span.EndMs) + eps);
        if (span.Ruler != RulerId.Beat && _graph.Find(span.Ruler) is { } r)
        {
            kMin = Math.Max(kMin, 0);
            kMax = Math.Min(kMax, _graph.MaxLocal(r.Id));
        }
        if (!(kMin <= kMax)) yield break;
        double l = Local(ms);
        if (!double.IsFinite(l)) yield break;
        double lo = Math.Clamp(Math.Floor(l + eps), kMin, kMax), hi = Math.Clamp(Math.Ceiling(l - eps), kMin, kMax);
        // BPM=0 冻结里拍子不前进: 刻度落在冻结起点上, 可能在 ms 前面; 往后再取一格, 保证后面也有刻度
        if (hi + 1 <= kMax && _graph.ToMs(Tick(hi)) < ms - 1e-9) hi++;
        foreach (double k in lo == hi ? new[] { lo } : new[] { lo, hi })
        {
            var t = Tick(k);
            double tm = _graph.ToMs(t);
            if (double.IsFinite(tm)) yield return new DisplayTick(t, tm);
        }
    }

    /// <summary>
    /// 一段里 [<paramref name="fromMs"/>, <paramref name="toMs"/>] 内的全部刻度 (画刻度用), 最多 <paramref name="max"/> 个 (超过时返回 null: 太密)。
    /// </summary>
    public List<DisplayTick>? TicksIn(DisplaySpan span, double fromMs, double toMs, int beatDivision, int max = 4000)
    {
        const double eps = 1e-6;
        double a = Math.Max(fromMs, span.StartMs), b = Math.Min(toMs, span.EndMs);
        var result = new List<DisplayTick>();
        if (!(b >= a)) return result;
        int div = Math.Max(1, beatDivision);
        double Local(double t) => span.Ruler == RulerId.Beat ? _graph.ToLocal(RulerId.Beat, t) * div : _graph.ToLocal(span.Ruler, t);
        double k0 = Math.Ceiling(Local(a) - eps), k1 = Math.Floor(Local(b) + eps);
        if (span.Ruler != RulerId.Beat && _graph.Find(span.Ruler) is { } r)
        {
            k0 = Math.Max(k0, 0);
            k1 = Math.Min(k1, _graph.MaxLocal(r.Id));
        }
        if (!double.IsFinite(k0) || !double.IsFinite(k1)) return result;
        if (k1 - k0 + 1 > max) return null;
        for (double k = k0; k <= k1; k++)
        {
            var t = span.Ruler == RulerId.Beat ? TimeRef.Beat(k / div) : new TimeRef(span.Ruler, k);
            double tm = _graph.ToMs(t);
            if (double.IsFinite(tm)) result.Add(new DisplayTick(t, tm));
        }
        return result;
    }
}
