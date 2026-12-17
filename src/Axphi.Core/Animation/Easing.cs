using Axphi.Core.Animation.Expressions;

namespace Axphi.Core.Animation;

/// <summary>
/// 缓动: 决定"当前关键帧 → 下一个关键帧"之间的插值曲线。
/// <see cref="Evaluate"/> 输入 t∈[0,1], 输出进度 (允许过冲, 即可超出 [0,1])。
/// </summary>
public abstract record Easing
{
    public static Easing Hold => HoldEasing.Instance;
    public static Easing Linear => LinearEasing.Instance;

    public abstract double Evaluate(double t);

    /// <summary>∫₀ᵘ Evaluate(s) ds, 用于速度积分。默认数值积分, 子类可给解析解。</summary>
    public virtual double Integral(double u) => Quadrature.Integrate(Evaluate, 0, u);
}

/// <summary>常值: 保持当前值, 到下一个关键帧时跳变。</summary>
public sealed record HoldEasing : Easing
{
    public static readonly HoldEasing Instance = new();
    private HoldEasing() { }
    public override double Evaluate(double t) => 0;
    public override double Integral(double u) => 0;
}

public sealed record LinearEasing : Easing
{
    public static readonly LinearEasing Instance = new();
    private LinearEasing() { }
    public override double Evaluate(double t) => t;
    public override double Integral(double u) => u * u / 2;
}

/// <summary>三次贝塞尔缓动 (CSS cubic-bezier 语义)。X 必须在 [0,1] 内, Y 不限 (允许过冲)。</summary>
public sealed record BezierEasing : Easing
{
    public BezierEasing(double x1, double y1, double x2, double y2)
    {
        if (!(x1 is >= 0 and <= 1) || !(x2 is >= 0 and <= 1))
            throw new ArgumentOutOfRangeException(nameof(x1), "贝塞尔控制点的 X 必须在 [0,1] 内。");
        if (!double.IsFinite(y1) || !double.IsFinite(y2))
            throw new ArgumentOutOfRangeException(nameof(y1), "贝塞尔控制点的 Y 必须是有限数。");
        X1 = x1; Y1 = y1; X2 = x2; Y2 = y2;
    }

    public double X1 { get; }
    public double Y1 { get; }
    public double X2 { get; }
    public double Y2 { get; }

    public override double Evaluate(double t)
    {
        if (t <= 0) return 0;
        if (t >= 1) return 1;
        if (X1 == Y1 && X2 == Y2) return t; // 退化为线性
        return SampleY(SolveS(t));
    }

    // B(s) = 3(1-s)²s·P1 + 3(1-s)s²·P2 + s³, 写成多项式 ((a s + b) s + c) s
    private double SampleX(double s) { double c = 3 * X1, b = 3 * (X2 - X1) - c, a = 1 - c - b; return ((a * s + b) * s + c) * s; }
    private double SampleY(double s) { double c = 3 * Y1, b = 3 * (Y2 - Y1) - c, a = 1 - c - b; return ((a * s + b) * s + c) * s; }
    private double SampleDX(double s) { double c = 3 * X1, b = 3 * (X2 - X1) - c, a = 1 - c - b; return (3 * a * s + 2 * b) * s + c; }

    /// <summary>由 x 反解曲线参数 s: 先牛顿迭代, 不收敛再二分。</summary>
    private double SolveS(double x)
    {
        double s = x;
        for (int i = 0; i < 8; i++)
        {
            double err = SampleX(s) - x;
            if (Math.Abs(err) < 1e-9) return s;
            double d = SampleDX(s);
            if (Math.Abs(d) < 1e-9) break;
            s -= err / d;
        }
        double lo = 0, hi = 1;
        s = x;
        for (int i = 0; i < 64; i++)
        {
            double v = SampleX(s);
            if (Math.Abs(v - x) < 1e-9) break;
            if (v < x) lo = s; else hi = s;
            s = (lo + hi) / 2;
        }
        return s;
    }
}

/// <summary>预设缓动 (标准 Penner 曲线)。官谱分析显示官方动效基本都由这些组成。</summary>
public sealed record PresetEasing(EasingPreset Preset) : Easing
{
    private readonly Func<double, double> _fn = PennerEasings.Get(Preset);

    public override double Evaluate(double t) => t <= 0 ? 0 : t >= 1 ? 1 : _fn(t);

    public bool Equals(PresetEasing? other) => other is not null && other.Preset == Preset;
    public override int GetHashCode() => (int)Preset;
}

/// <summary>
/// 数学表达式缓动: 用户写的函数 f(x) (变量 x, 别名 t) 加定义域 [a, b], 例如 <c>sin(x)</c> 在 [5, 10] 上。
/// 求值的是归一化后的曲线
/// <code>g(t) = (f(a + (b − a)·t) − f(a)) / (f(b) − f(a)),  t ∈ [0,1]</code>
/// 所以 g(0)=0, g(1)=1, 用户不必自己凑系数。f(a) &gt; f(b) 也可以 (相当于上下翻转, 见 <see cref="IsMirrored"/>);
/// 中间可以超出 [0,1] (过冲)。
/// <para>默认定义域 [0, 1] 即"不重映射"。已经满足 f(0)=0、f(1)=1 的表达式 (例如 RPE 导入的截取曲线) 不做任何换算,
/// 结果与旧版逐位相同; 默认定义域下两端值相等 (无法归一化) 时按原样求值 f(t), 与旧版一致。</para>
/// <para>编译成委托, 每次求值只是一次函数调用加一次线性换算 (f(a) 与比例在构造时算好)。
/// 表达式非法时退化为线性; 问题 (语法错误、定义域端点无效、f(a) 和 f(b) 太接近 (<see cref="MinEndpointGap"/>)、定义域内有无效值)
/// 在 <see cref="Error"/> 里给出。</para>
/// </summary>
public sealed record MathEasing : Easing
{
    /// <summary>检查定义域内是否有无效值时的采样数。</summary>
    private const int CheckSamples = 256;

    /// <summary>
    /// 两端值的最小差距 (相对): |f(b) − f(a)| ≤ MinEndpointGap · max(1, |f(a)|, |f(b)|) 时视为相等, 无法归一化
    /// (否则除以极小的数, 曲线被放大成噪声)。
    /// </summary>
    public const double MinEndpointGap = 1e-6;

    private readonly Func<double, double> _fn;
    private readonly double _x0, _dx, _offset, _scale;

    public MathEasing(string expression) : this(expression, 0, 1) { }

    public MathEasing(string expression, double domainStart, double domainEnd)
    {
        Expression = expression;
        DomainStart = domainStart;
        DomainEnd = domainEnd;
        _x0 = 0;
        _dx = 1;
        _offset = 0;
        _scale = 1;
        if (!MathExpressionCompiler.TryCompile(expression, out var fn, out var error))
        {
            _fn = static t => t;
            Error = error;
            return;
        }
        _fn = fn;

        if (!double.IsFinite(domainStart) || !double.IsFinite(domainEnd) || !(domainStart < domainEnd))
        {
            _fn = static t => t;
            Error = "定义域须满足 a < b";
            return;
        }

        double fa = fn(domainStart), fb = fn(domainEnd);
        Error = Check(fn, domainStart, domainEnd, fa, fb);
        bool normalizable = double.IsFinite(fa) && double.IsFinite(fb) && !TooClose(fa, fb);

        if (!HasDomain)
        {
            // 默认定义域: 已归一化的不换算 (逐位兼容旧版); 无法归一化的按原样求值 (同旧版)
            if (!normalizable || (Math.Abs(fa) < 1e-9 && Math.Abs(fb - 1) < 1e-9)) return;
        }
        else if (!normalizable)
        {
            _fn = static t => t;
            return;
        }
        _x0 = domainStart;
        _dx = domainEnd - domainStart;
        _offset = fa;
        _scale = 1 / (fb - fa);
        IsMirrored = fb < fa;
    }

    /// <summary>用户写的 f(x) (原样保存, 例如 <c>Math.sin(x)</c>)。</summary>
    public string Expression { get; }

    /// <summary>定义域起点 a (默认 0)。</summary>
    public double DomainStart { get; }

    /// <summary>定义域终点 b (默认 1)。</summary>
    public double DomainEnd { get; }

    /// <summary>定义域不是默认的 [0, 1] (需要重映射)。</summary>
    public bool HasDomain => DomainStart != 0 || DomainEnd != 1;

    /// <summary>f(a) &gt; f(b): 归一化后曲线上下翻转 (例如 cos 在 [0, π] 上得到正弦缓入缓出)。合法, 只作提示。</summary>
    public bool IsMirrored { get; }

    /// <summary>问题描述; 合法时为 null。</summary>
    public string? Error { get; }

    public bool IsValid => Error is null;

    public override double Evaluate(double t)
    {
        t = Math.Clamp(t, 0, 1);
        double v = (_fn(_x0 + _dx * t) - _offset) * _scale;
        return double.IsFinite(v) ? v : t;
    }

    /// <summary>两端值太接近 (见 <see cref="MinEndpointGap"/>)。</summary>
    public static bool TooClose(double fa, double fb) =>
        Math.Abs(fb - fa) <= MinEndpointGap * Math.Max(1, Math.Max(Math.Abs(fa), Math.Abs(fb)));

    /// <summary>端点有限、定义域内采样都是有限数、两端不太接近。</summary>
    private static string? Check(Func<double, double> fn, double a, double b, double fa, double fb)
    {
        if (!double.IsFinite(fa)) return $"f(a) 无效: f({Num(a)}) = {Num(fa)}";
        if (!double.IsFinite(fb)) return $"f(b) 无效: f({Num(b)}) = {Num(fb)}";
        for (int i = 1; i < CheckSamples; i++)
        {
            double x = a + (b - a) * i / CheckSamples;
            if (!double.IsFinite(fn(x))) return $"在定义域内有无效值 (x = {Num(x)})";
        }
        if (TooClose(fa, fb)) return "f(a) 和 f(b) 太接近, 无法归一化";
        return null;
    }

    private static string Num(double v) => v.ToString("G6", System.Globalization.CultureInfo.InvariantCulture);

    public bool Equals(MathEasing? other) =>
        other is not null && other.Expression == Expression && other.DomainStart.Equals(DomainStart) && other.DomainEnd.Equals(DomainEnd);

    public override int GetHashCode() => HashCode.Combine(Expression, DomainStart, DomainEnd);
}

/// <summary>Gauss–Legendre 数值积分 (分 4 段, 每段 5 点), 对平滑缓动曲线误差远小于 1e-6。</summary>
internal static class Quadrature
{
    private static readonly double[] Nodes = [0, -0.5384693101056831, 0.5384693101056831, -0.9061798459386640, 0.9061798459386640];
    private static readonly double[] Weights = [0.5688888888888889, 0.4786286704993665, 0.4786286704993665, 0.2369268850561891, 0.2369268850561891];

    public static double Integrate(Func<double, double> f, double a, double b, int panels = 4)
    {
        if (a == b) return 0;
        double h = (b - a) / panels, sum = 0;
        for (int p = 0; p < panels; p++)
        {
            double mid = a + h * (p + 0.5), half = h / 2;
            for (int i = 0; i < Nodes.Length; i++) sum += Weights[i] * f(mid + half * Nodes[i]) * half;
        }
        return sum;
    }
}
