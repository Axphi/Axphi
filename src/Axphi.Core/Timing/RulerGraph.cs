namespace Axphi.Core.Timing;

/// <summary>把 <see cref="TimeRef"/> 解析成毫秒。<see cref="Version"/> 变化意味着之前的解析结果可能失效。</summary>
public interface ITimeResolver
{
    long Version { get; }

    /// <summary>关键帧缓动作用的方向 (谱面级的求值约定, 改变时 <see cref="Version"/> 也会变)。</summary>
    Axphi.Core.Animation.EasingDirection EasingDirection => Axphi.Core.Animation.EasingDirection.ToNext;
    double ToMs(TimeRef time);
    double ToBeat(TimeRef time);
}

/// <summary>
/// 尺子依赖图 (DAG)。负责: 拓扑求值并缓存每把尺子端点的 (毫秒, 拍),
/// 拒绝循环依赖, 拒绝删除仍被引用的尺子, 查询"改它会影响谁"。
/// <para>尺子数量通常是几十把, 任何修改后整体按拓扑序重算一次 (微秒级), 比逐边失效简单且不易出错。</para>
/// </summary>
public sealed class RulerGraph : ITimeResolver
{
    private readonly TempoMap _tempo;
    private readonly Dictionary<RulerId, Ruler> _rulers = new();
    private readonly List<RulerId> _order = []; // 插入顺序, 用于界面展示
    private readonly Dictionary<RulerId, Endpoints> _cache = new();
    private long _ownVersion;
    private long _resolvedVersion = -1;

    private readonly record struct Point(double Ms, double Beat);
    private readonly record struct Endpoints(Point Start, Point End);

    public RulerGraph(TempoMap tempo)
    {
        _tempo = tempo;
        AddUnchecked(Ruler.BeatRoot);
        AddUnchecked(Ruler.TimeRoot);
    }

    public TempoMap Tempo => _tempo;

    /// <summary>
    /// 现在的时间映射的副本: BPM 表的副本 (<see cref="TempoMap.Snapshot"/>) 和同样的尺子、缓动方向, 之后对谱面的修改不影响它。
    /// 时间线拖动 BPM 关键帧时按它画, 网格不动。<see cref="Version"/> 与现在相同: 映射相同, 按版本号的缓存可以共用;
    /// 原来的这一份之后只会递增, 不会再和它相同。
    /// </summary>
    public RulerGraph Snapshot()
    {
        var copy = new RulerGraph(_tempo.Snapshot()) { _ownVersion = _ownVersion, _easingDirection = _easingDirection, _nextIdNumber = _nextIdNumber };
        copy._rulers.Clear();
        copy._order.Clear();
        foreach (var id in _order) copy.AddUnchecked(_rulers[id]);
        return copy;
    }

    public long Version => _ownVersion + _tempo.Version;

    private Axphi.Core.Animation.EasingDirection _easingDirection;

    /// <summary>关键帧缓动作用的方向。改变后所有求值缓存失效 (Version 递增)。</summary>
    public Axphi.Core.Animation.EasingDirection EasingDirection
    {
        get => _easingDirection;
        set
        {
            if (_easingDirection == value) return;
            _easingDirection = value;
            _ownVersion++;
        }
    }

    /// <summary>所有尺子 (含两把根尺子), 按添加顺序。</summary>
    public IEnumerable<Ruler> Rulers => _order.Select(id => _rulers[id]);

    public Ruler? Find(RulerId id) => _rulers.GetValueOrDefault(id);

    public bool Contains(RulerId id) => _rulers.ContainsKey(id);

    /// <summary>
    /// 新尺子的标识 R1, R2, ... 的下一个编号: 只增不减 —— 删掉 (或撤销添加) 的尺子的标识不会再给新尺子,
    /// 按标识记住的东西 (显示尺的选择、工作区端点、颜色) 不会张冠李戴。加入 R<i>n</i> 时推到 n + 1 以后;
    /// 存在文件里 (见 <see cref="IO.AxpFile"/>), 读进来以后同样不会退回去。
    /// </summary>
    public int NextIdNumber
    {
        get => _nextIdNumber;
        set => _nextIdNumber = Math.Max(_nextIdNumber, value);
    }

    private int _nextIdNumber = 1;

    /// <summary>
    /// 下一把新尺子的标识 (R<i>n</i>, 见 <see cref="NextIdNumber"/>); 一次加几把时第 <paramref name="offset"/> 把 (从 0 起) 用
    /// <c>NextFreeId(offset)</c>。只是查看, 加入 (<see cref="Add"/>) 时才占用。
    /// </summary>
    public RulerId NextFreeId(int offset = 0) => new("R" + (_nextIdNumber + offset));

    /// <summary>别处还记着的标识 (例如工程元数据里的显示尺): 以后的新尺子不用它。不是 R<i>n</i> 形式的忽略。</summary>
    public void ReserveId(RulerId id)
    {
        if (IdNumber(id) is { } n) NextIdNumber = n + 1;
    }

    /// <summary>标识 R<i>n</i> 的编号 n; 别的形式返回 null。</summary>
    public static int? IdNumber(RulerId id)
    {
        string v = id.Value;
        return v.Length > 1 && v[0] == 'R' && int.TryParse(v.AsSpan(1), System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out int n) && n > 0 ? n : null;
    }

    public void Add(Ruler ruler) => Insert(_order.Count, ruler);

    /// <summary>
    /// 把尺子加在添加顺序的第 <paramref name="index"/> 位 (撤销删除时放回原处: 显示尺"后创建的优先"和尺子道的排法都看这个顺序)。
    /// </summary>
    public void Insert(int index, Ruler ruler)
    {
        if (_rulers.ContainsKey(ruler.Id))
            throw new InvalidOperationException($"尺子 {ruler.Id} 已存在。");
        if (Validate(ruler) is { } error) throw new InvalidOperationException(error);
        _rulers[ruler.Id] = ruler;
        _order.Insert(Math.Clamp(index, 0, _order.Count), ruler.Id);
        ReserveId(ruler.Id);
        _ownVersion++;
    }

    /// <summary>尺子在添加顺序里的位置 (含两把根尺子); 不存在时为 -1。</summary>
    public int IndexOf(RulerId id) => _order.IndexOf(id);

    /// <summary>用同标识的新定义替换。根尺子只能改名称/显隐/吸附。</summary>
    public void Replace(Ruler ruler)
    {
        if (!_rulers.TryGetValue(ruler.Id, out var old))
            throw new InvalidOperationException($"尺子 {ruler.Id} 不存在。");
        if (ruler.IsRoot)
        {
            var root = ruler.Id == RulerId.Beat ? Ruler.BeatRoot : Ruler.TimeRoot;
            ruler = root with { Name = ruler.Name, Visible = ruler.Visible, SnapEnabled = ruler.SnapEnabled };
        }
        else if (Validate(ruler) is { } error) throw new InvalidOperationException(error);

        _rulers[ruler.Id] = ruler;
        // 显隐、吸附也算: 按版本号缓存的东西 (例如显示尺 DisplayRulerMap 只看可见的尺子) 会读它们; 只改名不影响任何缓存
        if (!old.SameDefinition(ruler) || old.Visible != ruler.Visible || old.SnapEnabled != ruler.SnapEnabled) _ownVersion++;
    }

    /// <summary>检查一个 (新的或修改后的) 尺子定义是否合法, 合法返回 null。</summary>
    public string? Validate(Ruler ruler)
    {
        if (ruler.IsRoot) return "根尺子不能重新定义。";
        if (ruler.DivisionsPerBeat < 1 || ruler.Beats < 1) return "等分数和拍数必须至少为 1。";
        foreach (var dep in new[] { ruler.Start.Ruler, ruler.End.Ruler })
        {
            if (dep == ruler.Id) return $"尺子 {ruler.Id} 不能引用自己。";
            if (!_rulers.TryGetValue(dep, out var target)) return $"引用了不存在的尺子 {dep}。";
            if (target.IsFree) return $"不能挂在自由尺 {dep} 上。";
            if (DependsOn(dep, ruler.Id)) return $"引用 {dep} 会形成循环依赖。";
        }
        return null;
    }

    /// <summary>删除尺子。若仍被其他尺子引用则失败, 返回引用者。</summary>
    public bool TryRemove(RulerId id, out IReadOnlyList<RulerId> referencedBy)
    {
        referencedBy = _rulers.Values.Where(r => !r.IsRoot && (r.Start.Ruler == id || r.End.Ruler == id))
            .Select(r => r.Id).ToList();
        if (id.IsRoot || referencedBy.Count > 0 || !_rulers.ContainsKey(id)) return false;
        _rulers.Remove(id);
        _order.Remove(id);
        _ownVersion++;
        return true;
    }

    /// <summary>直接或间接依赖 <paramref name="id"/> 的所有尺子。上级在前，方便倒序删除。</summary>
    public IReadOnlyList<RulerId> GetDependents(RulerId id)
    {
        var result = new List<RulerId>();
        var visited = new Dictionary<RulerId, bool> { [id] = true };
        foreach (var rid in _order) Visit(rid);
        return result;

        bool Visit(RulerId current)
        {
            if (visited.TryGetValue(current, out bool found)) return found;
            if (current.IsRoot) return false;
            var r = _rulers[current];
            // 拖动端点后，上级可能比子尺更晚创建。两端都要先访问，不能短路。
            bool affected = Visit(r.Start.Ruler) | Visit(r.End.Ruler);
            visited[current] = affected;
            if (affected) result.Add(current);
            return affected;
        }
    }

    /// <summary><paramref name="ruler"/> 是否 (传递地) 依赖 <paramref name="target"/>。</summary>
    public bool DependsOn(RulerId ruler, RulerId target)
    {
        var stack = new Stack<RulerId>();
        var seen = new HashSet<RulerId>();
        stack.Push(ruler);
        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            if (!_rulers.TryGetValue(cur, out var r) || r.IsRoot || !seen.Add(cur)) continue;
            foreach (var dep in new[] { r.Start.Ruler, r.End.Ruler })
            {
                if (dep == target) return true;
                stack.Push(dep);
            }
        }
        return false;
    }

    public double ToMs(TimeRef time) => Resolve(time).Ms;

    /// <summary>
    /// 同一时刻挂在根尺子上的写法: 拍子 (B0) 上的同一拍; BPM 为 0 的冻结里拍子分不出时刻, 用毫秒 (T0)。
    /// 删除 / 修改一把尺子时, 挂在它上面又没有别处可去的时间改成这样 (位置不变)。
    /// </summary>
    public TimeRef ToRootRef(TimeRef time)
    {
        if (time.Ruler.IsRoot) return time;
        var (ms, beat) = Resolve(time);
        if (double.IsFinite(beat))
        {
            // 无限冻结之后的拍仍然存在。两个时刻都是正无穷时也应保留拍数，相减会得到 NaN。
            double at = _tempo.BeatToMs(beat);
            if (at == ms || Math.Abs(at - ms) < 0.01) return TimeRef.Beat(beat);
        }
        return TimeRef.Ms(ms);
    }

    public double ToBeat(TimeRef time) => time.Ruler == RulerId.Beat ? time.Local
        : time.Ruler == RulerId.Time ? _tempo.MsToBeat(time.Local) : Resolve(time).Beat;

    /// <summary>
    /// 毫秒 → 某把尺子上的局部坐标 (可为小数)。用于吸附: 四舍五入后就是最近刻度。
    /// 端点重合的退化尺子返回 0。
    /// </summary>
    public double ToLocal(RulerId id, double ms)
    {
        var r = GetRuler(id);
        if (id == RulerId.Time) return ms;
        if (id == RulerId.Beat) return _tempo.MsToBeat(ms);

        EnsureResolved();
        var e = _cache[id];
        if (r.IsFree) return ms - e.Start.Ms;
        double f = r.Domain == RulerDomain.Beat
            ? Fraction(_tempo.MsToBeat(ms), e.Start.Beat, e.End.Beat)
            : Fraction(ms, e.Start.Ms, e.End.Ms);
        return f * r.Segments;

        static double Fraction(double v, double a, double b) => b == a ? 0 : (v - a) / (b - a);
    }

    /// <summary>
    /// 尺子上局部坐标的上限 (刻度 0 ~ 它): 等分尺是总份数 <see cref="Ruler.Segments"/>; 自由尺是跨度的毫秒数 (不一定是整数; 端点反了时是 0);
    /// 根尺子没有上限 (+∞)。
    /// </summary>
    public double MaxLocal(RulerId id)
    {
        var r = GetRuler(id);
        if (r.IsRoot) return double.PositiveInfinity;
        if (!r.IsFree) return r.Segments;
        EnsureResolved();
        var e = _cache[id];
        double len = e.End.Ms - e.Start.Ms;
        return double.IsFinite(len) ? Math.Max(0, len) : 0;
    }

    private Point Resolve(TimeRef time)
    {
        var r = GetRuler(time.Ruler);
        double local = time.Local;
        if (time.Ruler == RulerId.Time) return new Point(local, _tempo.MsToBeat(local));
        if (time.Ruler == RulerId.Beat) return new Point(_tempo.BeatToMs(local), local);

        EnsureResolved();
        var e = _cache[r.Id];
        if (r.IsFree)
        {
            double at = e.Start.Ms + local;
            return local == 0 ? e.Start : new Point(at, _tempo.MsToBeat(at));
        }
        int n = r.Segments;
        if (local == 0) return e.Start;
        if (local == n) return e.End;
        double f = local / n;
        if (r.Domain == RulerDomain.Beat)
        {
            double beat = e.Start.Beat + (e.End.Beat - e.Start.Beat) * f;
            return new Point(_tempo.BeatToMs(beat), beat);
        }
        double ms = e.Start.Ms + (e.End.Ms - e.Start.Ms) * f;
        return new Point(ms, _tempo.MsToBeat(ms));
    }

    private Ruler GetRuler(RulerId id) =>
        _rulers.TryGetValue(id, out var r) ? r : throw new KeyNotFoundException($"尺子 {id} 不存在。");

    private void EnsureResolved()
    {
        long v = Version;
        if (_resolvedVersion == v) return;
        _cache.Clear();
        // 先标记, 因为求值端点时会重入 Resolve; 拓扑序 (深度优先) 保证依赖已在缓存里
        _resolvedVersion = v;
        try
        {
            foreach (var id in _order) ResolveEndpoints(id);
        }
        catch
        {
            _resolvedVersion = -1;
            throw;
        }
    }

    private void ResolveEndpoints(RulerId id)
    {
        var r = _rulers[id];
        if (r.IsRoot || _cache.ContainsKey(id)) return;
        ResolveEndpoints(r.Start.Ruler);
        ResolveEndpoints(r.End.Ruler);
        _cache[id] = new Endpoints(Resolve(r.Start), Resolve(r.End));
    }

    private void AddUnchecked(Ruler ruler)
    {
        _rulers[ruler.Id] = ruler;
        _order.Add(ruler.Id);
        ReserveId(ruler.Id);
    }
}
