using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Timing;

namespace Axphi.Core.IO.Rpe;

/// <summary>一段的缓动 (RPE 与 Axphi 的公共子集)。</summary>
internal abstract record SegEase
{
    public abstract double Evaluate(double p);

    /// <summary>
    /// 这段缓动在进度 [p0, p1] 上的部分, 归一化成新的 0→1 缓动。无法精确表示时返回 null (由调用方烘焙)。
    /// </summary>
    public abstract SegEase? Restrict(double p0, double p1);

    public static SegEase From(Easing easing) => easing switch
    {
        LinearEasing => LinearSeg.Instance,
        PresetEasing p => new PresetSeg(p.Preset, 0, 1),
        BezierEasing b => new BezierSeg(b.X1, b.Y1, b.X2, b.Y2),
        MathEasing m when RpeEasings.TryParseClamped(m, out var preset, out double l, out double r) => new PresetSeg(preset, l, r),
        _ => new CustomSeg(easing.Evaluate),
    };
}

internal sealed record LinearSeg : SegEase
{
    public static readonly LinearSeg Instance = new();
    public override double Evaluate(double p) => p;
    public override SegEase Restrict(double p0, double p1) => this;
}

/// <summary>预设曲线的 [L, R] 一段 (L=0, R=1 为完整曲线)。</summary>
internal sealed record PresetSeg(EasingPreset Preset, double L, double R) : SegEase
{
    private Func<double, double>? _fn;
    private double _f0 = double.NaN, _span;

    public bool IsFull => RpeEasings.IsFullRange(L, R);

    private Func<double, double> Fn => _fn ??= PennerEasings.Get(Preset);

    private double F(double x) => x <= 0 ? 0 : x >= 1 ? 1 : Fn(x);

    /// <summary>与 <see cref="RpeEasings.EvaluateClamped"/> 相同, 缓存曲线函数和两端值。</summary>
    public override double Evaluate(double p)
    {
        p = Math.Clamp(p, 0, 1);
        if (IsFull) return F(p);
        if (double.IsNaN(_f0))
        {
            _f0 = F(L);
            _span = F(R) - _f0;
            if (Math.Abs(_span) < 1e-12) _span = 1;
        }
        return (F(L + (R - L) * p) - _f0) / _span;
    }

    public override SegEase? Restrict(double p0, double p1)
    {
        double l = L + (R - L) * p0, r = L + (R - L) * p1;
        var f = Fn;
        double a = l <= 0 ? 0 : l >= 1 ? 1 : f(l), b = r <= 0 ? 0 : r >= 1 ? 1 : f(r);
        if (Math.Abs(b - a) < 1e-9) return null; // 两端等值却可能在中间变化, 不能归一化
        return new PresetSeg(Preset, l, r);
    }

    public Easing ToEasing() => RpeEasings.Clamped(Preset, L, R);

    public bool Equals(PresetSeg? other) =>
        other is not null && other.Preset == Preset && Math.Abs(other.L - L) < 1e-9 && Math.Abs(other.R - R) < 1e-9;

    public override int GetHashCode() => (int)Preset;
}

/// <summary>CSS cubic-bezier。</summary>
internal sealed record BezierSeg(double X1, double Y1, double X2, double Y2) : SegEase
{
    private BezierEasing? _easing;

    public override double Evaluate(double p) => (_easing ??= new BezierEasing(X1, Y1, X2, Y2)).Evaluate(p);

    public bool Equals(BezierSeg? other) => other is not null && other.X1 == X1 && other.Y1 == Y1 && other.X2 == X2 && other.Y2 == Y2;

    public override int GetHashCode() => HashCode.Combine(X1, Y1, X2, Y2);

    /// <summary>用 de Casteljau 截出子曲线再归一化; 控制点 X 超出 [0,1] 时不能表示。</summary>
    public override SegEase? Restrict(double p0, double p1)
    {
        double s0 = SolveS(p0), s1 = SolveS(p1);
        // 曲线 (0,0) (X1,Y1) (X2,Y2) (1,1) 在 [s0, s1] 上的子曲线
        var (a, b, c, d) = Sub(new Vec2(0, 0), new Vec2(X1, Y1), new Vec2(X2, Y2), new Vec2(1, 1), s0, s1);
        double dx = d.X - a.X, dy = d.Y - a.Y;
        if (dx < 1e-9 || Math.Abs(dy) < 1e-9) return null;
        double x1 = (b.X - a.X) / dx, y1 = (b.Y - a.Y) / dy, x2 = (c.X - a.X) / dx, y2 = (c.Y - a.Y) / dy;
        if (x1 is < -1e-9 or > 1 + 1e-9 || x2 is < -1e-9 or > 1 + 1e-9) return null;
        return new BezierSeg(Math.Clamp(x1, 0, 1), y1, Math.Clamp(x2, 0, 1), y2);
    }

    private static (Vec2, Vec2, Vec2, Vec2) Sub(Vec2 p0, Vec2 p1, Vec2 p2, Vec2 p3, double s0, double s1)
    {
        // 先在 s1 处切开取左半, 再在 s0/s1 处切开取右半
        var (l0, l1, l2, l3) = SplitLeft(p0, p1, p2, p3, s1);
        double s = s1 <= 0 ? 0 : s0 / s1;
        return SplitRight(l0, l1, l2, l3, s);
    }

    private static (Vec2, Vec2, Vec2, Vec2) SplitLeft(Vec2 p0, Vec2 p1, Vec2 p2, Vec2 p3, double s)
    {
        var a = Vec2.Lerp(p0, p1, s); var b = Vec2.Lerp(p1, p2, s); var c = Vec2.Lerp(p2, p3, s);
        var d = Vec2.Lerp(a, b, s); var e = Vec2.Lerp(b, c, s);
        var f = Vec2.Lerp(d, e, s);
        return (p0, a, d, f);
    }

    private static (Vec2, Vec2, Vec2, Vec2) SplitRight(Vec2 p0, Vec2 p1, Vec2 p2, Vec2 p3, double s)
    {
        var a = Vec2.Lerp(p0, p1, s); var b = Vec2.Lerp(p1, p2, s); var c = Vec2.Lerp(p2, p3, s);
        var d = Vec2.Lerp(a, b, s); var e = Vec2.Lerp(b, c, s);
        var f = Vec2.Lerp(d, e, s);
        return (f, e, c, p3);
    }

    private double X(double s) { double c = 3 * X1, b = 3 * (X2 - X1) - c, a = 1 - c - b; return ((a * s + b) * s + c) * s; }

    private double SolveS(double x)
    {
        if (x <= 0) return 0;
        if (x >= 1) return 1;
        double lo = 0, hi = 1;
        for (int i = 0; i < 80; i++)
        {
            double mid = (lo + hi) / 2;
            if (X(mid) < x) lo = mid; else hi = mid;
        }
        return (lo + hi) / 2;
    }
}

/// <summary>只能求值、不能精确转写的缓动 (数学表达式等), 导出时烘焙。</summary>
internal sealed record CustomSeg(Func<double, double> Fn) : SegEase
{
    public override double Evaluate(double p) => Fn(p);
    public override SegEase? Restrict(double p0, double p1) => null;
}

/// <summary>一个时间点: 拍 (写回 RPE / TimeRef 用) 与毫秒 (求值用)。</summary>
internal readonly record struct CurveTime(double Beat, double Ms);

/// <summary>
/// 一段: 从 (T0, V0) 到 (T1, V1), 按 <see cref="Ease"/> 插值 (进度按毫秒计)。
/// T0 == T1 表示在该时刻跳变到 V1。
/// </summary>
internal readonly record struct Segment(CurveTime T0, CurveTime T1, double V0, double V1, SegEase Ease)
{
    public bool IsInstant => T1.Ms <= T0.Ms;
    public bool IsConstant => V0 == V1;
    public double At(double ms) => IsInstant ? V1 : V0 + (V1 - V0) * Ease.Evaluate((ms - T0.Ms) / (T1.Ms - T0.Ms));
}

/// <summary>
/// 分段曲线, 语义与 RPE 的事件列表相同: 第一段之前取第一段的起始值, 两段之间保持前一段的结束值,
/// 最后一段之后保持最后的结束值; 没有段时为 <see cref="Constant"/>。段按开始时间排序。
/// </summary>
internal sealed class Curve(List<Segment> segments, double constant = 0)
{
    public List<Segment> Segments { get; } = segments;
    public double Constant { get; } = constant;

    public static Curve Const(double value) => new([], value);

    public bool IsEmpty => Segments.Count == 0;

    /// <summary>时刻 <paramref name="ms"/> 的值 (右连续)。</summary>
    public double Evaluate(double ms)
    {
        if (Segments.Count == 0) return Constant;
        int i = LastStartingAtOrBefore(ms);
        if (i < 0) return Segments[0].V0;
        var s = Segments[i];
        return ms < s.T1.Ms ? s.At(ms) : s.V1;
    }

    private int LastStartingAtOrBefore(double ms)
    {
        int lo = 0, hi = Segments.Count - 1, found = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            if (Segments[mid].T0.Ms <= ms) { found = mid; lo = mid + 1; }
            else hi = mid - 1;
        }
        return found;
    }

    public Curve Map(Func<double, double> f) =>
        new(Segments.Select(s => s with { V0 = f(s.V0), V1 = f(s.V1) }).ToList(), f(Constant));

    /// <summary>RPE 的线速按秒。跨过变速点时在该处拆段，保留原来每秒的移动距离。</summary>
    public Curve ConvertSpeed(TempoMap tempo, bool toBeats, double tolerance)
    {
        double Factor(double bpm) => toBeats ? SpeedIntegrator.ReferenceBpm / bpm : bpm / SpeedIntegrator.ReferenceBpm;
        var segments = tempo.Segments;
        double factor = Factor(segments[0].Bpm);
        if (segments.Count == 1) return Map(x => x * factor);
        var steps = new List<Segment>();
        foreach (var s in segments.Skip(1))
        {
            var at = new CurveTime(s.Beat, s.Ms);
            double next = Factor(s.Bpm);
            if (next != factor) steps.Add(new(at, at, factor, next, LinearSeg.Instance));
            factor = next;
        }
        return Merge([this, new Curve(steps, factor)], 1, v => [v[0] * v[1]], [tolerance], tempo.MsToBeat)[0];
    }

    // ---------------- 合并 ----------------

    /// <summary>
    /// 把若干输入曲线逐点组合成新的曲线 (每个输出维度一条)。<paramref name="combine"/> 必须对每个输入都是仿射的
    /// (求和、缩放、取分量、按常量开关选择), 这样在只有一个输入变化 (或变化的输入缓动相同) 的区间里结果仍是同一缓动, 是精确的;
    /// 其余区间 (多个输入以不同缓动同时变化, 或缓动无法截取) 按 <paramref name="tolerance"/> 自适应采样成线性段。
    /// </summary>
    public static Curve[] Merge(IReadOnlyList<Curve> inputs, int outputs, Func<double[], double[]> combine,
        double[] tolerance, Func<double, double> msToBeat, IReadOnlyList<TempoSegment>? tempo = null)
    {
        int n = inputs.Count;
        var points = new SortedDictionary<double, double>(); // ms → beat
        // 断点: 变化段的两端和跳变点 (常值段与前后同值时的边界不算, 免得无谓地切开别的输入的缓动)
        foreach (var c in inputs)
        {
            double? held = null;
            foreach (var s in c.Segments)
            {
                if (s.IsInstant || s.IsConstant)
                {
                    double v = s.IsInstant ? s.V1 : s.V0;
                    if (held is { } h ? h != v : s.IsInstant && s.V0 != s.V1) points.TryAdd(s.T0.Ms, s.T0.Beat);
                    held = v;
                    continue;
                }
                points.TryAdd(s.T0.Ms, s.T0.Beat);
                points.TryAdd(s.T1.Ms, s.T1.Beat);
                held = s.V1;
            }
        }

        var result = new List<Segment>[outputs];
        for (int k = 0; k < outputs; k++) result[k] = [];
        var buffer = new double[n];

        double[] Combined(Func<int, double> value)
        {
            for (int i = 0; i < n; i++) buffer[i] = value(i);
            return combine(buffer);
        }

        if (points.Count == 0)
        {
            var c = Combined(i => inputs[i].Constant);
            return result.Select((_, k) => Const(c[k])).ToArray();
        }

        // 输入曲线按毫秒走，导入后按拍走。在每个变速点拆段，两边的进度才等价。
        if (tempo is { Count: > 1 })
        {
            double first = points.First().Key, last = points.Last().Key;
            foreach (var step in tempo)
                if (step.Ms > first && step.Ms < last) points.TryAdd(step.Ms, step.Beat);
        }
        var times = points.Select(p => new CurveTime(p.Value, p.Key)).ToArray();
        var cursors = new int[n];
        Array.Fill(cursors, -1);

        // 第一个断点之前的值; 若与断点处的值不同, 用一个瞬时段表示跳变
        var before = Combined(i => inputs[i].Segments.Count > 0 ? inputs[i].Segments[0].V0 : inputs[i].Constant);
        var startValues = Combined(i => inputs[i].Evaluate(times[0].Ms));
        if (!before.SequenceEqual(startValues))
            for (int k = 0; k < outputs; k++)
                result[k].Add(new Segment(times[0], times[0], before[k], startValues[k], LinearSeg.Instance));

        var states = new IntervalState[n];
        for (int j = 0; j + 1 < times.Length; j++)
        {
            var a = times[j];
            var b = times[j + 1];
            double mid = (a.Ms + b.Ms) / 2;
            SegEase? common = null;
            bool bake = false;
            for (int i = 0; i < n; i++)
            {
                states[i] = StateIn(inputs[i], ref cursors[i], a.Ms, b.Ms, mid);
                if (!states[i].Varying) continue;
                if (states[i].Ease is null) { bake = true; continue; }
                if (common is null) common = states[i].Ease;
                else if (!common.Equals(states[i].Ease)) bake = true;
            }

            var v0 = Combined(i => states[i].V0);
            var v1 = Combined(i => states[i].V1);
            if (!bake)
            {
                var ease = common ?? LinearSeg.Instance;
                for (int k = 0; k < outputs; k++) result[k].Add(new Segment(a, b, v0[k], v1[k], ease));
            }
            else
            {
                // 区间内的真实值: 各输入按各自的段求值
                var st = states;
                double[] ValueAt(double ms) => Combined(i => st[i].At(ms));
                Bake(a, b, v0, v1, ValueAt, tolerance, msToBeat, result, 0);
            }

            // 断点 b 处的跳变 (左极限 ≠ 右值)
            var right = Combined(i => inputs[i].Evaluate(b.Ms));
            if (!right.SequenceEqual(v1))
                for (int k = 0; k < outputs; k++)
                    result[k].Add(new Segment(b, b, v1[k], right[k], LinearSeg.Instance));
        }

        return Simplify(result).Select((r, k) => new Curve(r, before[k])).ToArray();
    }

    private readonly struct IntervalState(bool varying, double v0, double v1, SegEase? ease, Segment seg)
    {
        public bool Varying { get; } = varying;
        public double V0 { get; } = v0;
        public double V1 { get; } = v1;
        public SegEase? Ease { get; } = ease;
        private readonly Segment _seg = seg;
        public double At(double ms) => Varying ? _seg.At(ms) : V0;
    }

    /// <summary>输入曲线在区间 (a, b) 内的状态。区间内部不含任何断点, 所以要么在某一段里, 要么是常值。</summary>
    private static IntervalState StateIn(Curve c, ref int cursor, double a, double b, double mid)
    {
        var segs = c.Segments;
        if (segs.Count == 0) return new IntervalState(false, c.Constant, c.Constant, null, default);
        while (cursor + 1 < segs.Count && segs[cursor + 1].T0.Ms <= mid) cursor++;
        if (cursor < 0) return new IntervalState(false, segs[0].V0, segs[0].V0, null, default);
        var s = segs[cursor];
        if (mid >= s.T1.Ms || s.IsConstant) return new IntervalState(false, mid >= s.T1.Ms ? s.V1 : s.V0, mid >= s.T1.Ms ? s.V1 : s.V0, null, default);
        double span = s.T1.Ms - s.T0.Ms;
        double p0 = (a - s.T0.Ms) / span, p1 = (b - s.T0.Ms) / span;
        var ease = p0 <= 1e-12 && p1 >= 1 - 1e-12 ? s.Ease : s.Ease.Restrict(p0, p1);
        return new IntervalState(true, s.At(a), p1 >= 1 - 1e-12 ? s.V1 : s.At(b), ease, s);
    }

    /// <summary>把一段自适应采样成线性段 (导出时 RPE 无法表示的缓动)。</summary>
    public static List<Segment> BakeSegment(Segment s, double tolerance, Func<double, double> msToBeat)
    {
        var result = new List<Segment>[] { [] };
        Bake(s.T0, s.T1, [s.V0], [s.V1], ms => [s.At(ms)], [tolerance], msToBeat, result, 0);
        return result[0];
    }

    /// <summary>自适应二分采样成线性段: 误差超出容差就对半分, 直到段长不足 4 毫秒 (最多 2^12 段)。</summary>
    private static void Bake(CurveTime a, CurveTime b, double[] va, double[] vb, Func<double, double[]> valueAt,
        double[] tolerance, Func<double, double> msToBeat, List<Segment>[] result, int depth)
    {
        bool fine = depth >= 12 || b.Ms - a.Ms < 4;
        if (!fine)
        {
            fine = true;
            foreach (double q in (ReadOnlySpan<double>)[0.25, 0.5, 0.75])
            {
                var v = valueAt(a.Ms + (b.Ms - a.Ms) * q);
                for (int k = 0; k < va.Length && fine; k++)
                    if (Math.Abs(va[k] + (vb[k] - va[k]) * q - v[k]) > tolerance[k]) fine = false;
                if (!fine) break;
            }
        }
        if (fine)
        {
            for (int k = 0; k < va.Length; k++) result[k].Add(new Segment(a, b, va[k], vb[k], LinearSeg.Instance));
            return;
        }
        double mMs = (a.Ms + b.Ms) / 2;
        var m = new CurveTime(msToBeat(mMs), mMs);
        var vm = valueAt(mMs);
        Bake(a, m, va, vm, valueAt, tolerance, msToBeat, result, depth + 1);
        Bake(m, b, vm, vb, valueAt, tolerance, msToBeat, result, depth + 1);
    }

    /// <summary>合并相邻的同值常量段, 去掉多余的瞬时段。多个分量一起处理, 保持段一一对应。</summary>
    private static List<Segment>[] Simplify(List<Segment>[] dims)
    {
        int count = dims[0].Count;
        var r = dims.Select(_ => new List<Segment>(count)).ToArray();
        for (int i = 0; i < count; i++)
        {
            if (r[0].Count > 0)
            {
                bool redundant = true, extend = true;
                for (int k = 0; k < dims.Length; k++)
                {
                    var s = dims[k][i];
                    var last = r[k][^1];
                    // 瞬时段跳到与当前值相同: 多余
                    if (!(s.IsInstant && s.V0 == s.V1 && last.V1 == s.V1)) redundant = false;
                    // 连续的同值常量段: 延长
                    if (!(s.IsConstant && !s.IsInstant && last.IsConstant && !last.IsInstant && last.V1 == s.V0 && last.T1.Ms == s.T0.Ms)) extend = false;
                }
                if (redundant) continue;
                if (extend)
                {
                    for (int k = 0; k < dims.Length; k++) r[k][^1] = r[k][^1] with { T1 = dims[k][i].T1 };
                    continue;
                }
            }
            for (int k = 0; k < dims.Length; k++) r[k].Add(dims[k][i]);
        }
        return r;
    }

    private static List<Segment> Simplify(List<Segment> segs) => Simplify([segs])[0];

    // ---------------- Axphi 关键帧 ↔ 曲线 ----------------

    /// <summary>由已排序的关键帧 (时间、值、该段缓动) 生成曲线。缓动方向已由调用方处理 (第 i 个缓动作用于 i → i+1)。</summary>
    public static Curve FromKeyframes(IReadOnlyList<CurveTime> times, IReadOnlyList<double> values, IReadOnlyList<Easing> easings, double initial)
    {
        int n = times.Count;
        if (n == 0) return Const(initial);
        if (n == 1) return Const(values[0]);
        var segs = new List<Segment>();
        double current = values[0];
        for (int i = 0; i + 1 < n; i++)
        {
            var a = times[i];
            var b = times[i + 1];
            if (b.Ms <= a.Ms)
            {
                if (values[i + 1] != current || segs.Count == 0)
                    segs.Add(new Segment(a, a, current, values[i + 1], LinearSeg.Instance));
                current = values[i + 1];
                continue;
            }
            var e = easings[i];
            if (e is HoldEasing || values[i] == values[i + 1])
                segs.Add(new Segment(a, b, values[i], values[i], LinearSeg.Instance));
            else
                segs.Add(new Segment(a, b, values[i], values[i + 1], SegEase.From(e)));
            current = segs[^1].V1;
        }
        if (current != values[n - 1])
            segs.Add(new Segment(times[n - 1], times[n - 1], current, values[n - 1], LinearSeg.Instance));
        return new Curve(segs, values[0]);
    }

    /// <summary>把函数在 [from, to] 上自适应采样成线性段 (表达式、锚点换算等无法精确转写的情况)。<paramref name="breaks"/> 为必须落点的时刻 (可能的跳变)。</summary>
    public static Curve Sample(Func<double, double> f, double fromMs, double toMs, IEnumerable<double> breaks, double tolerance,
        Func<double, double> msToBeat, double gridMs)
    {
        var pts = new SortedSet<double> { fromMs, toMs };
        foreach (var b in breaks) if (b > fromMs && b < toMs) pts.Add(b);
        if (gridMs > 0)
            for (double t = fromMs + gridMs; t < toMs; t += gridMs) pts.Add(t);
        var list = pts.ToArray();
        var segs = new List<Segment>[] { [] };
        var tol = new[] { tolerance };
        for (int i = 0; i + 1 < list.Length; i++)
        {
            double a = list[i], b = list[i + 1];
            // 段内用左右极限, 断点处的跳变由下一段的起点体现
            double va = f(a), vb = f(Math.BitDecrement(b));
            Bake(new CurveTime(msToBeat(a), a), new CurveTime(msToBeat(b), b), [va], [vb], ms => [f(ms)], tol, msToBeat, segs, 0);
        }
        // 末尾之后的值
        double end = f(toMs);
        if (segs[0].Count > 0 && segs[0][^1].V1 != end)
            segs[0].Add(new Segment(new CurveTime(msToBeat(toMs), toMs), new CurveTime(msToBeat(toMs), toMs), segs[0][^1].V1, end, LinearSeg.Instance));
        return new Curve(Simplify(segs[0]), f(fromMs));
    }
}

/// <summary>曲线 → Axphi 关键帧。</summary>
internal static class CurveKeyframes
{
    public static Easing ToEasing(SegEase e) => e switch
    {
        LinearSeg => Easing.Linear,
        PresetSeg p => p.ToEasing(),
        BezierSeg b => new BezierEasing(b.X1, b.Y1, b.X2, b.Y2),
        _ => Easing.Linear,
    };

    /// <summary>
    /// 写入一个标量属性。值全程不变时只设初始值、不建关键帧。关键帧时间用 B0 (拍)。
    /// </summary>
    public static void Apply(AnimatedProperty<double> property, Curve curve)
    {
        var segs = curve.Segments;
        var kfs = Build(segs.Count, i => segs[i], i => segs[i].V0, i => segs[i].V1);
        Write(property, kfs, curve.IsEmpty ? curve.Constant : segs[0].V0);
    }

    /// <summary>两条曲线 (分量) 写入 Vec2 属性。两条曲线必须由同一次 <see cref="Curve.Merge"/> 生成 (段一一对应)。</summary>
    public static void Apply(AnimatedProperty<Vec2> property, Curve x, Curve y)
    {
        var xs = x.Segments;
        var ys = y.Segments;
        if (xs.Count != ys.Count) throw new InvalidOperationException("分量曲线的段数不一致。");
        var kfs = Build(xs.Count, i => xs[i], i => new Vec2(xs[i].V0, ys[i].V0), i => new Vec2(xs[i].V1, ys[i].V1));
        var initial = x.IsEmpty ? new Vec2(x.Constant, y.Constant) : new Vec2(xs[0].V0, ys[0].V0);
        Write(property, kfs, initial);
    }

    private static List<(CurveTime T, TValue V, Easing E)> Build<TValue>(int count, Func<int, Segment> seg, Func<int, TValue> v0, Func<int, TValue> v1)
        where TValue : struct
    {
        var kfs = new List<(CurveTime T, TValue V, Easing E)>();
        var cmp = EqualityComparer<TValue>.Default;
        for (int i = 0; i < count; i++)
        {
            var s = seg(i);
            TValue a = v0(i), b = v1(i);
            if (s.IsInstant)
            {
                if (kfs.Count == 0) kfs.Add((s.T0, a, Easing.Hold));
                if (!cmp.Equals(kfs[^1].V, b)) kfs.Add((s.T0, b, Easing.Hold));
                continue;
            }
            if (kfs.Count == 0 || kfs[^1].T.Ms != s.T0.Ms || !cmp.Equals(kfs[^1].V, a))
                kfs.Add((s.T0, a, Easing.Hold));
            kfs[^1] = kfs[^1] with { E = cmp.Equals(a, b) ? Easing.Hold : ToEasing(s.Ease) };
            kfs.Add((s.T1, b, Easing.Hold));
        }
        // 去掉常值区间里多余的关键帧
        for (int i = kfs.Count - 2; i >= 1; i--)
            if (cmp.Equals(kfs[i].V, kfs[i - 1].V) && cmp.Equals(kfs[i].V, kfs[i + 1].V) && kfs[i - 1].E is HoldEasing && kfs[i].E is HoldEasing)
                kfs.RemoveAt(i);
        while (kfs.Count >= 2 && cmp.Equals(kfs[^1].V, kfs[^2].V) && kfs[^2].E is HoldEasing) kfs.RemoveAt(kfs.Count - 1);
        while (kfs.Count >= 2 && cmp.Equals(kfs[0].V, kfs[1].V) && kfs[0].E is HoldEasing) kfs.RemoveAt(0);
        return kfs;
    }

    private static void Write<TValue>(AnimatedProperty<TValue> property, List<(CurveTime T, TValue V, Easing E)> kfs, TValue initial)
        where TValue : struct
    {
        if (kfs.Count <= 1)
        {
            property.InitialValue = kfs.Count == 1 ? kfs[0].V : initial;
            property.Clear();
            return;
        }
        property.InitialValue = kfs[0].V;
        property.SetAll(kfs.Select(k => new Keyframe<TValue>(TimeRef.Beat(k.T.Beat), k.V, k.E)));
    }
}
