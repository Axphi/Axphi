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
/// 数学表达式缓动: 归一化表达式 f(t), 变量为 t (或 x), 例如 <c>1 - (1 - t)^3</c>。
/// 编译成委托, 每次求值只是一次函数调用。表达式非法时退化为线性, 并在 <see cref="Error"/> 里给出原因。
/// </summary>
public sealed record MathEasing : Easing
{
    private readonly Func<double, double> _fn;

    public MathEasing(string expression)
    {
        Expression = expression;
        if (MathExpressionCompiler.TryCompile(expression, out var fn, out var error))
            _fn = fn;
        else
        {
            _fn = static t => t;
            Error = error;
        }
    }

    public string Expression { get; }

    /// <summary>编译错误; 合法时为 null。</summary>
    public string? Error { get; }

    public bool IsValid => Error is null;

    public override double Evaluate(double t)
    {
        double v = _fn(Math.Clamp(t, 0, 1));
        return double.IsFinite(v) ? v : t;
    }

    public bool Equals(MathEasing? other) => other is not null && other.Expression == Expression;
    public override int GetHashCode() => Expression.GetHashCode();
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
