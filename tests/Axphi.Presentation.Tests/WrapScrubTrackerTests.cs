using Axphi.Presentation.Input;

namespace Axphi.Presentation.Tests;

/// <summary>
/// 拖动数值时的屏幕边缘回环 (同旧版 / Blender): 光标碰到边缘瞬移到对边, 累计位移和光标的真实移动一致, 瞬移本身不产生位移。
/// 屏幕: 物理像素 [0, 1920) × [0, 1080), 回环边距 4。
/// </summary>
[TestClass]
public sealed class WrapScrubTrackerTests
{
    private static readonly WrapArea Screen = new(0, 0, 1920, 1080);

    /// <summary>模拟平台: 按 tracker 的要求瞬移光标, 并在之后的移动里报告瞬移后的位置。</summary>
    private sealed class Sim
    {
        public readonly WrapScrubTracker Tracker = new();
        public double X, Y, SumX, SumY;
        public int Warps;

        public Sim(double x, double y, WrapArea? area = null)
        {
            X = x;
            Y = y;
            Tracker.Begin(x, y, area ?? Screen);
        }

        /// <summary>用户把鼠标移动 (dx, dy); 光标被夹在屏幕内 (同系统)。</summary>
        public WrapMove MoveBy(double dx, double dy)
        {
            X = Math.Clamp(X + dx, Screen.Left, Screen.Right - 1);
            Y = Math.Clamp(Y + dy, Screen.Top, Screen.Bottom - 1);
            return Report(X, Y);
        }

        /// <summary>系统报告一次指针移动 (可能是排队的旧事件); 需要时执行瞬移, 并像 Windows 一样产生一次落点处的合成移动。</summary>
        public WrapMove Report(double x, double y, bool synthesize = true)
        {
            var m = Tracker.Move(x, y);
            SumX += m.DeltaX;
            SumY += m.DeltaY;
            if (m.Warp)
            {
                Warps++;
                X = m.WarpX;
                Y = m.WarpY;
                Tracker.Warped(X, Y);
                if (synthesize)
                {
                    var synthetic = Tracker.Move(X, Y);
                    Assert.AreEqual(0, synthetic.DeltaX, "瞬移产生的合成移动不计入");
                    Assert.AreEqual(0, synthetic.DeltaY);
                    Assert.IsFalse(synthetic.Warp);
                }
            }
            return m;
        }
    }

    [TestMethod]
    public void NoEdge_DeltasAreRelativeMoves()
    {
        var sim = new Sim(500, 500);
        Assert.AreEqual(new WrapMove(10, -3), sim.MoveBy(10, -3));
        Assert.AreEqual(new WrapMove(-25, 0), sim.MoveBy(-25, 0));
        Assert.AreEqual(-15, sim.SumX);
        Assert.AreEqual(0, sim.Warps);
    }

    [TestMethod]
    public void RightEdge_WrapsToLeft_TotalDeltaMatchesHandMovement()
    {
        var sim = new Sim(1800, 500);
        double hand = 0;
        for (int i = 0; i < 300; i++) // 往右一共 3000px, 比屏幕宽
        {
            sim.MoveBy(10, 0);
            hand += 10;
        }
        Assert.IsGreaterThanOrEqualTo(1, sim.Warps);
        // 光标在边缘被夹住的那几像素拿不回来 (系统就是这么夹的), 此外没有任何跳变
        Assert.AreEqual(hand, sim.SumX, 10 * sim.Warps);
        Assert.IsLessThan(1920.0, sim.X);
    }

    [TestMethod]
    public void RightEdge_ExactAccounting_NoJumpAcrossWarp()
    {
        var sim = new Sim(1900, 300);
        var m = sim.MoveBy(15, 0); // 到 1915 (≥ 1919 - 4)
        Assert.AreEqual(15, m.DeltaX);
        Assert.IsTrue(m.Warp);
        Assert.AreEqual(4, m.WarpX, "落在左边, 离边缘 4px");
        Assert.AreEqual(300, m.WarpY, "竖直方向不动");
        Assert.AreEqual(new WrapMove(7, 0), sim.MoveBy(7, 0), "瞬移后照常累加, 不会出现约 -1900 的位移");
        Assert.AreEqual(22, sim.SumX);
    }

    [TestMethod]
    public void LeftEdge_WrapsToRight()
    {
        var sim = new Sim(20, 300);
        var m = sim.MoveBy(-18, 0); // 到 2
        Assert.IsTrue(m.Warp);
        Assert.AreEqual(1915, m.WarpX);
        Assert.AreEqual(new WrapMove(-5, 0), sim.MoveBy(-5, 0));
        Assert.AreEqual(-23, sim.SumX);
    }

    [TestMethod]
    public void TopAndBottomEdges_WrapVertically_HorizontalDeltaUnaffected()
    {
        var sim = new Sim(800, 1070);
        var m = sim.MoveBy(3, 8); // 到 y = 1078 (≥ 1079 - 4)
        Assert.IsTrue(m.Warp);
        Assert.AreEqual(803, m.WarpX, "只回环越界的方向");
        Assert.AreEqual(4, m.WarpY);
        Assert.AreEqual(new WrapMove(2, 6), sim.MoveBy(2, 6));
        Assert.AreEqual(5, sim.SumX);
        Assert.AreEqual(14, sim.SumY);

        var up = new Sim(800, 10);
        var mu = up.MoveBy(0, -8);
        Assert.IsTrue(mu.Warp);
        Assert.AreEqual(1075, mu.WarpY);
    }

    [TestMethod]
    public void StaleEventsQueuedBeforeWarp_AreCounted_DoNotWarpAgain()
    {
        var sim = new Sim(1900, 300);
        var m = sim.Report(1916, 300, synthesize: false);
        Assert.IsTrue(m.Warp);
        Assert.IsTrue(sim.Tracker.IsWarpPending);
        // 瞬移生效前就排队的事件: 还在右边缘, 照常累加, 不再触发回环
        var stale = sim.Tracker.Move(1918, 301);
        Assert.AreEqual(new WrapMove(2, 1), stale);
        // 瞬移后的第一个事件: 从落点 (4, 300) 起算
        var fresh = sim.Tracker.Move(9, 300);
        Assert.AreEqual(new WrapMove(5, 0), fresh);
        Assert.IsFalse(sim.Tracker.IsWarpPending);
    }

    [TestMethod]
    public void WarpThatNeverArrives_RetriedAfterStaleLimit_NotStuckAtWall()
    {
        var t = new WrapScrubTracker();
        t.Begin(1900, 300, Screen);
        Assert.IsTrue(t.Move(1917, 300).Warp);
        t.Warped(4, 300); // 系统说落在了 4, 其实光标还在右墙边 (瞬移丢了)
        WrapMove m = default;
        for (int i = 0; i < WrapScrubTracker.StalePendingLimit; i++) m = t.Move(1919, 300);
        Assert.IsTrue(m.Warp, "一直停在右墙边: 不再等那次瞬移, 再回环一次");
        Assert.AreEqual(4, m.WarpX);
    }

    [TestMethod]
    public void PinnedAtWall_ZeroDelta_StillWarps()
    {
        // 回环被跳过 (例如还在等上一次瞬移) 时光标已经贴墙; 之后再往外推, 系统报告的 x 不变 (位移 0)
        var t = new WrapScrubTracker();
        t.Begin(1919, 500, Screen);
        var m = t.Move(1919, 502); // 横向位移 0, 但贴在最右一像素上
        Assert.IsTrue(m.Warp);
        Assert.AreEqual(4, m.WarpX);
        Assert.AreEqual(502, m.WarpY);
    }

    [TestMethod]
    public void LandedPositionDiffersFromRequest_UsesActualLanding()
    {
        var t = new WrapScrubTracker();
        t.Begin(1900, 300, Screen);
        var m = t.Move(1917, 300);
        Assert.IsTrue(m.Warp);
        t.Warped(10, 300); // 被系统夹到了 10 而不是 4
        Assert.AreEqual(new WrapMove(0, 0), t.Move(10, 300));
        Assert.AreEqual(new WrapMove(3, 0), t.Move(13, 300));
    }

    [TestMethod]
    public void MovingAwayFromEdgeInsideMargin_DoesNotWarp()
    {
        var sim = new Sim(1, 500); // 从左边缘附近开始拖
        var m = sim.MoveBy(2, 0); // 往里走
        Assert.IsFalse(m.Warp);
        Assert.AreEqual(2, m.DeltaX);
    }

    [TestMethod]
    public void NoArea_NeverWraps_JustAccumulates()
    {
        var t = new WrapScrubTracker();
        t.Begin(1900, 300, null);
        Assert.IsNull(t.Area);
        Assert.AreEqual(new WrapMove(19, 0), t.Move(1919, 300));
        Assert.AreEqual(new WrapMove(500, 0), t.Move(2419, 300), "不回环时也没有跳变过滤");
    }

    [TestMethod]
    public void WarpFailed_StopsWrapping_KeepsAccumulating()
    {
        var t = new WrapScrubTracker();
        t.Begin(1900, 300, Screen);
        Assert.IsTrue(t.Move(1917, 300).Warp);
        t.WarpFailed();
        Assert.IsNull(t.Area);
        Assert.IsFalse(t.IsWarpPending);
        var m = t.Move(1919, 300);
        Assert.AreEqual(new WrapMove(2, 0), m);
    }

    [TestMethod]
    public void UnexplainedJump_OverHalfScreen_IsIgnored()
    {
        var t = new WrapScrubTracker();
        t.Begin(500, 500, Screen);
        Assert.AreEqual(new WrapMove(0, 0), t.Move(1500, 500), "来历不明的大跳不计入");
        Assert.AreEqual(new WrapMove(5, 0), t.Move(1505, 500), "以跳变后的位置为新的起点");
    }

    [TestMethod]
    public void AdjacentMonitor_PastEdge_WrapsBackOntoThisScreen()
    {
        // 右边还接着一块屏幕: 光标一下子越过边缘到了 1950
        var t = new WrapScrubTracker();
        t.Begin(1900, 300, Screen);
        var m = t.Move(1950, 300);
        Assert.AreEqual(50, m.DeltaX);
        Assert.IsTrue(m.Warp);
        Assert.AreEqual(4, m.WarpX);
    }

    [TestMethod]
    public void TinyArea_DisablesWrap()
    {
        var t = new WrapScrubTracker();
        t.Begin(5, 5, new WrapArea(0, 0, 10, 10));
        Assert.IsNull(t.Area);
    }
}
