namespace Axphi.Presentation.Input;

/// <summary>光标可以回环的范围 (屏幕坐标, 物理像素)。<see cref="Right"/>、<see cref="Bottom"/> 不含在内。</summary>
public readonly record struct WrapArea(double Left, double Top, double Right, double Bottom)
{
    public double Width => Right - Left;
    public double Height => Bottom - Top;
}

/// <summary>一次指针移动的结果: 计入拖动的位移; <see cref="Warp"/> 为 true 时视图要把光标瞬移到 (<see cref="WarpX"/>, <see cref="WarpY"/>)。</summary>
public readonly record struct WrapMove(double DeltaX, double DeltaY, bool Warp = false, double WarpX = 0, double WarpY = 0);

/// <summary>
/// 拖动数值时的屏幕边缘回环 (同旧版 DraggableValueBox / Blender): 光标碰到屏幕边缘时瞬移到对边, 拖动继续, 数值不跳。
/// 左右、上下都回环; 位移照常按两个方向报告, 用哪个方向由调用方决定 (数值框只用横向)。
/// <para>只做位移的计算, 不碰平台: 坐标都是屏幕物理像素 (与平台的光标坐标一致)。
/// 流程: <see cref="Begin"/> → 每次指针移动 <see cref="Move"/>; 返回要瞬移时, 视图移动光标后调用 <see cref="Warped"/>
/// (实际落点), 移动不了则调用 <see cref="WarpFailed"/>, 本次拖动不再回环。</para>
/// <para>瞬移的合成移动不计入位移: 瞬移后的第一个 (离落点比离原位置近的) 移动从落点开始算;
/// 瞬移前就已经排队、还停在原来边缘的移动照常累加, 但不会再触发回环。</para>
/// </summary>
public sealed class WrapScrubTracker
{
    /// <summary>离边缘多少像素就回环 (同旧版); 落点也离对边这么远, 免得一落下就又回环。</summary>
    public const double EdgeMargin = 4;

    /// <summary>
    /// 瞬移后连续这么多个移动仍停在原来那边, 就认为这次瞬移没有生效 (系统丢了、或落点读错了), 不再等它:
    /// 否则光标停在墙边时永远不会再回环 ("撞墙")。排队的旧事件通常只有一两个。
    /// </summary>
    public const int StalePendingLimit = 3;

    private double _lastX, _lastY;
    private bool _pending;
    private int _staleCount;
    private double _fromX, _fromY, _toX, _toY;

    /// <summary>诊断日志 (可选): 回环、放弃等待瞬移、忽略跳变时各记一行。</summary>
    public Action<string>? Log { get; set; }

    /// <summary>回环的范围; null 表示不回环 (平台不支持移动光标, 或屏幕未知)。</summary>
    public WrapArea? Area { get; private set; }

    /// <summary>是否在等瞬移后的第一个移动。</summary>
    public bool IsWarpPending => _pending;

    /// <summary>开始一次拖动: 从 (<paramref name="x"/>, <paramref name="y"/>) 起算。</summary>
    public void Begin(double x, double y, WrapArea? area)
    {
        _lastX = x;
        _lastY = y;
        _pending = false;
        _staleCount = 0;
        Log?.Invoke($"begin ({x}, {y}) area={area}");
        // 屏幕太小 (边距占满) 时回环没有意义
        Area = area is { } a && a.Width > EdgeMargin * 4 && a.Height > EdgeMargin * 4 ? a : null;
    }

    /// <summary>指针移动到 (<paramref name="x"/>, <paramref name="y"/>)。</summary>
    public WrapMove Move(double x, double y)
    {
        if (_pending)
        {
            // 还停在原来那边: 瞬移生效前就已排队的移动, 照常累加, 但不再回环
            if (Dist2(x, y, _fromX, _fromY) < Dist2(x, y, _toX, _toY))
            {
                if (++_staleCount < StalePendingLimit) return Step(x, y, allowWarp: false);
                // 一直停在原来那边: 这次瞬移没生效, 不再等, 照常判断 (还在墙边就再回环一次)
                Log?.Invoke($"warp to ({_toX}, {_toY}) never arrived, still at ({x}, {y}); retry");
                _pending = false;
                return Step(x, y, allowWarp: true);
            }
            // 瞬移后的移动: 从落点开始算 (落点本身就是瞬移产生的合成移动, 位移为 0)
            _pending = false;
            _lastX = _toX;
            _lastY = _toY;
        }
        return Step(x, y, allowWarp: true);
    }

    /// <summary>视图已把光标瞬移, 实际落在 (<paramref name="x"/>, <paramref name="y"/>) (可能被系统夹住, 和请求的不完全一样)。</summary>
    public void Warped(double x, double y)
    {
        if (!_pending) return;
        if (x != _toX || y != _toY) Log?.Invoke($"landed at ({x}, {y})");
        _toX = x;
        _toY = y;
    }

    /// <summary>平台移动不了光标: 本次拖动不再回环, 位移照常累加。</summary>
    public void WarpFailed()
    {
        Log?.Invoke("warp failed; wrapping off for this drag");
        _pending = false;
        Area = null;
    }

    private WrapMove Step(double x, double y, bool allowWarp)
    {
        double dx = x - _lastX, dy = y - _lastY;
        double prevX = _lastX, prevY = _lastY;
        _lastX = x;
        _lastY = y;
        if (Area is not { } a) return new WrapMove(dx, dy);

        // 安全网 (同旧版): 来历不明的跳变 (超过半个屏幕, 比如系统自己挪了光标) 不计入, 免得数值大跳
        if (Math.Abs(dx) > a.Width / 2 || Math.Abs(dy) > a.Height / 2)
        {
            Log?.Invoke($"ignored jump ({prevX}, {prevY}) -> ({x}, {y})");
            return new WrapMove(0, 0);
        }
        if (!allowWarp) return new WrapMove(dx, dy);

        // 只在朝边缘移动时回环: 从边缘附近开始拖、往里走时不会被甩到对边。
        // 光标已经贴在最外一像素上时, 再往外推系统报告的位移是 0, 也算朝边缘 (否则贴墙之后永远回环不了)
        double right = a.Right - 1 - EdgeMargin, bottom = a.Bottom - 1 - EdgeMargin;
        bool atLeft = x <= a.Left && prevX <= a.Left, atRight = x >= a.Right - 1 && prevX >= a.Right - 1;
        bool atTop = y <= a.Top && prevY <= a.Top, atBottom = y >= a.Bottom - 1 && prevY >= a.Bottom - 1;
        double tx = x, ty = y;
        bool warp = false;
        if ((dx < 0 || atLeft) && x <= a.Left + EdgeMargin) { tx = right; warp = true; }
        else if ((dx > 0 || atRight) && x >= right) { tx = a.Left + EdgeMargin; warp = true; }
        if ((dy < 0 || atTop) && y <= a.Top + EdgeMargin) { ty = bottom; warp = true; }
        else if ((dy > 0 || atBottom) && y >= bottom) { ty = a.Top + EdgeMargin; warp = true; }
        if (!warp) return new WrapMove(dx, dy);

        // 只回环越界的那个方向, 另一个方向夹回屏幕内 (跨到相邻显示器时也落在这块屏幕上)
        tx = Math.Clamp(tx, a.Left, a.Right - 1);
        ty = Math.Clamp(ty, a.Top, a.Bottom - 1);
        _pending = true;
        _staleCount = 0;
        Log?.Invoke($"warp ({x}, {y}) -> ({tx}, {ty})");
        _fromX = x;
        _fromY = y;
        _toX = tx;
        _toY = ty;
        return new WrapMove(dx, dy, true, tx, ty);
    }

    private static double Dist2(double x1, double y1, double x2, double y2) =>
        (x1 - x2) * (x1 - x2) + (y1 - y2) * (y1 - y2);
}
