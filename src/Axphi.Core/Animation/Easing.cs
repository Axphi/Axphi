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

    /// <summary>
    /// 显示用的曲线形状 (缩略图、曲线编辑器)。通常就是 <see cref="Evaluate"/>; 两端值相同的公式曲线
    /// (<see cref="MathEasing.HasFlatEnds"/>) 无法归一化, 按它自己的值域缩放到 [0, 1] 显示。
    /// </summary>
    public virtual double Shape(double t) => Evaluate(t);

    /// <summary>∫₀ᵘ Evaluate(s) ds, 用于速度积分。默认数值积分, 子类可给解析解。</summary>
    public virtual double Integral(double u) => Quadrature.Integrate(this, static (e, x) => e.Evaluate(x), 0, u);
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
/// a &gt; b 也可以 (自变量从 a 倒着走到 b, 见 <see cref="IsReversed"/>), 只有 a = b 不行。中间可以超出 [0,1] (过冲)。
/// <para>默认定义域 [0, 1] 没有任何特殊之处, 与用户填的定义域一样归一化、一样分四种情况。
/// (格式版本 8 之前, 默认定义域下两端值相等的公式按原样求值 f(t); 读旧文件时换成等价的曲线, 见 <see cref="UpgradeLegacy"/>。)</para>
/// <para>奇点 (例如 <c>1/x</c> 在 [-1, 1] 上): f 的值为 ±∞ 或绝对值超过 <see cref="ValueLimit"/> 时一律截到 ±<see cref="ValueLimit"/>
/// (在归一化之前, 端点也一样), 求值时同样截取, 所以存下的曲线与面板上显示的一致。这不算错误, 只在 <see cref="Warning"/> 里提示。
/// 界限相对于函数自身的尺度: <c>ValueLimit = <see cref="LimitFactor"/> · max(1, |f(a)|, |f(b)|)</c> (只取有限的端点值),
/// 所以 exp(x) 在 [0, 20] 上这种两端本来就很大的函数不受影响, 只有比两端大很多倍的尖峰才被截。
/// 倍数存在曲线自己身上 (工程文件的 <c>limit</c> 字段, 见 <see cref="StoresLimitFactor"/>), 不随本机设置变化, 分享工程时曲线不变。
/// NaN (例如 sqrt(-1)) 仍是错误。</para>
/// <para>编译成委托, 每次求值只是一次函数调用、一次截取加一次线性换算 (f(a) 与比例在构造时算好)。
/// 表达式非法时退化为线性; 问题 (语法错误、定义域端点无效或 a = b、倍数超出范围、
/// 定义域内有 NaN) 在 <see cref="Error"/> 里给出。</para>
/// <para>幅度 k (<see cref="AmplitudeX"/>、<see cref="AmplitudeY"/>): 一段 A→B 的值可以写成 <c>A + k·(f(x) − f(a))</c>,
/// k = (B − A) / (f(b) − f(a)) 把公式的单位换成属性的单位。两端值相同 (<see cref="HasFlatEnds"/>, 例如 sin 在 [0, 2π] 上) 时
/// 无法归一化, 这时 k 是曲线自己带的参数 (默认 1: 公式的输出就是属性的单位)。按每个分量 (标量属性、Vec2 的 x / y 各自) 分四种情况
/// (见 <see cref="Mix"/>):
/// <list type="number">
/// <item>A ≠ B、f(a) ≠ f(b): k 自动 (= (B − A) / (f(b) − f(a)), 就是归一化的曲线), 与以前相同。</item>
/// <item>A = B、f(a) = f(b): 用曲线带的 k, 值 = A + k·(f(x) − f(a))。</item>
/// <item>A = B、f(a) ≠ f(b): k = 0, 不动 (与以前相同)。</item>
/// <item>A ≠ B、f(a) = f(b): 走不到 B, 缓动和关键帧冲突: 退化为线性 (<see cref="Evaluate"/> 即 t),
/// 界面上提示 (见 <see cref="EasingConflicts"/>)。</item>
/// </list>
/// "相同": 公式两端按 <see cref="MinEndpointGap"/> (相对) 判断, 属性两端按 <see cref="ValueGap"/> (相对) 判断。
/// 带关键帧表达式的值槽按当前时刻求出的值判断 (与混合时一样, 两端都在当前时刻求值)。</para>
/// <para>相等: 表达式、定义域相同, 且截取的效果相同 (见 <see cref="EffectiveLimitFactor"/>): 没有值被截取时倍数不影响曲线, 不参与比较;
/// 幅度也要相同 (只有两端值相同的曲线才带幅度, 其余恒为 1)。</para>
/// </summary>
public sealed record MathEasing : Easing
{
    /// <summary>检查定义域内有没有 NaN、有没有要截取的值时的均匀采样数 (含两端 257 个点); 采样之间再细查 (见 <see cref="FindSpots"/>)。</summary>
    private const int CheckSamples = 256;

    /// <summary>
    /// 两端值的最小差距 (相对): |f(b) − f(a)| ≤ MinEndpointGap · max(1, |f(a)|, |f(b)|) 时视为相等, 无法归一化
    /// (否则除以极小的数, 曲线被放大成噪声)。端点被截取时用截取后的值。
    /// </summary>
    public const double MinEndpointGap = 1e-6;

    /// <summary>
    /// 属性两端值 (A、B) 相同的判断 (相对): |B − A| ≤ ValueGap · max(1, |A|, |B|)。只用于两端值相同的公式曲线 (见 <see cref="Mix"/>),
    /// 容下浮点误差 (例如表达式算出的值), 又远小于任何有意义的差。
    /// </summary>
    public const double ValueGap = 1e-9;

    /// <summary>
    /// 新公式默认的截取倍数: |f| 超过 <c>1e4 · max(1, |f(a)|, |f(b)|)</c> 时截取。
    /// 一万倍远大于正常缓动的任何过冲, 又不至于让奇点附近的曲线在归一化后大得离谱。可在设置里改新公式的默认值。
    /// </summary>
    public const double DefaultLimitFactor = 1e4;

    /// <summary>
    /// 旧版 (曲线还不带倍数时) 固定用的倍数。工程文件里没有 <c>limit</c> 字段、而按默认倍数会被截取的曲线按它读,
    /// 保证旧文件里的曲线不变 (见 <see cref="FromStored"/>)。
    /// </summary>
    public const double LegacyLimitFactor = 1e6;

    /// <summary>倍数的允许范围。太小会截掉正常的过冲; 太大归一化后的值没有意义。</summary>
    public const double MinLimitFactor = 10, MaxLimitFactor = 1e15;

    /// <summary>警告里最多列出几处截取的位置。</summary>
    private const int MaxReportedSpots = 3;

    private readonly Func<double, double> _fn;
    private readonly double _x0, _dx, _offset, _scale;
    /// <summary>截取后的 f 和真实定义域 (幅度用, 见 <see cref="Offset"/>), 与 <see cref="Evaluate"/> 的退路无关。</summary>
    private readonly Func<double, double> _raw = static _ => 0;
    private readonly double _a, _span, _fa;
    /// <summary>两端值相同时 f − f(a) 在定义域内的最小值和值域宽度 (显示用, 见 <see cref="Shape"/>)。</summary>
    private readonly double _shapeMin, _shapeRange;
    private readonly double _kx = 1, _ky = 1;

    public MathEasing(string expression) : this(expression, 0, 1) { }

    public MathEasing(string expression, double domainStart, double domainEnd, double limitFactor = DefaultLimitFactor)
    {
        Expression = expression;
        DomainStart = domainStart;
        DomainEnd = domainEnd;
        LimitFactor = limitFactor;
        _x0 = 0;
        _dx = 1;
        _offset = 0;
        _scale = 1;
        ValueLimit = double.PositiveInfinity;
        if (!MathExpressionCompiler.TryCompile(expression, out var fn, out var error))
        {
            _fn = static t => t;
            Error = error;
            return;
        }

        if (!double.IsFinite(domainStart) || !double.IsFinite(domainEnd))
        {
            _fn = static t => t;
            Error = "定义域的两端必须是有限数";
            return;
        }
        if (domainStart == domainEnd)
        {
            _fn = static t => t;
            Error = "定义域两端不能相同 (a = b)";
            return;
        }
        if (!(limitFactor is >= MinLimitFactor and <= MaxLimitFactor))
        {
            _fn = static t => t;
            Error = $"限制倍数应在 {FactorText(MinLimitFactor)} ~ {FactorText(MaxLimitFactor)} 之间";
            return;
        }

        double rawA = fn(domainStart), rawB = fn(domainEnd);
        double limit = LimitFor(rawA, rawB, limitFactor);
        ValueLimit = limit;
        double fa = Clamp(rawA, limit), fb = Clamp(rawB, limit);
        EndpointSpan = fb - fa;
        Error = Check(fn, domainStart, domainEnd, rawA, rawB, fa, fb, limit, out var warning, out var spots);
        Warning = warning;
        ClampedAt = spots;
        bool normalizable = !double.IsNaN(fa) && !double.IsNaN(fb) && !TooClose(fa, fb);

        // 截取后的 f (求值与检查、显示用同一个界限)
        _fn = x => Clamp(fn(x), limit);
        if (Error is null && !normalizable)
        {
            HasFlatEnds = true;
            _raw = _fn;
            _a = domainStart;
            _span = domainEnd - domainStart;
            _fa = fa;
            (_shapeMin, _shapeRange) = OffsetRange();
        }

        // 默认定义域 [0, 1] 与其他定义域完全一样: 无法归一化时求值退化为线性 (值相同的段另按幅度 k, 见 Mix)
        if (!normalizable)
        {
            _fn = static t => t;
            return;
        }
        _x0 = domainStart;
        _dx = domainEnd - domainStart;
        _offset = fa;
        _scale = 1 / (fb - fa);
        IsMirrored = fb < fa;
        UsesFormula = true;
    }

    /// <summary>
    /// <see cref="Evaluate"/> 用的是公式 (能归一化): (clamp(f(x0 + dx·t)) − offset)·scale, 其中 clamp 截到 ±<see cref="ValueLimit"/>;
    /// 否则 (非法、两端相同) 是线性 t。供写成脚本 (<see cref="EasingScript"/>) 用。
    /// </summary>
    internal bool UsesFormula { get; }

    internal (double X0, double Dx, double Offset, double Scale) Normalization => (_x0, _dx, _offset, _scale);

    /// <summary>两端值相同时 <see cref="Offset"/> 的参数: f(a + span·t) − fa。</summary>
    internal (double A, double Span, double Fa) FlatOffset => (_a, _span, _fa);

    /// <summary>
    /// 从工程文件、收藏、剪贴板文字读回: 写了倍数就用它; 没写时, 按默认倍数不会被截取的曲线用默认倍数
    /// (截不截取都一样), 会被截取的用旧版倍数 <see cref="LegacyLimitFactor"/> (旧文件里的曲线保持原样)。
    /// 写出时有影响的倍数一定会写 (见 <see cref="StoresLimitFactor"/>), 所以读回的曲线与写出的相等。
    /// </summary>
    public static MathEasing FromStored(string expression, double domainStart, double domainEnd, double? limitFactor)
    {
        if (limitFactor is { } f) return new MathEasing(expression, domainStart, domainEnd, f);
        var m = new MathEasing(expression, domainStart, domainEnd);
        return m.IsClamped ? new MathEasing(expression, domainStart, domainEnd, LegacyLimitFactor) : m;
    }

    /// <summary>
    /// 格式版本 8 之前的求值规则下的等价曲线: 那时默认定义域 [0, 1] 下两端值相同 (无法归一化) 的公式按原样求值 f(t)
    /// (进度从 f(0) 起, 段末跳到 B)。现在默认定义域不再特殊 (这样的曲线会退化为线性, 值相同的段还会按幅度动), 所以换成
    /// <c>0 &lt; t ? (t &lt; 1 ? (f) : 1) : 0</c> (f(0) 正好是 0 时省掉外层): 端点是 0 和 1, 可以归一化, 段内 (0 &lt; t &lt; 1)
    /// 逐位等于 f(t)。唯一的差别在 t = 0 那一刻 (关键帧所在的时刻): 原来是 A + (B − A)·f(0), 现在是 A (f(0) = 0 时完全相同)。
    /// 截取界限按原来的尺度换算倍数, 截取效果不变。不需要换的 (有定义域、能归一化、非法) 返回 null。
    /// </summary>
    public static MathEasing? UpgradeLegacy(MathEasing m)
    {
        if (m.HasDomain || !m.HasFlatEnds) return null;
        string expr = m._fa == 0
            ? $"t < 1 ? ({m.Expression}) : 1"
            : $"0 < t ? (t < 1 ? ({m.Expression}) : 1) : 0";
        double factor = m.LimitFactor;
        // 原来的界限是 倍数 · max(1, |f(0)|); 新曲线两端是 0 和 1, 界限是 倍数 · 1
        if (m.IsClamped) factor = Math.Clamp(m.LimitFactor * Math.Max(1, Math.Abs(m._fa)), MinLimitFactor, MaxLimitFactor);
        var upgraded = new MathEasing(expr, 0, 1, factor);
        return upgraded.IsValid ? upgraded : null;
    }

    /// <summary>
    /// 写出时要不要写倍数: 有值被截取 (倍数影响曲线), 或倍数不是默认值。
    /// 没写的按 <see cref="FromStored"/> 读回 (不截取、默认倍数), 与原曲线相等。
    /// </summary>
    public bool StoresLimitFactor => IsClamped || LimitFactor != DefaultLimitFactor;

    /// <summary>用户写的 f(x) (原样保存, 例如 <c>Math.sin(x)</c>)。</summary>
    public string Expression { get; }

    /// <summary>定义域起点 a (默认 0)。</summary>
    public double DomainStart { get; }

    /// <summary>定义域终点 b (默认 1)。可以小于 a (倒着取)。</summary>
    public double DomainEnd { get; }

    /// <summary>截取倍数 (见 <see cref="ValueLimit"/>), 默认 <see cref="DefaultLimitFactor"/>。</summary>
    public double LimitFactor { get; }

    /// <summary>定义域不是默认的 [0, 1] (需要重映射)。</summary>
    public bool HasDomain => DomainStart != 0 || DomainEnd != 1;

    /// <summary>a &gt; b: 自变量从 a 倒着走到 b (x = a + (b − a)·t 照常成立)。合法, 只作提示。</summary>
    public bool IsReversed => DomainStart > DomainEnd;

    /// <summary>f(a) &gt; f(b): 归一化后曲线上下翻转 (例如 cos 在 [0, π] 上得到正弦缓入缓出)。合法, 只作提示。</summary>
    public bool IsMirrored { get; }

    /// <summary>
    /// f(a) 和 f(b) 相同 (按 <see cref="MinEndpointGap"/>, 例如 sin 在 [0, 2π] 上): 无法归一化, 不是错误。
    /// 前后关键帧值相同的段按幅度 k 动 (<c>A + k·(f(x) − f(a))</c>, 见 <see cref="Mix"/>); 值不同的段走不到 B, 按退路求值。
    /// </summary>
    public bool HasFlatEnds { get; }

    /// <summary>
    /// 幅度 k (标量属性, 以及 Vec2 的 x 分量), 默认 1; 只对两端值相同的曲线 (<see cref="HasFlatEnds"/>) 有意义, 其余恒为 1。
    /// 非有限数按 1。
    /// </summary>
    public double AmplitudeX
    {
        get => HasFlatEnds ? _kx : 1;
        init => _kx = double.IsFinite(value) ? value : 1;
    }

    /// <summary>Vec2 属性 y 分量的幅度 k, 默认 1 (标量属性不用)。同 <see cref="AmplitudeX"/>。</summary>
    public double AmplitudeY
    {
        get => HasFlatEnds ? _ky : 1;
        init => _ky = double.IsFinite(value) ? value : 1;
    }

    /// <summary>幅度不是默认值 (要写进工程文件和文本形式)。</summary>
    public bool StoresAmplitude => AmplitudeX != 1 || AmplitudeY != 1;

    /// <summary>换幅度 (两端值不同的曲线不带幅度, 换了也还是 1)。</summary>
    public MathEasing WithAmplitude(double kx, double ky) => this with { AmplitudeX = kx, AmplitudeY = ky };

    /// <summary>f(b) − f(a) (截取后): 自动的 k = (B − A) / EndpointSpan。表达式非法时为 NaN。</summary>
    public double EndpointSpan { get; private init; } = double.NaN;

    /// <summary>
    /// f 的截取界限 (f 的单位, 归一化之前): <see cref="LimitFactor"/> · max(1, |f(a)|, |f(b)|) (只取有限的端点值)。
    /// 表达式或定义域非法时为 +∞ (不截取)。
    /// </summary>
    public double ValueLimit { get; }

    /// <summary>有值被截取 (合法且有 <see cref="Warning"/>)。</summary>
    public bool IsClamped => Warning is not null;

    /// <summary>被截取的位置 (x, 每处一个, 按从 a 到 b 的顺序, 已取整到便于阅读的精度); 没有截取时为空。</summary>
    public IReadOnlyList<double> ClampedAt { get; } = [];

    /// <summary>参与相等比较的倍数: 合法且没有值被截取时为 +∞ (倍数不影响曲线), 否则为 <see cref="LimitFactor"/>。</summary>
    public double EffectiveLimitFactor => IsValid && !IsClamped ? double.PositiveInfinity : LimitFactor;

    /// <summary>问题描述; 合法时为 null。</summary>
    public string? Error { get; }

    /// <summary>不妨碍使用的警告: 有值被截取 (奇点附近), 例如 "在 x ≈ 0 附近取值过大, 已限制在 ±1e+4"。没有或有 <see cref="Error"/> 时为 null。</summary>
    public string? Warning { get; }

    public bool IsValid => Error is null;

    public override double Evaluate(double t)
    {
        t = Math.Clamp(t, 0, 1);
        double v = (_fn(_x0 + _dx * t) - _offset) * _scale;
        return double.IsFinite(v) ? v : t;
    }

    /// <summary>
    /// 未归一化的变化量 f(a + (b − a)·t) − f(a) (截取后, f 的单位), 只对两端值相同的曲线 (<see cref="HasFlatEnds"/>) 有意义, 其余为 0。
    /// 两端都是 0 (t = 0、1 时为 0 或几乎为 0)。
    /// </summary>
    public double Offset(double t)
    {
        if (!HasFlatEnds) return 0;
        t = Math.Clamp(t, 0, 1);
        double v = _raw(_a + _span * t) - _fa;
        return double.IsFinite(v) ? v : 0;
    }

    /// <summary>∫₀ᵘ <see cref="Offset"/>(s) ds (速度积分用)。</summary>
    public double OffsetIntegral(double u) => HasFlatEnds ? Quadrature.Integrate(this, static (e, x) => e.Offset(x), 0, u) : 0;

    /// <summary>显示用: 两端值相同时 (f − min) / 值域, 落在 [0, 1] 内, 起点和终点在同一高度; f 是常数时为 0。其余同 <see cref="Evaluate"/>。</summary>
    public override double Shape(double t)
    {
        if (!HasFlatEnds) return Evaluate(t);
        if (!(_shapeRange > 0)) return 0;
        double v = (Offset(t) - _shapeMin) / _shapeRange;
        return double.IsFinite(v) ? v : 0;
    }

    /// <summary>两端值相同时, f − f(a) 在定义域内的 (最小值, 值域宽度), 按检查用的采样数均匀采样。</summary>
    private (double Min, double Range) OffsetRange()
    {
        double lo = 0, hi = 0;
        for (int i = 0; i <= CheckSamples; i++)
        {
            double v = Offset((double)i / CheckSamples);
            lo = Math.Min(lo, v);
            hi = Math.Max(hi, v);
        }
        return (lo, hi - lo);
    }

    /// <summary>属性两端值 A、B 是否相同 (见 <see cref="ValueGap"/>)。</summary>
    public static bool SameValue(double a, double b) =>
        a == b || Math.Abs(b - a) <= ValueGap * Math.Max(1, Math.Max(Math.Abs(a), Math.Abs(b)));

    /// <summary>
    /// 一个分量在进度 <paramref name="u"/> 处的值 (A = <paramref name="a"/>、B = <paramref name="b"/>, 幅度 <paramref name="k"/>),
    /// 按类说明里的四种情况: 两端值相同的曲线、A = B 时为 A + k·(f(x) − f(a)); 其余为 A + (B − A)·<see cref="Evaluate"/>(u)
    /// (情况 1、3 与普通缓动相同, 情况 4 是退路)。
    /// </summary>
    public double Mix(double a, double b, double k, double u)
    {
        if (HasFlatEnds && SameValue(a, b)) return a + k * Offset(u);
        return a + (b - a) * Evaluate(u);
    }

    /// <summary>
    /// 这一段属于哪种情况 (见类说明): 1 自动、2 用幅度、3 不动、4 走不到 B。<paramref name="a"/>、<paramref name="b"/> 是一个分量的两端值。
    /// </summary>
    public int CaseOf(double a, double b) =>
        (SameValue(a, b), HasFlatEnds) switch
        {
            (false, false) => 1,
            (true, true) => 2,
            (true, false) => 3,
            (false, true) => 4,
        };

    /// <summary>两端值太接近, 算作相同 (见 <see cref="MinEndpointGap"/>、<see cref="HasFlatEnds"/>)。</summary>
    public static bool TooClose(double fa, double fb) =>
        Math.Abs(fb - fa) <= MinEndpointGap * Math.Max(1, Math.Max(Math.Abs(fa), Math.Abs(fb)));

    /// <summary>截取界限 (见 <see cref="ValueLimit"/>): 按有限的端点值定尺度; 太大时取 double 最大值的千分之一 (归一化时不溢出)。</summary>
    public static double LimitFor(double fa, double fb, double factor)
    {
        double scale = 1;
        if (double.IsFinite(fa)) scale = Math.Max(scale, Math.Abs(fa));
        if (double.IsFinite(fb)) scale = Math.Max(scale, Math.Abs(fb));
        return Math.Min(factor * scale, double.MaxValue / 1e3);
    }

    /// <summary>把 f 的值截到 [−<paramref name="limit"/>, <paramref name="limit"/>] (±∞ 也截); NaN 原样。</summary>
    public static double Clamp(double v, double limit) => v > limit ? limit : v < -limit ? -limit : v;

    /// <summary>
    /// 端点和定义域内的采样都不是 NaN、两端 (截取后) 不同时截到同一侧。两端相同不是错误 (见 <see cref="HasFlatEnds"/>)。
    /// 有值被截取时 (端点或定义域内) 在 <paramref name="warning"/> 里给出位置 (见 <see cref="FindSpots"/>)。
    /// </summary>
    private static string? Check(Func<double, double> fn, double a, double b, double rawA, double rawB, double fa, double fb,
        double limit, out string? warning, out IReadOnlyList<double> spots)
    {
        warning = null;
        spots = [];
        if (double.IsNaN(rawA)) return $"f(a) 无定义: f({Num(a)}) = NaN";
        if (double.IsNaN(rawB)) return $"f(b) 无定义: f({Num(b)}) = NaN";

        var xs = new double[CheckSamples + 1];
        var vs = new double[CheckSamples + 1];
        for (int i = 0; i <= CheckSamples; i++)
        {
            double x = i == 0 ? a : i == CheckSamples ? b : a + (b - a) * i / CheckSamples;
            double v = i == 0 ? rawA : i == CheckSamples ? rawB : fn(x);
            if (double.IsNaN(v)) return $"定义域内有无定义的值 (x = {Num(x)})";
            xs[i] = x;
            vs[i] = v;
        }

        // 两端都被截到同一侧 (例如 1/x² 两端都是 +∞): 截取后相等, 不是"太接近"而是都太大
        if (Math.Abs(rawA) > limit && Math.Abs(rawB) > limit && fa == fb)
            return $"f(a) 和 f(b) 都取值过大 (同为 {(fa > 0 ? "+" : "−")}∞ 方向), 无法归一化";
        var found = FindSpots(fn, a, b, xs, vs, limit, out int total);
        if (total > 0)
        {
            spots = found;
            string where = string.Join("、", found.Take(MaxReportedSpots).Select(x => "x ≈ " + Num(x))) + (total > MaxReportedSpots ? " 等" : "");
            warning = $"在 {where} 附近取值过大, 已限制在 ±{LimitText(limit)}";
        }
        return null;
    }

    /// <summary>
    /// 找出 |f| 超过界限的位置。均匀采样只能看到落在采样点上的值: 奇点正好在两个采样点之间时 (例如 1/x 在 [−1, 1.5] 上,
    /// x = 0 不是采样点, 最近的采样只有 ±200 左右), 采样里看不出来, 但求值时离奇点足够近的地方照样会被截取。
    /// 所以在采样之间再细查两类可疑的地方:
    /// <list type="bullet">
    /// <item>|f| 的局部最大 (例如 1/x²、1/(x² + ε) 的尖峰): 在它两侧的采样之间用黄金分割法找 |f| 的最大值;</item>
    /// <item>相邻采样差的局部最大 (例如 1/x、tan 这种两侧异号的奇点, 或叠加在很陡的背景上的奇点): 二分, 每次留下差更大的一半。
    /// 平滑函数每次二分差都减半, 一两步就停; 奇点处差越分越大, 一直追到奇点。</item>
    /// </list>
    /// 只有真的算出 |f| 超过界限才算, 所以 exp(x) 在 [0, 20] 上这种平滑但增长很快的函数不会误报。
    /// 相距不到 1.5 个采样间隔的位置算同一处 (取 |f| 最大的点), 按从 a 到 b 的顺序返回 (位置已取整, 见 <see cref="RoundSpot"/>);
    /// <paramref name="total"/> 为处数。
    /// </summary>
    private static List<double> FindSpots(Func<double, double> fn, double a, double b, double[] xs, double[] vs, double limit, out int total)
    {
        int n = xs.Length - 1;
        var hits = new List<(double X, double Mag)>();
        for (int i = 0; i <= n; i++)
            if (Math.Abs(vs[i]) > limit) hits.Add((xs[i], Math.Abs(vs[i])));

        // |f| 的局部最大 (至少一侧严格更大, 平台不算)。已经超过界限的采样也细查, 找出奇点的准确位置
        for (int i = 0; i <= n; i++)
        {
            double m = Math.Abs(vs[i]);
            if (double.IsInfinity(m)) continue; // 正好落在奇点上: 位置就是它
            double left = i > 0 ? Math.Abs(vs[i - 1]) : double.NegativeInfinity;
            double right = i < n ? Math.Abs(vs[i + 1]) : double.NegativeInfinity;
            if (m < left || m < right || (m == left && m == right)) continue;
            int lo = Math.Max(0, i - 1), hi = Math.Min(n, i + 1);
            if (GoldenMax(fn, xs[lo], xs[hi]) is { } peak && peak.Mag > limit) hits.Add(peak);
        }

        // 相邻采样差的局部最大
        for (int i = 0; i < n; i++)
        {
            if (!double.IsFinite(vs[i]) || !double.IsFinite(vs[i + 1])) continue;
            double j = Math.Abs(vs[i + 1] - vs[i]);
            double left = i > 0 ? Math.Abs(vs[i] - vs[i - 1]) : double.NegativeInfinity;
            double right = i < n - 1 ? Math.Abs(vs[i + 2] - vs[i + 1]) : double.NegativeInfinity;
            if (j == 0 || j < left || j < right || (j == left && j == right)) continue;
            if (JumpBisect(fn, xs[i], vs[i], xs[i + 1], vs[i + 1]) is { } peak && peak.Mag > limit) hits.Add(peak);
        }

        // 合并相近的, 按从 a 到 b 排
        double span = b - a, gap = 1.5 / n;
        hits.Sort((p, q) => ((p.X - a) / span).CompareTo((q.X - a) / span));
        var result = new List<double>();
        int k = 0;
        while (k < hits.Count)
        {
            var best = hits[k];
            double lastT = (hits[k].X - a) / span;
            int j = k + 1;
            while (j < hits.Count && (hits[j].X - a) / span - lastT <= gap)
            {
                lastT = (hits[j].X - a) / span;
                if (hits[j].Mag > best.Mag) best = hits[j];
                j++;
            }
            result.Add(RoundSpot(best.X, a, b));
            k = j;
        }
        total = result.Count;
        return result;
    }

    /// <summary>
    /// 在 [lo, hi] 上用黄金分割法找 |f| 的最大值, 返回算到的 |f| 最大的点 (全是 NaN 时为 null)。
    /// 平滑的峰很快收敛 (每 10 步 |f| 的最大值几乎不再变大就停), 奇点处 |f| 一直变大, 一直追到区间缩到机器精度 (最多约 80 步)。
    /// </summary>
    private static (double X, double Mag)? GoldenMax(Func<double, double> fn, double lo, double hi)
    {
        const double R = 0.6180339887498949;
        if (lo > hi) (lo, hi) = (hi, lo);
        double c = hi - R * (hi - lo), d = lo + R * (hi - lo);
        double fc = Mag(c), fd = Mag(d);
        (double X, double Mag) best = fc >= fd ? (c, fc) : (d, fd);
        double checkpoint = best.Mag;
        for (int it = 1; it <= 200; it++)
        {
            if (fc >= fd)
            {
                hi = d; d = c; fd = fc;
                c = hi - R * (hi - lo);
                if (c <= lo || c >= d) break;
                fc = Mag(c);
                if (fc > best.Mag) best = (c, fc);
            }
            else
            {
                lo = c; c = d; fc = fd;
                d = lo + R * (hi - lo);
                if (d >= hi || d <= c) break;
                fd = Mag(d);
                if (fd > best.Mag) best = (d, fd);
            }
            if (double.IsPositiveInfinity(best.Mag)) break;
            if (it % 10 == 0)
            {
                if (best.Mag <= checkpoint * (1 + 1e-9)) break; // 平滑的峰: 已收敛
                checkpoint = best.Mag;
            }
        }
        return best.Mag >= 0 ? best : null;

        double Mag(double x)
        {
            double v = Math.Abs(fn(x));
            return double.IsNaN(v) ? -1 : v;
        }
    }

    /// <summary>
    /// 在 [x0, x1] 上二分, 每次留下两端差更大的一半, 返回中点里 |f| 最大的点 (一步也没走时为 null)。
    /// 差不再明显变大 (小于上一步的 3/4, 平滑函数每步约减半) 时停; 奇点处差越来越大, 一直追到区间缩到机器精度。
    /// </summary>
    private static (double X, double Mag)? JumpBisect(Func<double, double> fn, double x0, double f0, double x1, double f1)
    {
        double jump = Math.Abs(f1 - f0);
        (double X, double Mag)? best = null;
        for (int it = 0; it < 200; it++)
        {
            double m = x0 + (x1 - x0) / 2;
            if (m == x0 || m == x1) break;
            double fm = fn(m);
            if (double.IsNaN(fm)) break;
            if (best is not { } b || Math.Abs(fm) > b.Mag) best = (m, Math.Abs(fm));
            if (double.IsInfinity(fm)) break;
            double jl = Math.Abs(fm - f0), jr = Math.Abs(f1 - fm), next;
            if (jl >= jr) { x1 = m; f1 = fm; next = jl; }
            else { x0 = m; f0 = fm; next = jr; }
            if (next < 0.75 * jump) break;
            jump = next;
        }
        return best;
    }

    /// <summary>警告里的位置取整到定义域宽度的万分之一左右 (细查找到的点离奇点只差机器精度, 例如 1e-13 显示为 0)。</summary>
    private static double RoundSpot(double x, double a, double b)
    {
        double step = Math.Pow(10, Math.Floor(Math.Log10(Math.Abs(b - a))) - 4);
        double r = Math.Round(x / step) * step;
        return r == 0 ? 0 : double.Parse(r.ToString("G6", System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string Num(double v) => v.ToString("G6", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>截取界限的显示形式, 例如 1e+4、4.852e+14。</summary>
    public static string LimitText(double limit) => limit.ToString("0.###e+0", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>倍数的显示形式: 10 的整数次幂写成 1e4, 其余写精确值 (可原样读回), 例如 25000。</summary>
    public static string FactorText(double factor)
    {
        if (factor > 0 && double.IsFinite(factor))
        {
            double k = Math.Round(Math.Log10(factor));
            if (k >= 1 && Math.Pow(10, k) == factor) return "1e" + k.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        return factor.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
    }

    public bool Equals(MathEasing? other) =>
        other is not null && other.Expression == Expression && other.DomainStart.Equals(DomainStart) && other.DomainEnd.Equals(DomainEnd)
        && other.EffectiveLimitFactor.Equals(EffectiveLimitFactor)
        && other.AmplitudeX.Equals(AmplitudeX) && other.AmplitudeY.Equals(AmplitudeY);

    public override int GetHashCode() => HashCode.Combine(Expression, DomainStart, DomainEnd);
}

/// <summary>Gauss–Legendre 数值积分 (分 4 段, 每段 5 点), 对平滑缓动曲线误差远小于 1e-6。</summary>
internal static class Quadrature
{
    private static readonly double[] Nodes = [0, -0.5384693101056831, 0.5384693101056831, -0.9061798459386640, 0.9061798459386640];
    private static readonly double[] Weights = [0.5688888888888889, 0.4786286704993665, 0.4786286704993665, 0.2369268850561891, 0.2369268850561891];

    public static double Integrate(Func<double, double> f, double a, double b, int panels = 4) =>
        Integrate(f, static (g, x) => g(x), a, b, panels);

    /// <summary>同上, 被积函数带一个参数 (配合 static lambda, 每次调用不分配委托; 速度积分每帧要调用很多次)。</summary>
    public static double Integrate<TState>(TState state, Func<TState, double, double> f, double a, double b, int panels = 4)
    {
        if (a == b) return 0;
        double h = (b - a) / panels, sum = 0;
        for (int p = 0; p < panels; p++)
        {
            double mid = a + h * (p + 0.5), half = h / 2;
            for (int i = 0; i < Nodes.Length; i++) sum += Weights[i] * f(state, mid + half * Nodes[i]) * half;
        }
        return sum;
    }
}
