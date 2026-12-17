using Axphi.Core.Model;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>note 行的簇 (<see cref="NoteClusters"/>): 叠在一起画成一个图形的 note。</summary>
[TestClass]
public sealed class NoteClustersTests
{
    private const double Row = 22;

    private static NoteSpan Tap(double ms, int lane = 0, int lanes = 1) => new(new Note(), ms, ms, false, false, NoteKind.Tap, lane, lanes);

    [TestMethod]
    public void CloserThanOneDiamond_SameCluster()
    {
        // 0.1 px/ms: 菱形宽 11px = 110ms
        var spans = new[] { Tap(0), Tap(50), Tap(109), Tap(110), Tap(300) };
        var clusters = NoteClusters.Build(spans, Row, 0.1);
        CollectionAssert.AreEqual(new[] { 0, 1, 2 }, clusters[0].Members);
        CollectionAssert.AreEqual(new[] { 3 }, clusters[1].Members, "恰好一个菱形宽: 不叠, 另开一簇");
        CollectionAssert.AreEqual(new[] { 4 }, clusters[2].Members);
        Assert.AreEqual(0, clusters[0].AnchorMs);
        Assert.AreEqual(110, clusters[1].AnchorMs);
    }

    [TestMethod]
    public void DenseStream_DoesNotChainIntoOneCluster()
    {
        // 每 40ms 一个 (4px): 从每簇第一个起算, 每簇最多 3 个, 不会把整串连成一簇
        var spans = Enumerable.Range(0, 9).Select(i => Tap(i * 40)).ToArray();
        var clusters = NoteClusters.Build(spans, Row, 0.1);
        Assert.HasCount(3, clusters);
        Assert.IsTrue(clusters.All(c => c.Count == 3));
        // 相邻两簇的锚点至少隔一个菱形宽: 画出来不会重叠
        for (int i = 1; i < clusters.Length; i++)
            Assert.IsGreaterThanOrEqualTo(NoteClusters.DiamondSize, (clusters[i].AnchorMs - clusters[i - 1].AnchorMs) * 0.1);
    }

    [TestMethod]
    public void ZoomingIn_SplitsClusters()
    {
        var spans = new[] { Tap(0), Tap(20) };
        Assert.HasCount(1, NoteClusters.Build(spans, Row, 0.1));
        Assert.HasCount(2, NoteClusters.Build(spans, Row, 1));
    }

    [TestMethod]
    public void Lanes_ClusterSeparately_CollapsedUsesWholeRow()
    {
        // 两道 (行高 22 够分): 同一时刻的两个 note 各在各的道里, 不叠
        var two = new[] { Tap(0, 0, 2), Tap(0, 1, 2) };
        var c2 = NoteClusters.Build(two, Row, 0.1);
        Assert.HasCount(2, c2);
        Assert.IsTrue(c2.All(c => c.Count == 1));
        Assert.AreEqual(10.0 / 11, c2[0].Scale, 1e-9, "道高 10px: 菱形缩小");
        Assert.AreNotEqual(c2[0].BandOffset, c2[1].BandOffset);

        // 四道在默认行高下收起: 整行, 叠成一簇; 和旁边不分道的 note (也是整行) 也能叠在一起
        var four = new[] { Tap(0, 0, 4), Tap(0, 1, 4), Tap(0, 2, 4), Tap(0, 3, 4), Tap(60) };
        var c4 = NoteClusters.Build(four, Row, 0.1);
        Assert.HasCount(1, c4);
        Assert.AreEqual(5, c4[0].Count);
        Assert.AreEqual((0.0, Row, 1.0), (c4[0].BandOffset, c4[0].BandHeight, c4[0].Scale));
    }

    [TestMethod]
    public void SmallerDiamondsInThinLanes_ReachLess()
    {
        // 三道: 每道约 6.7px, 菱形缩到约 0.6, 宽约 6.7px = 67ms
        var spans = new[] { Tap(0, 0, 3), Tap(50, 0, 3), Tap(100, 0, 3), Tap(0, 1, 3), Tap(0, 2, 3) };
        var clusters = NoteClusters.Build(spans, Row, 0.1);
        var lane0 = clusters.Where(c => c.BandOffset == clusters.Min(x => x.BandOffset)).ToArray();
        Assert.HasCount(2, lane0);
        CollectionAssert.AreEqual(new[] { 0, 1 }, lane0[0].Members);
        CollectionAssert.AreEqual(new[] { 2 }, lane0[1].Members);
        Assert.AreEqual(2, clusters.Count(c => c.AnchorMs == 0 && c.BandOffset != lane0[0].BandOffset));
    }

    [TestMethod]
    public void SortedByAnchor_EmptyInput()
    {
        Assert.IsEmpty(NoteClusters.Build([], Row, 0.1));
        var spans = new[] { Tap(0, 0, 2), Tap(10, 0, 2), Tap(5, 1, 2) };
        var clusters = NoteClusters.Build(spans, Row, 0.1);
        CollectionAssert.AreEqual(clusters.Select(c => c.AnchorMs).OrderBy(x => x).ToArray(), clusters.Select(c => c.AnchorMs).ToArray());
        Assert.AreEqual(0, NoteClusters.LowerBound(clusters, -1));
        Assert.AreEqual(clusters.Length, NoteClusters.LowerBound(clusters, 1e9));
    }
}
