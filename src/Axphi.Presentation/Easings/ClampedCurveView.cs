using Axphi.Core.Animation;

namespace Axphi.Presentation.Easings;

/// <summary>
/// 曲线飞出显示范围的地方 (单位坐标): 曲线在 (<see cref="X"/>, <see cref="Y"/>) 碰到显示范围的上边或下边,
/// 箭头沿曲线的切线方向 (<see cref="DirX"/>, <see cref="DirY"/>, 单位长度, 纵向向上为正) 指向范围外, 意思是"值继续往这边飞"。
/// 离开范围的地方箭头顺着曲线前进的方向; 从范围外回来的地方箭头逆着前进的方向 (指向它是从哪边飞回来的)。
/// </summary>
public readonly record struct CurveExit(double X, double Y, double DirX, double DirY)
{
    /// <summary>在上边飞出 (箭头朝上)。</summary>
    public bool IsUp => DirY > 0;
}

/// <summary>
/// 被截取的公式曲线 (<see cref="MathEasing.IsClamped"/>, 例如 1/x 在 [−1, 1] 上; 以及值大到上百的公式, 见 <see cref="Applies"/>) 的显示方式:
/// 截取后的值可达上万, 如果照常把纵向范围放大到装下整条曲线, 单位方格会缩成一个点、曲线看起来是一条竖线。
/// 所以纵向范围不再跟着放大, 而是只装下曲线"正常"的部分 (见 <see cref="Build"/>), 飞出去的部分在范围边上剪掉,
/// 剪断处画箭头 (<see cref="CurveExit"/>)。用户拖出来的贝塞尔曲线和过冲正常的公式不走这里, 照旧放大范围装下整条曲线。
/// </summary>
public sealed class ClampedCurveView
{
    /// <summary>
    /// 纵向最多装下 [−<see cref="MaxOvershoot"/>, 1 + <see cref="MaxOvershoot"/>] 即 [−1, 2]: 两头各多出一整个单位,
    /// 远多于正常缓动的过冲 (回弹、弹性大约 ±0.1~0.4), 所以曲线正常的部分都看得见; 单位方格仍占显示高度的三分之一左右。
    /// </summary>
    public const double MaxOvershoot = 1;

    /// <summary>
    /// 没有被截取、但归一化后的值超过 ±<see cref="HugeValue"/> 的公式 (例如把限制倍数改大到不再截取的尖峰 1/(x² + 1e-8))
    /// 也这样显示: 照常放大范围的话单位方格不到显示高度的百分之一, 同样只看得见一条竖线。正常的过冲远小于它, 不受影响。
    /// </summary>
    public const double HugeValue = 100;

    /// <summary>这条曲线是否按这种方式显示: 公式曲线, 有值被截取, 或值大到超过 ±<see cref="HugeValue"/>。</summary>
    public static bool Applies(MathEasing curve)
    {
        if (!curve.IsValid) return false;
        if (curve.IsClamped) return true;
        for (int i = 0; i <= 256; i++)
            if (Math.Abs(curve.Shape(i / 256.0)) > HugeValue) return true;
        return false;
    }

    private ClampedCurveView(double minY, double maxY, (double X, double Y)[] samples,
        IReadOnlyList<(double X, double Y)[]> segments, IReadOnlyList<CurveExit> exits)
    {
        MinY = minY;
        MaxY = maxY;
        Samples = samples;
        Segments = segments;
        Exits = exits;
    }

    /// <summary>纵向显示范围 (含余量)。</summary>
    public double MinY { get; }
    public double MaxY { get; }

    /// <summary>均匀采样 (t, 值), 未剪。</summary>
    public (double X, double Y)[] Samples { get; }

    /// <summary>显示范围内的几段曲线 (每段是一条折线, 在范围边上断开; 断点正好在边上)。</summary>
    public IReadOnlyList<(double X, double Y)[]> Segments { get; }

    /// <summary>飞出 / 飞回的地方, 按 t 的顺序。</summary>
    public IReadOnlyList<CurveExit> Exits { get; }

    /// <summary>
    /// 纵向范围: [0, 1] 加上落在 [−1, 2] 里的采样值, 上下再留 <paramref name="margin"/>。
    /// 超出 [−1, 2] 的采样算"飞出去", 不参与范围; 在范围边上剪断曲线, 每个断点算出切线方向。
    /// </summary>
    public static ClampedCurveView Build(Easing curve, int sampleCount, double margin)
    {
        var samples = new (double X, double Y)[sampleCount + 1];
        double lo = 0, hi = 1;
        for (int i = 0; i <= sampleCount; i++)
        {
            double t = (double)i / sampleCount, y = Eval(curve, t);
            samples[i] = (t, y);
            if (y >= -MaxOvershoot && y <= 1 + MaxOvershoot)
            {
                lo = Math.Min(lo, y);
                hi = Math.Max(hi, y);
            }
        }
        double minY = lo - margin, maxY = hi + margin;
        var walker = new Walker(curve, minY, maxY);
        walker.Run(samples);
        return new ClampedCurveView(minY, maxY, samples, walker.Segments, walker.Exits);
    }

    /// <summary>显示用的值 (<see cref="Easing.Shape"/>: 两端值相同的公式按自身值域缩放)。</summary>
    private static double Eval(Easing curve, double t)
    {
        double y = curve.Shape(t);
        return double.IsFinite(y) ? y : 0;
    }

    /// <summary>沿采样走一遍, 在范围边上剪断。</summary>
    private sealed class Walker(Easing curve, double minY, double maxY)
    {
        /// <summary>两个采样都在范围外且在两侧时 (中间可能穿过范围, 也可能是奇点处的跳变), 最多再细分多少层。</summary>
        private const int MaxDepth = 40;

        /// <summary>估计切线用的步长 (t)。</summary>
        private const double TangentStep = 1e-6;

        private List<(double X, double Y)>? _current;

        public List<(double X, double Y)[]> Segments { get; } = [];
        public List<CurveExit> Exits { get; } = [];

        private bool Inside(double y) => y >= minY && y <= maxY;

        public void Run((double X, double Y)[] samples)
        {
            if (Inside(samples[0].Y)) _current = [samples[0]];
            for (int i = 1; i < samples.Length; i++)
                Step(samples[i - 1].X, samples[i - 1].Y, samples[i].X, samples[i].Y, 0);
            if (_current is { Count: > 1 }) Segments.Add([.. _current]);
            _current = null;
        }

        private void Step(double t0, double y0, double t1, double y1, int depth)
        {
            bool in0 = Inside(y0), in1 = Inside(y1);
            if (in0 && in1)
            {
                (_current ??= [(t0, y0)]).Add((t1, y1));
            }
            else if (in0)
            {
                // 飞出
                var (tc, edge) = Crossing(t0, y0, t1, y1);
                (_current ??= [(t0, y0)]).Add((tc, edge));
                Segments.Add([.. _current]);
                _current = null;
                Exits.Add(Arrow(tc, edge, forward: true));
            }
            else if (in1)
            {
                // 飞回
                var (tc, edge) = Crossing(t1, y1, t0, y0);
                _current = [(tc, edge), (t1, y1)];
                Exits.Add(Arrow(tc, edge, forward: false));
            }
            else if ((y0 < minY) != (y1 < minY) && depth < MaxDepth && t1 - t0 > 1e-12)
            {
                // 一上一下: 细分看中间有没有穿过范围 (奇点处的跳变不会穿过, 细分到底也找不到范围内的点)
                double tm = (t0 + t1) / 2, ym = Eval(curve, tm);
                Step(t0, y0, tm, ym, depth + 1);
                Step(tm, ym, t1, y1, depth + 1);
            }
        }

        /// <summary>从范围内的点 (tIn) 到范围外的点 (tOut) 二分出离开范围的位置, 返回 (t, 碰到的边)。</summary>
        private (double T, double Edge) Crossing(double tIn, double yIn, double tOut, double yOut)
        {
            for (int i = 0; i < 60; i++)
            {
                double tm = (tIn + tOut) / 2;
                if (tm == tIn || tm == tOut) break;
                double ym = Eval(curve, tm);
                if (Inside(ym)) (tIn, yIn) = (tm, ym);
                else (tOut, yOut) = (tm, ym);
            }
            return (tIn, yOut > maxY ? maxY : minY);
        }

        /// <summary>
        /// 断点处的箭头: 切线由断点和范围内侧 (飞出时往前, 飞回时往后) 很近的一点估计, 方向指向范围外。
        /// </summary>
        private CurveExit Arrow(double t, double edge, bool forward)
        {
            double tInner = forward ? Math.Max(0, t - TangentStep) : Math.Min(1, t + TangentStep);
            double dx = t - tInner, dy = edge - Eval(curve, tInner);
            bool up = edge == maxY;
            dy = up ? Math.Abs(dy) : -Math.Abs(dy);
            double len = Math.Sqrt(dx * dx + dy * dy);
            return len > 0 ? new CurveExit(t, edge, dx / len, dy / len) : new CurveExit(t, edge, 0, up ? 1 : -1);
        }
    }
}
