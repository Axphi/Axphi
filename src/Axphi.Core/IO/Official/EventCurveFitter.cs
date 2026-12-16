using Axphi.Core.Animation;

namespace Axphi.Core.IO.Official;

/// <summary>一个线性事件: 从 (T0, 值0) 线性变化到 (T1, 值1)。X/Y 是两个分量, 标量属性只用 X。</summary>
internal readonly record struct LinearPiece(double T0, double T1, double X0, double X1, double Y0 = 0, double Y1 = 0);

/// <summary>拟合出的一段曲线的类型 (从这个关键帧到下一个关键帧)。</summary>
public enum FitSegmentKind
{
    /// <summary>不变 (容差内)。</summary>
    Constant,

    /// <summary>不变, 到下一个关键帧时跳变 (常值缓动)。</summary>
    Hold,

    Linear,

    /// <summary>标准 Penner 缓动。</summary>
    Preset,

    /// <summary>三次贝塞尔 (最小二乘)。</summary>
    Bezier,

    /// <summary>跳变处多出来的关键帧 (与下一个关键帧同一时刻) 或最后一个关键帧, 不代表一段曲线。</summary>
    None,
}

/// <summary>拟合结果的关键帧。<see cref="Easing"/> 作用于到下一个关键帧的那一段 (向后)。</summary>
internal readonly record struct FitKey(double Time, double X, double Y, Easing Easing, FitSegmentKind Kind);

/// <summary>曲线拟合的统计。</summary>
public sealed class CurveFitStats
{
    public int EventsIn { get; set; }
    public int KeyframesOut { get; set; }
    public int Constant { get; set; }
    public int Hold { get; set; }
    public int Linear { get; set; }
    public int Preset { get; set; }
    public int Bezier { get; set; }

    /// <summary>各预设缓动用了几段。</summary>
    public Dictionary<EasingPreset, int> Presets { get; } = [];

    public int Segments => Constant + Hold + Linear + Preset + Bezier;

    public void Add(CurveFitStats other)
    {
        EventsIn += other.EventsIn;
        KeyframesOut += other.KeyframesOut;
        Constant += other.Constant;
        Hold += other.Hold;
        Linear += other.Linear;
        Preset += other.Preset;
        Bezier += other.Bezier;
        foreach (var (k, v) in other.Presets) Presets[k] = Presets.GetValueOrDefault(k) + v;
    }

    internal void Count(FitKey key)
    {
        switch (key.Kind)
        {
            case FitSegmentKind.Constant: Constant++; break;
            case FitSegmentKind.Hold: Hold++; break;
            case FitSegmentKind.Linear: Linear++; break;
            case FitSegmentKind.Preset:
                Preset++;
                var p = ((PresetEasing)key.Easing).Preset;
                Presets[p] = Presets.GetValueOrDefault(p) + 1;
                break;
            case FitSegmentKind.Bezier: Bezier++; break;
        }
    }

    public override string ToString() =>
        $"事件 {EventsIn} → 关键帧 {KeyframesOut}; 段: 不变 {Constant}, 常值 {Hold}, 线性 {Linear}, 预设 {Preset}, 贝塞尔 {Bezier}";
}

/// <summary>
/// 把官谱的线性事件流还原成少量带缓动的关键帧 ("曲线拟合")。
/// <para>官谱 (尤其是官方谱面) 的动效是按 1 T (或几 T) 烘焙的折线。先按跳变把事件流切成若干条连续的"链", 每条链:</para>
/// <list type="number">
/// <item>找锚点: 从左往右, 在每个断点上找最长的"精确"段 (线性或某个 Penner 预设, 断点误差 ≤ 容差 × <see cref="StrictRatio"/>)。
/// 官方谱面基本是按预设精确烘焙的, 精确段的端点就是原来的关键帧; 段尾可能越过真正的边界几个断点, 往回调整到让下一段最长的位置。</item>
/// <item>锚点之间的空隙贪心地取最长段, 缓动可以是线性、预设或三次贝塞尔 (最小二乘), 误差 ≤ 容差。</item>
/// <item>微调相邻两段的分界, 让两段的复杂度之和最小 (精确 &lt; 不精确, 线性 &lt; 预设 &lt; 贝塞尔)。</item>
/// </list>
/// <para>误差按分量分别衡量 (各自的容差)。关键帧的值总是取官谱在该时刻的精确值, 所以端点没有误差; 跳变处前一段不变时用常值缓动,
/// 否则在同一时刻放两个关键帧。</para>
/// </summary>
internal sealed class EventCurveFitter
{
    private static readonly EasingPreset[] AllPresets = Enum.GetValues<EasingPreset>();
    private static readonly Func<double, double>[] PresetFns = AllPresets.Select(FastPreset).ToArray();

    /// <summary>预设按形状分类, 用于精确拟合时提前排除不可能的预设。</summary>
    [Flags]
    private enum PresetSet
    {
        None = 0,
        /// <summary>单调, 速度递增。</summary>
        In = 1,
        /// <summary>单调, 速度递减。</summary>
        Out = 2,
        /// <summary>单调, 速度先增后减。</summary>
        InOut = 4,
        /// <summary>会过冲或回弹 (Back / Elastic / Bounce)。</summary>
        Overshooting = 8,
        All = In | Out | InOut | Overshooting,
    }

    private static readonly PresetSet[] PresetShapes = AllPresets.Select(p => p.ToString() switch
    {
        var n when n.StartsWith("Back", StringComparison.Ordinal) || n.StartsWith("Elastic", StringComparison.Ordinal)
                   || n.StartsWith("Bounce", StringComparison.Ordinal) => PresetSet.Overshooting,
        var n when n.EndsWith("InOut", StringComparison.Ordinal) => PresetSet.InOut,
        var n when n.EndsWith("In", StringComparison.Ordinal) => PresetSet.In,
        _ => PresetSet.Out,
    }).ToArray();

    /// <summary>
    /// 官方工具能用的预设: Quad / Cubic / Quart / Quint × In / Out / InOut (对 41 张官谱的统计, 没有 Sine / Expo / Circ / Back / Elastic / Bounce)。
    /// </summary>
    internal static bool IsOfficialPreset(EasingPreset p) => p is
        EasingPreset.QuadIn or EasingPreset.QuadOut or EasingPreset.QuadInOut or
        EasingPreset.CubicIn or EasingPreset.CubicOut or EasingPreset.CubicInOut or
        EasingPreset.QuartIn or EasingPreset.QuartOut or EasingPreset.QuartInOut or
        EasingPreset.QuintIn or EasingPreset.QuintOut or EasingPreset.QuintInOut;

    /// <summary>官方工具烘焙补间的步长 (T), 只由补间时长决定: &lt;128 T 每 1 T、&lt;256 T 每 4 T、&lt;512 T 每 8 T、更长每 16 T 一个事件。</summary>
    internal static double OfficialStepT(double durationT) => durationT < 128 ? 1 : durationT < 256 ? 4 : durationT < 512 ? 8 : 16;

    /// <summary>官方工具烘焙时的查表段数: 缓动在 u = 0, 0.01, …, 1 处取值, 中间线性插值。</summary>
    internal const int OfficialLutSegments = 100;

    /// <summary>
    /// 官方预设的查表版本 (与 <see cref="AllPresets"/> 对齐, 非官方预设为 null)。精确拟合 (找锚点) 用它比较,
    /// 因为官谱的值是按查表烘焙的: 事件端点 (整 T) 一般不在百分点上, 取的是折线上的值, 与精确公式相差最多
    /// <see cref="OfficialLutMaxDeviation"/> × 变化量, 大幅度的运动 (如 335° 的旋转) 会因此错过锚点、被切成多段。
    /// <para>认出之后, 还原出的关键帧用精确的预设缓动 (目标是还原谱师最初的曲线, 而不是迎合烘焙时的性能妥协),
    /// 所以导入结果与官谱可以相差这点查表误差。</para>
    /// </summary>
    private static readonly Func<double, double>?[] OfficialLutFns =
        AllPresets.Select(p => IsOfficialPreset(p) ? OfficialLut(FastPreset(p)) : null).ToArray();

    /// <summary>官方预设的查表版与精确公式之差的上限 (相对变化量), 各预设取最大。</summary>
    internal static readonly double OfficialLutMaxDeviation = AllPresets.Select((p, k) =>
    {
        if (OfficialLutFns[k] is not { } lut) return 0.0;
        var exact = FastPreset(p);
        double max = 0;
        for (int n = 0; n <= 100_000; n++) max = Math.Max(max, Math.Abs(exact(n / 100_000.0) - lut(n / 100_000.0)));
        return max;
    }).Max();

    internal static Func<double, double> OfficialLut(Func<double, double> f)
    {
        var table = new double[OfficialLutSegments + 1];
        for (int k = 0; k <= OfficialLutSegments; k++) table[k] = f((double)k / OfficialLutSegments);
        return u =>
        {
            double x = u * OfficialLutSegments;
            if (!(x > 0)) return table[0];
            if (x >= OfficialLutSegments) return table[OfficialLutSegments];
            int k = (int)x;
            return table[k] + (table[k + 1] - table[k]) * (x - k);
        };
    }

    /// <summary>与 <see cref="PennerEasings"/> 相同的曲线; 多项式类用乘法代替 Math.Pow (拟合的内层循环很热)。</summary>
    private static Func<double, double> FastPreset(EasingPreset preset) => preset switch
    {
        EasingPreset.QuadIn => static t => t * t,
        EasingPreset.QuadOut => static t => { double v = 1 - t; return 1 - v * v; },
        EasingPreset.CubicIn => static t => t * t * t,
        EasingPreset.CubicOut => static t => { double v = 1 - t; return 1 - v * v * v; },
        EasingPreset.QuadInOut => static t => { if (t < 0.5) return 2 * t * t; double v = 2 - 2 * t; return 1 - v * v / 2; },
        EasingPreset.CubicInOut => static t => { if (t < 0.5) return 4 * t * t * t; double v = 2 - 2 * t; return 1 - v * v * v / 2; },
        EasingPreset.QuartInOut => static t => { if (t < 0.5) { double t2 = t * t; return 8 * t2 * t2; } double v = 2 - 2 * t, v2 = v * v; return 1 - v2 * v2 / 2; },
        EasingPreset.QuintInOut => static t => { if (t < 0.5) { double t2 = t * t; return 16 * t2 * t2 * t; } double v = 2 - 2 * t, v2 = v * v; return 1 - v2 * v2 * v / 2; },
        EasingPreset.QuartIn => static t => { double t2 = t * t; return t2 * t2; },
        EasingPreset.QuartOut => static t => { double v = 1 - t, v2 = v * v; return 1 - v2 * v2; },
        EasingPreset.QuintIn => static t => { double t2 = t * t; return t2 * t2 * t; },
        EasingPreset.QuintOut => static t => { double v = 1 - t, v2 = v * v; return 1 - v2 * v2 * v; },
        _ => PennerEasings.Get(preset),
    };

    /// <summary>贪心扩展时, 连续失败多少次后放弃 (拟合成功与否对段长不是严格单调的)。</summary>
    private const int Lookahead = 3;

    /// <summary>分界微调的范围 (断点数)。</summary>
    private const int RefineRadius = 3;

    /// <summary>"精确"拟合: 断点处误差不超过容差的这个比例。官方谱面是按预设缓动精确烘焙的 (只有 float 舍入)。</summary>
    private const double StrictRatio = 0.05;

    /// <summary>精确拟合的断点容差下限: 变化量的这个比例 (不超过普通容差)。</summary>
    private const double RelativeStrict = 1e-4;

    /// <summary>精确的预设段至少包含几个事件才当作锚点。</summary>
    private const int MinAnchorEvents = 3;

    /// <summary>精确的线性段至少包含几个短事件才当作锚点。</summary>
    private const int MinLinearAnchorEvents = 8;

    /// <summary>找精确段时最多看多少个事件。</summary>
    private const int MaxStrictEvents = 256;

    /// <summary>事件内部最多取几个检查点。</summary>
    private const int MaxInteriorSamples = 128;

    /// <summary>不长于它 (以 <see cref="SampleStep"/> 计) 的事件视为烘焙出来的折线段, 内部检查点放宽 (见 <see cref="FitChain"/>)。</summary>
    private const double ShortEventSteps = 4;

    /// <summary>候选曲线自身弦偏差可抵消的误差上限 (容差的倍数), 见 MaxError。</summary>
    internal const double SelfChordAllowance = 4;

    /// <summary>长事件内部的额外允许误差上限 (容差的倍数)。</summary>
    private const double LongEventAllowance = 4;

    private readonly double _tolX;
    private readonly double _tolY;

    // 当前链的数据
    private double[] _bt = [], _bx = [], _by = [];
    private bool[] _curved = []; // 长事件看起来是一条曲线的弦 (两端曲率同号)
    private int[] _bpSample = [];
    // 检查点 (构建时用列表, 构建完转成数组, 内层循环里访问快)
    private readonly List<double> _lt = [], _lx = [], _ly = [], _ltx = [], _lty = [];
    private readonly List<bool> _lbp = [];
    private double[] _st = [], _sx = [], _sy = [];
    private double[] _stx = [], _sty = []; // 每个检查点的容差
    private bool[] _sbp = [];              // 检查点是不是断点
    private double[] _bpProgress = new double[64]; // MaxError 的临时数组: 候选曲线在各断点的进度

    /// <param name="toleranceX">X 分量的容差 (官谱单位)。</param>
    /// <param name="toleranceY">Y 分量的容差; 标量属性传任意正数。</param>
    public EventCurveFitter(double toleranceX, double toleranceY)
    {
        if (!(toleranceX > 0) || !(toleranceY > 0)) throw new ArgumentOutOfRangeException(nameof(toleranceX), "容差必须为正。");
        _tolX = toleranceX;
        _tolY = toleranceY;
    }

    /// <summary>为 true 时拟合; false 时每个事件端点一个线性关键帧 (调试用)。</summary>
    public bool FitCurves { get; init; } = true;

    /// <summary>允许用贝塞尔兜底。</summary>
    public bool AllowBezier { get; init; } = true;

    /// <summary>检查点间隔 (时间单位, 官谱为 T)。事件内部每半个间隔一个检查点。</summary>
    public double SampleStep { get; init; } = 1;

    public List<FitKey> Fit(IReadOnlyList<LinearPiece> pieces, CurveFitStats? stats = null)
    {
        var norm = Normalize(pieces);
        var keys = new List<FitKey>();
        int start = 0;
        for (int i = 1; i <= norm.Count; i++)
        {
            if (i < norm.Count && !IsJump(norm[i - 1], norm[i])) continue;
            var chain = FitChain(norm, start, i);
            Join(keys, chain);
            start = i;
        }
        Trim(keys);
        if (stats is not null)
        {
            stats.EventsIn += pieces.Count;
            stats.KeyframesOut += keys.Count;
            foreach (var k in keys) stats.Count(k);
        }
        return keys;
    }

    // ================= 预处理 =================

    /// <summary>按开始时间排序; 去掉零长度事件, 裁掉重叠, 空隙补成保持前一个值的事件。</summary>
    private static List<LinearPiece> Normalize(IReadOnlyList<LinearPiece> pieces)
    {
        var sorted = pieces
            .Where(p => p.T1 > p.T0 && double.IsFinite(p.T0) && double.IsFinite(p.T1)
                        && double.IsFinite(p.X0) && double.IsFinite(p.X1) && double.IsFinite(p.Y0) && double.IsFinite(p.Y1))
            .OrderBy(p => p.T0); // 稳定排序
        var result = new List<LinearPiece>(pieces.Count);
        foreach (var piece in sorted)
        {
            var p = piece;
            if (result.Count > 0)
            {
                var prev = result[^1];
                if (p.T0 < prev.T1)
                {
                    if (p.T1 <= prev.T1) continue;
                    double f = (prev.T1 - p.T0) / (p.T1 - p.T0);
                    p = p with { T0 = prev.T1, X0 = p.X0 + (p.X1 - p.X0) * f, Y0 = p.Y0 + (p.Y1 - p.Y0) * f };
                }
                else if (p.T0 > prev.T1)
                {
                    result.Add(new LinearPiece(prev.T1, p.T0, prev.X1, prev.X1, prev.Y1, prev.Y1));
                }
            }
            result.Add(p);
        }
        return result;
    }

    private bool IsJump(LinearPiece prev, LinearPiece next) =>
        Math.Abs(next.X0 - prev.X1) > _tolX * 0.01 || Math.Abs(next.Y0 - prev.Y1) > _tolY * 0.01;

    // ================= 一条连续的链 =================

    /// <summary>
    /// 拟合 pieces[from..to) (连续, 无跳变), 返回的最后一个关键帧是链的终点 (Kind = None)。
    /// <para>检查点: 每个断点 (容差不变), 以及每个事件内部每半个 <see cref="SampleStep"/> 一个点。
    /// 内部点是必要的, 否则拟合曲线可以在两个断点之间任意摆动。</para>
    /// <para>但烘焙出来的短事件本身就是原曲线的弦, 弦与原曲线在中间差 f''·h²/8; 快速的缓动在这里会超出容差,
    /// 所以短事件内部的容差加上两倍的弦偏差估计 (由相邻断点的二阶差分估计)。长事件 (官谱作者有意的线性/不变段) 不放宽。</para>
    /// </summary>
    private List<FitKey> FitChain(List<LinearPiece> pieces, int from, int to)
    {
        int m = to - from;
        _bt = new double[m + 1];
        _bx = new double[m + 1];
        _by = new double[m + 1];
        _bpSample = new int[m + 1];
        for (int k = 0; k < m; k++)
        {
            var p = pieces[from + k];
            _bt[k] = p.T0; _bx[k] = p.X0; _by[k] = p.Y0;
        }
        var last = pieces[to - 1];
        _bt[m] = last.T1; _bx[m] = last.X1; _by[m] = last.Y1;

        // 各断点处的二阶导数估计 (两端为 0)
        var cx = new double[m + 1];
        var cy = new double[m + 1];
        for (int k = 1; k < m; k++)
        {
            double h1 = _bt[k] - _bt[k - 1], h2 = _bt[k + 1] - _bt[k];
            cx[k] = 2 * ((_bx[k + 1] - _bx[k]) / h2 - (_bx[k] - _bx[k - 1]) / h1) / (h1 + h2);
            cy[k] = 2 * ((_by[k + 1] - _by[k]) / h2 - (_by[k] - _by[k - 1]) / h1) / (h1 + h2);
        }

        _lt.Clear(); _lx.Clear(); _ly.Clear(); _ltx.Clear(); _lty.Clear(); _lbp.Clear();
        _curved = new bool[m];
        for (int k = 0; k < m; k++)
        {
            var p = pieces[from + k];
            _bpSample[k] = _lt.Count;
            AddSample(p.T0, p.X0, p.Y0, _tolX, _tolY, breakpoint: true);
            double dur = p.T1 - p.T0;
            // 不变的事件是作者有意的停顿, 不放宽
            double tx = _tolX + (p.X0 == p.X1 ? 0 : ChordAllowance(dur, cx[k], cx[k + 1], _tolX));
            double ty = _tolY + (p.Y0 == p.Y1 ? 0 : ChordAllowance(dur, cy[k], cy[k + 1], _tolY));
            _curved[k] = tx > _tolX || ty > _tolY;
            int interior = (int)Math.Clamp(Math.Ceiling(2 * dur / SampleStep) - 1, 1, MaxInteriorSamples);
            for (int s = 1; s <= interior; s++)
            {
                double f = (double)s / (interior + 1);
                AddSample(p.T0 + dur * f, p.X0 + (p.X1 - p.X0) * f, p.Y0 + (p.Y1 - p.Y0) * f, tx, ty);
            }
        }
        _bpSample[m] = _lt.Count;
        AddSample(last.T1, last.X1, last.Y1, _tolX, _tolY, breakpoint: true);
        _st = [.. _lt]; _sx = [.. _lx]; _sy = [.. _ly]; _stx = [.. _ltx]; _sty = [.. _lty]; _sbp = [.. _lbp];

        var segs = new List<(int I, int J, SegmentFit Fit)>();
        if (!FitCurves)
        {
            for (int k = 0; k < m; k++) segs.Add((k, k + 1, TryFit(k, k + 1, false)));
        }
        else
        {
            // 第一遍: 找"精确"段 (断点误差 ≤ 容差 × StrictRatio 的线性/预设), 作为锚点。
            // 官方谱面多是按预设缓动精确烘焙的, 精确段的边界就是原关键帧。
            int pos = 0, i = 0;
            while (i < m)
            {
                var (j, f) = LongestStrict(i, m);
                if (j < 0 || !IsAnchor(i, j, f)) { i++; continue; }
                if (j < m) (j, f) = SettleBoundary(i, j, f, m);
                // 第二遍: 锚点之间的空隙贪心地用任意缓动 (含贝塞尔) 填满
                FillGreedy(segs, pos, i);
                segs.Add((i, j, f));
                pos = i = j;
            }
            FillGreedy(segs, pos, m);
            Refine(segs);
        }

        var keys = new List<FitKey>(segs.Count + 1);
        foreach (var (i, _, f) in segs) keys.Add(new FitKey(_bt[i], _bx[i], _by[i], f.Easing, f.Kind));
        keys.Add(new FitKey(_bt[m], _bx[m], _by[m], Easing.Linear, FitSegmentKind.None));
        return keys;
    }

    /// <summary>
    /// 事件内部额外允许的误差: 两倍的弦偏差估计 (二阶导数 × 时长² / 8, 二阶导数取两端估计的较小者)。
    /// 只有两端曲率同号 (像是同一条平滑曲线的弦) 时才放宽; 折角、尖峰、抖动 (曲率变号) 处不放宽, 免得拟合曲线把它们抹平。
    /// 短事件 (烘焙步长) 不设上限 (快速的缓动弦偏差很大); 长事件可能是作者有意画的折线, 不超过 <see cref="LongEventAllowance"/> 倍容差
    /// (有的谱面按 8 T 等较粗的步长烘焙)。
    /// </summary>
    internal static double ChordAllowance(double dur, double c0, double c1, double tol, double sampleStep = 1)
    {
        if (c0 * c1 <= 0) return 0;
        double a = 2 * dur * dur / 8 * Math.Min(Math.Abs(c0), Math.Abs(c1));
        return dur <= ShortEventSteps * sampleStep ? a : Math.Min(a, LongEventAllowance * tol);
    }

    private void AddSample(double t, double x, double y, double tolX, double tolY, bool breakpoint = false)
    {
        _lt.Add(t); _lx.Add(x); _ly.Add(y); _ltx.Add(tolX); _lty.Add(tolY); _lbp.Add(breakpoint);
    }

    /// <summary>从断点 i 出发、不超过 end 的最长可拟合段。拟合成功与否对段长不严格单调, 连续失败 <see cref="Lookahead"/> 次才停。</summary>
    private (int J, SegmentFit Fit) Longest(int i, int end, bool strict)
    {
        int best = -1;
        var bestFit = Fail;
        int fails = 0;
        for (int j = i + 1; j <= end; j++)
        {
            var f = TryFit(i, j, strict);
            if (f.Ok) { best = j; bestFit = f; fails = 0; }
            else if (++fails > Lookahead) break;
        }
        return (best, bestFit);
    }

    /// <summary>
    /// 从断点 i 出发最长的精确段。精确拟合只在真正的终点 (及其附近) 成立, 截取的一部分不再是同一个预设,
    /// 所以不能像 <see cref="Longest"/> 那样失败几次就停, 要扫完整个窗口 (失败的尝试大多在第一个检查点就退出, 很便宜)。
    /// </summary>
    private (int J, SegmentFit Fit) LongestStrict(int i, int end)
    {
        int best = -1;
        var bestFit = Fail;
        int last = Math.Min(end, i + MaxStrictEvents);
        var rx = new ReversalCounter(_bx[i], _tolX);
        var ry = new ReversalCounter(_by[i], _tolY);
        var shapeX = new SpeedShape(_tolX); // 用普通容差判断形状: 只用于排除, 宁松勿严
        var shapeY = new SpeedShape(_tolY);
        for (int j = i + 1; j <= last; j++)
        {
            // 预设缓动最多折返两次 (Back 系列); 曲线折返更多次之后不可能再有精确的预设段 (Elastic/Bounce 只能靠宽松拟合)
            int reversals = rx.Add(_bx[j]) + ry.Add(_by[j]);
            if (reversals > 2) break;
            // 单调预设的速度只能先增后减 (In / Out / InOut); 出现"先减后增"之后不可能再有单调的精确段
            double dt = _bt[j] - _bt[j - 1];
            bool shapeOk = shapeX.Add(Math.Abs(_bx[j] - _bx[j - 1]), dt) & shapeY.Add(Math.Abs(_by[j] - _by[j - 1]), dt);
            if (reversals == 0 && !shapeOk) break;
            var allowed = PresetSet.Overshooting;
            if (reversals == 0)
            {
                // 速度明显增加过就不可能是 Out, 明显减少过就不可能是 In
                bool inc = shapeX.Increased || shapeY.Increased, dec = shapeX.Decreased || shapeY.Decreased;
                allowed = PresetSet.InOut | (inc ? 0 : PresetSet.Out) | (dec ? 0 : PresetSet.In);
            }
            // 没有折返时只可能是单调的预设, 有折返时只可能是 Back/Elastic/Bounce
            var f = TryFit(i, j, strict: true, allowed);
            if (f.Ok) { best = j; bestFit = f; }
        }
        return (best, bestFit);
    }

    /// <summary>检查一个分量的速度是否"先增后减" (允许只增、只减、不变)。</summary>
    private struct SpeedShape(double eps)
    {
        private double _peak, _min, _first = -1;
        private bool _decreasing, _broken;

        /// <summary>速度比第一个事件明显大过。</summary>
        public bool Increased { get; private set; }

        /// <summary>速度明显减小过。</summary>
        public bool Decreased => _decreasing;

        /// <param name="change">这个事件里值变化的绝对值。</param>
        /// <param name="dt">事件时长。</param>
        public bool Add(double change, double dt)
        {
            if (_broken) return false;
            double speed = change / dt, e = 2 * eps / dt;
            if (_first < 0) _first = speed;
            else if (speed > _first + e) Increased = true;
            if (!_decreasing)
            {
                if (speed > _peak) _peak = speed;
                else if (speed < _peak - e) { _decreasing = true; _min = speed; }
            }
            else if (speed < _min) _min = speed;
            else if (speed > _min + e) _broken = true;
            return !_broken;
        }
    }

    /// <summary>数一个分量折返 (方向反转超过容差) 了几次。</summary>
    private struct ReversalCounter(double start, double tol)
    {
        private double _peak = start;
        private int _dir;
        private int _count;

        public int Add(double v)
        {
            if (_dir == 0)
            {
                if (Math.Abs(v - _peak) > tol) { _dir = Math.Sign(v - _peak); _peak = v; }
            }
            else if ((v - _peak) * _dir > 0) _peak = v;
            else if ((_peak - v) * _dir > tol) { _count++; _dir = -_dir; _peak = v; }
            return _count;
        }
    }

    /// <summary>
    /// 精确段要够"有说服力"才当锚点: 预设至少 <see cref="MinAnchorEvents"/> 个事件; 线性/不变段要更长
    /// (平缓的曲线截一小段也是精确的直线), 或者全由长事件组成 (作者有意的线性/不变段)。
    /// </summary>
    private bool IsAnchor(int i, int j, SegmentFit f)
    {
        if (j - i >= (f.Kind == FitSegmentKind.Preset ? MinAnchorEvents : MinLinearAnchorEvents)) return true;
        if (f.Kind == FitSegmentKind.Preset) return false;
        // 长的线性事件: 要两端是折角 (不像较粗步长烘焙出来的曲线的弦)
        for (int k = i; k < j; k++)
            if (_bt[k + 1] - _bt[k] <= ShortEventSteps * SampleStep || (_curved[k] && f.Kind != FitSegmentKind.Constant)) return false;
        return true;
    }

    /// <summary>
    /// 精确段的终点可能越过真正的边界几个断点 (两段在边界处都很平时, 前一段的曲线还能"盖住"后一段的开头)。
    /// 往回试几个断点, 取让下一个精确段走得最远的那个。
    /// </summary>
    private (int J, SegmentFit Fit) SettleBoundary(int i, int j, SegmentFit fit, int end)
    {
        int bestJ = j, bestReach = LongestStrict(j, end).J;
        var bestFit = fit;
        for (int nj = j - 1; nj >= Math.Max(i + 1, j - RefineRadius); nj--)
        {
            var f = TryFit(i, nj, strict: true);
            if (!f.Ok) continue;
            int reach = LongestStrict(nj, end).J;
            if (reach > bestReach) { bestJ = nj; bestReach = reach; bestFit = f; }
        }
        return (bestJ, bestFit);
    }

    /// <summary>贪心: 从 from 起每次取最长的可拟合段, 直到 to。</summary>
    private void FillGreedy(List<(int I, int J, SegmentFit Fit)> segs, int from, int to)
    {
        int i = from;
        while (i < to)
        {
            var (j, f) = Longest(i, to, strict: false);
            if (j < 0) (j, f) = (i + 1, TryFit(i, i + 1, false)); // 单个事件总能用线性精确还原
            segs.Add((i, j, f));
            i = j;
        }
    }

    /// <summary>微调相邻两段的分界: 如果挪动几个断点能让两段的"复杂度"之和变小 (贝塞尔 → 预设 → 线性, 不精确 → 精确), 就挪。</summary>
    private void Refine(List<(int I, int J, SegmentFit Fit)> segs)
    {
        for (int s = 0; s + 1 < segs.Count; s++)
        {
            var (a, b, f1) = segs[s];
            var (_, c, f2) = segs[s + 1];
            int cost = Cost(f1) + Cost(f2);
            if (cost == 0) continue;
            int bestB = b;
            SegmentFit best1 = f1, best2 = f2;
            for (int nb = Math.Max(a + 1, b - RefineRadius); nb <= Math.Min(c - 1, b + RefineRadius); nb++)
            {
                if (nb == b) continue;
                var g1 = BestFit(a, nb);
                if (!g1.Ok || Cost(g1) >= cost) continue;
                var g2 = BestFit(nb, c);
                if (!g2.Ok) continue;
                int nc = Cost(g1) + Cost(g2);
                if (nc < cost)
                {
                    cost = nc; bestB = nb; best1 = g1; best2 = g2;
                }
            }
            if (bestB != b)
            {
                segs[s] = (a, bestB, best1);
                segs[s + 1] = (bestB, c, best2);
            }
        }
    }

    /// <summary>先试精确拟合, 不行再放宽。</summary>
    private SegmentFit BestFit(int i, int j)
    {
        var f = TryFit(i, j, strict: true);
        return f.Ok ? f : TryFit(i, j, strict: false);
    }

    private static int Cost(SegmentFit f) => f.Kind switch
    {
        FitSegmentKind.Bezier => 3,
        FitSegmentKind.Preset => f.Strict ? 1 : 2,
        _ => f.Strict ? 0 : 1,
    };

    // ================= 单段拟合 =================

    private readonly record struct SegmentFit(bool Ok, Easing Easing, FitSegmentKind Kind, double Error, bool Strict = false);

    private static readonly SegmentFit Fail = new(false, Easing.Linear, FitSegmentKind.Linear, double.PositiveInfinity);

    /// <summary>
    /// 断点 i 到 j 能否用一种缓动在容差内还原 (先线性, 再取误差最小的预设, 最后贝塞尔)。端点值精确, 只检查内部的检查点。
    /// <paramref name="strict"/> 时断点处的容差缩小到 <see cref="StrictRatio"/> 倍, 不用贝塞尔,
    /// 且只试官方预设的查表版本 (<see cref="OfficialLutFns"/>): 既能精确对上官谱, 也少了非官方曲线的巧合匹配。
    /// </summary>
    private SegmentFit TryFit(int i, int j, bool strict, PresetSet presets = PresetSet.All)
    {
        double t0 = _bt[i], span = _bt[j] - t0;
        double ax = _bx[i], ay = _by[i], dx = _bx[j] - ax, dy = _by[j] - ay;
        int s0 = _bpSample[i] + 1, s1 = _bpSample[j];
        bool flat = Math.Abs(dx) <= _tolX && Math.Abs(dy) <= _tolY;
        // 精确拟合的断点容差: 容差 × StrictRatio, 但不小于变化量 × RelativeStrict
        // (官方文件的时间是 float, 歌曲后段的时间量化会让大幅度的动效有约 1e-4 的相对误差)
        double bpTolX = strict ? Math.Min(_tolX, Math.Max(_tolX * StrictRatio, Math.Abs(dx) * RelativeStrict)) : _tolX;
        double bpTolY = strict ? Math.Min(_tolY, Math.Max(_tolY * StrictRatio, Math.Abs(dy) * RelativeStrict)) : _tolY;

        double linErr = MaxError(static u => u, i, j, t0, span, ax, ay, dx, dy, 1, bpTolX, bpTolY);
        if (linErr <= 1)
        {
            // 只有首尾 (几乎) 精确相等才算不变段; 容差内的微小变化仍按线性, 以免修剪时丢掉真实的变化
            bool same = Math.Abs(dx) <= _tolX * 1e-6 && Math.Abs(dy) <= _tolY * 1e-6;
            return new SegmentFit(true, Easing.Linear, same ? FitSegmentKind.Constant : FitSegmentKind.Linear, linErr, strict);
        }
        if (flat) return Fail; // 首尾几乎相同而中间在动: 没有缓动能表示
        if (!FitCurves) return new SegmentFit(true, Easing.Linear, FitSegmentKind.Linear, linErr);

        int bestPreset = -1;
        double bestErr = 1;
        for (int p = 0; p < PresetFns.Length; p++)
        {
            if ((presets & PresetShapes[p]) == 0) continue;
            var fn = strict ? OfficialLutFns[p] : PresetFns[p];
            if (fn is null) continue;
            double e = MaxError(fn, i, j, t0, span, ax, ay, dx, dy, bestErr, bpTolX, bpTolY, uncappedChords: strict);
            if (e <= bestErr) { bestErr = e; bestPreset = p; }
        }
        if (bestPreset >= 0)
            return new SegmentFit(true, new PresetEasing(AllPresets[bestPreset]), FitSegmentKind.Preset, bestErr, strict);

        if (!strict && AllowBezier && FitCubic(i, j, t0, span, ax, ay, dx, dy) is { } bez) return bez;
        return Fail;
    }

    /// <summary>
    /// 最小二乘拟合三次多项式 p(u) (p(0)=0, p(1)=1), 即控制点 X 固定为 1/3、2/3 的贝塞尔:
    /// p(u) = 3(1-u)²u·y1 + 3(1-u)u²·y2 + u³, 对 y1、y2 是线性的。
    /// 官方动效多为 quad/cubic, 它们 (以及它们被截取的一部分) 都正好是三次多项式。
    /// </summary>
    private SegmentFit? FitCubic(int i, int j, double t0, double span, double ax, double ay, double dx, double dy)
    {
        int s0 = _bpSample[i] + 1, s1 = _bpSample[j];
        double s11 = 0, s12 = 0, s22 = 0, r1 = 0, r2 = 0;
        for (int s = s0; s < s1; s++)
        {
            // 按检查点自己的容差加权: 弦中点 (允许误差大) 不该把曲线从断点上拉开
            double wx = 1 / (_stx[s] * _stx[s]), wy = 1 / (_sty[s] * _sty[s]);
            double w = dx * dx * wx + dy * dy * wy;
            double u = (_st[s] - t0) / span, v = 1 - u;
            double b1 = 3 * v * v * u, b2 = 3 * v * u * u, u3 = u * u * u;
            double q = dx * (_sx[s] - ax - dx * u3) * wx + dy * (_sy[s] - ay - dy * u3) * wy;
            s11 += w * b1 * b1; s12 += w * b1 * b2; s22 += w * b2 * b2;
            r1 += b1 * q; r2 += b2 * q;
        }
        // 检查点太少时方程欠定: 加一点点向线性 (y1=1/3, y2=2/3) 收缩的正则
        double lambda = 1e-9 * (s11 + s22) + 1e-12;
        s11 += lambda; s22 += lambda; r1 += lambda / 3; r2 += lambda * 2 / 3;
        double det = s11 * s22 - s12 * s12;
        if (!(Math.Abs(det) > 0)) return null;
        double y1 = (r1 * s22 - r2 * s12) / det, y2 = (s11 * r2 - s12 * r1) / det;
        if (!double.IsFinite(y1) || !double.IsFinite(y2) || Math.Abs(y1) > 10 || Math.Abs(y2) > 10) return null;
        double err = MaxError(u => { double v = 1 - u; return 3 * v * v * u * y1 + 3 * v * u * u * y2 + u * u * u; },
            i, j, t0, span, ax, ay, dx, dy, 1, _tolX, _tolY);
        if (err > 1) return null;
        return new SegmentFit(true, new BezierEasing(1.0 / 3, Round(y1), 2.0 / 3, Round(y2)), FitSegmentKind.Bezier, err);
    }

    private static double Round(double v) => Math.Round(v, 6);

    /// <summary>
    /// 断点 i、j 之间检查点上的最大误差 (以容差为单位; 断点处的容差为 <paramref name="bpTolX"/>、<paramref name="bpTolY"/>)。超过 <paramref name="limit"/> 立即返回。
    /// 先查内部断点 (最容易失败, 尤其是精确拟合), 再查事件内部的点。
    /// <para>事件内部的允许误差除了检查点自带的 (数据估计的弦偏差), 还可以是候选曲线自己在这个事件上的弦偏差,
    /// 但不超过 <see cref="SelfChordAllowance"/> 倍容差: 官谱的折线是原曲线的弦, 而段首/段尾挨着折角时数据估计不出曲率。</para>
    /// </summary>
    /// <param name="uncappedChords">
    /// 精确拟合预设时为 true: 候选段按官方规则是粗步长 (4/8/16 T, <see cref="OfficialStepT"/>) 时, 不长于该步长的事件, 候选曲线自身的弦偏差不设上限。
    /// 断点已经精确对上, 事件内部的数据就是这条弦; 官方对长补间按 4/8/16 T 的步长烘焙, 大幅度的快速缓动 (如 1080° 的 QuartInOut)
    /// 在 16 T 内的弦偏差可达容差的十几倍。比步长长的事件 (作者画的直线 / 停顿) 仍有上限, 免得曲线只靠两端就穿过它。
    /// </param>
    private double MaxError(Func<double, double> easing, int i, int j, double t0, double span, double ax, double ay, double dx, double dy, double limit, double bpTolX, double bpTolY,
        bool uncappedChords = false)
    {
        double max = 0;
        var st = _st; var sx = _sx; var sy = _sy;
        var bp = _bpProgress;
        if (bp.Length < j - i + 1) bp = _bpProgress = new double[Math.Max(j - i + 1, bp.Length * 2)];
        bp[0] = 0;
        bp[j - i] = 1;
        for (int k = i + 1; k < j; k++)
        {
            int s = _bpSample[k];
            double p = easing((st[s] - t0) / span);
            bp[k - i] = p;
            double e = Math.Max(Math.Abs(ax + dx * p - sx[s]) / bpTolX, Math.Abs(ay + dy * p - sy[s]) / bpTolY);
            if (e > max)
            {
                max = e;
                if (max > limit) return max;
            }
        }
        var stx = _stx; var sty = _sty; var sbp = _sbp;
        double capX = SelfChordAllowance * _tolX, capY = SelfChordAllowance * _tolY;
        // 1 T 步长 (短补间) 不放开: 那里弦偏差本来就小, 快速的短补间 (如 4 T 内摆 10°) 放开后会明显偏离游戏里画出的折线
        double step = OfficialStepT(span / SampleStep);
        double maxUncapped = uncappedChords && step > 1 ? step * SampleStep : -1;
        int ev = i; // 当前检查点所在的事件
        for (int s = _bpSample[i] + 1, s1 = _bpSample[j]; s < s1; s++)
        {
            if (sbp[s]) { ev++; continue; }
            double p = easing((st[s] - t0) / span);
            double e0 = st[_bpSample[ev]], e1 = st[_bpSample[ev + 1]];
            double chord = bp[ev - i] + (bp[ev + 1 - i] - bp[ev - i]) * (st[s] - e0) / (e1 - e0);
            double self = Math.Abs(p - chord);
            bool uncapped = e1 - e0 <= maxUncapped;
            double tx = Math.Max(stx[s], _tolX + (uncapped ? Math.Abs(dx) * self : Math.Min(Math.Abs(dx) * self, capX)));
            double ty = Math.Max(sty[s], _tolY + (uncapped ? Math.Abs(dy) * self : Math.Min(Math.Abs(dy) * self, capY)));
            double e = Math.Max(Math.Abs(ax + dx * p - sx[s]) / tx, Math.Abs(ay + dy * p - sy[s]) / ty);
            if (e > max)
            {
                max = e;
                if (max > limit) return max;
            }
        }
        return max;
    }

    // ================= 拼接与修剪 =================

    /// <summary>
    /// 把一条链接到前面的结果后面。两条链之间是跳变: 前一条链最后一段不变时, 把它改成常值缓动并去掉链终点;
    /// 否则保留链终点, 与下一条链的起点同一时刻 (求值时取后者)。
    /// </summary>
    private void Join(List<FitKey> keys, List<FitKey> chain)
    {
        if (keys.Count >= 2 && keys[^2].Kind == FitSegmentKind.Constant)
        {
            keys[^2] = keys[^2] with { Easing = Easing.Hold, Kind = FitSegmentKind.Hold };
            keys.RemoveAt(keys.Count - 1);
        }
        keys.AddRange(chain);
    }

    /// <summary>去掉首尾多余的不变段 (第一个关键帧之前、最后一个之后本来就保持不变)。</summary>
    private static void Trim(List<FitKey> keys)
    {
        while (keys.Count >= 2 && keys[0].Kind == FitSegmentKind.Constant) keys.RemoveAt(0);
        // 官谱常用 -999999 这样的哨兵作为第一个事件的开始: 常值段的起点挪到 0 (或下一个关键帧, 取早者)
        if (keys.Count >= 2 && keys[0].Kind == FitSegmentKind.Hold && keys[0].Time < 0)
            keys[0] = keys[0] with { Time = Math.Min(0, keys[1].Time) };
        while (keys.Count >= 2 && keys[^2].Kind == FitSegmentKind.Constant) keys.RemoveAt(keys.Count - 1);
        if (keys.Count > 0) keys[^1] = keys[^1] with { Easing = Easing.Linear, Kind = FitSegmentKind.None };
    }
}
