using Axphi.Presentation.LineEditor;

namespace Axphi.Presentation.Tests;

[TestClass]
public sealed class HoldPathTests
{
    [TestMethod]
    public void SampleTimes_EndsKeyframesAndDenseOnlyInsideVisibleRange()
    {
        // Hold 0 ~ 1000, 可见 400 ~ 600, 每 50ms 一个; 关键帧在 200 (可见范围外) 和 2000 (Hold 外)
        var t = HoldPath.SampleTimes(0, 1000, 400, 600, 50, [200, 2000]);
        CollectionAssert.AreEqual(new[] { 0, 200 - HoldPath.JumpEpsilonMs, 200, 400, 450, 500, 550, 600, 1000 }, t.ToArray());
    }

    [TestMethod]
    public void SampleTimes_Degenerate()
    {
        CollectionAssert.AreEqual(new[] { 5.0 }, HoldPath.SampleTimes(5, 5, 0, 10, 1, []).ToArray(), "没有长度");
        CollectionAssert.AreEqual(new[] { 0.0, 10 }, HoldPath.SampleTimes(0, 10, 20, 30, 1, []).ToArray(), "不在可见范围里: 只有两端");
        Assert.HasCount(HoldPath.MaxSegments + 1, HoldPath.SampleTimes(0, 1e9, 0, 1e9, 1e-3, []), "采样数有上限");
    }
}
