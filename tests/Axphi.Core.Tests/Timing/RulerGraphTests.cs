using Axphi.Core.Timing;

namespace Axphi.Core.Tests.Timing;

[TestClass]
public sealed class RulerGraphTests
{
    private const double Eps = 1e-9;

    private static RulerGraph NewGraph(double bpm = 120) => new(new TempoMap(bpm));

    private static Ruler Tuplet(string id, TimeRef start, TimeRef end, int div, int beats = 1, RulerDomain domain = RulerDomain.Beat) =>
        new() { Id = new RulerId(id), Start = start, End = end, DivisionsPerBeat = div, Beats = beats, Domain = domain };

    [TestMethod]
    public void TimeRef_RoundTripsText()
    {
        var t = TimeRef.Parse("R3:5.25");
        Assert.AreEqual("R3", t.Ruler.Value);
        Assert.AreEqual(5.25, t.Local);
        Assert.AreEqual("R3:5.25", t.ToString());
        Assert.IsFalse(TimeRef.TryParse("R3", out _));
        Assert.IsFalse(TimeRef.TryParse("R-3:1", out _));
        Assert.AreEqual(RulerId.Time, default(TimeRef).Ruler);
    }

    [TestMethod]
    public void Roots_Resolve()
    {
        var g = NewGraph();
        Assert.AreEqual(1500, g.ToMs(TimeRef.Beat(3)), Eps);
        Assert.AreEqual(1500, g.ToMs(TimeRef.Ms(1500)), Eps);
        Assert.AreEqual(3, g.ToBeat(TimeRef.Ms(1500)), Eps);
    }

    [TestMethod]
    public void Triplet_OnB0_IsFractionalLocal()
    {
        var g = NewGraph();
        Assert.AreEqual(500.0 / 3, g.ToMs(TimeRef.Beat(1.0 / 3)), 1e-9);
    }

    [TestMethod]
    public void DerivedRuler_SplitsSpanEvenlyInBeats()
    {
        var g = NewGraph();
        // 拍 4 到拍 6 之间 11 等分 (2 拍, 每拍 11 份 => 22 份)
        g.Add(Tuplet("R1", TimeRef.Beat(4), TimeRef.Beat(6), div: 11, beats: 2));
        Assert.AreEqual(2000, g.ToMs(new TimeRef(new RulerId("R1"), 0)), Eps);
        Assert.AreEqual(3000, g.ToMs(new TimeRef(new RulerId("R1"), 22)), Eps);
        Assert.AreEqual(2000 + 1000.0 * 5 / 22, g.ToMs(new TimeRef(new RulerId("R1"), 5)), Eps);
    }

    [TestMethod]
    public void Dag_SharedDependencies()
    {
        var g = NewGraph();
        g.Add(Tuplet("R1", TimeRef.Beat(0), TimeRef.Beat(4), div: 3, beats: 4));  // 12 份, 每份 1/3 拍
        g.Add(Tuplet("R2", TimeRef.Beat(4), TimeRef.Beat(8), div: 5, beats: 4));  // 20 份
        g.Add(Tuplet("R3", new TimeRef(new RulerId("R1"), 3), new TimeRef(new RulerId("R2"), 5), div: 7));
        // R3 从拍 1 到拍 5, 7 等分
        Assert.AreEqual(500, g.ToMs(new TimeRef(new RulerId("R3"), 0)), Eps);
        Assert.AreEqual(2500, g.ToMs(new TimeRef(new RulerId("R3"), 7)), Eps);
        CollectionAssert.AreEquivalent(new[] { new RulerId("R3") }, g.GetDependents(new RulerId("R2")).ToArray());
        CollectionAssert.AreEquivalent(new[] { new RulerId("R3") }, g.GetDependents(new RulerId("R1")).ToArray());
    }

    [TestMethod]
    public void TempoChange_MovesBeatRulersButNotTimeRoot()
    {
        var tempo = new TempoMap(120);
        var g = new RulerGraph(tempo);
        g.Add(Tuplet("R1", TimeRef.Beat(0), TimeRef.Beat(1), div: 3));
        var r1 = new TimeRef(new RulerId("R1"), 1);
        Assert.AreEqual(500.0 / 3, g.ToMs(r1), Eps);

        tempo.InitialBpm = 60;
        Assert.AreEqual(1000.0 / 3, g.ToMs(r1), Eps);
        Assert.AreEqual(700, g.ToMs(TimeRef.Ms(700)), Eps);
    }

    [TestMethod]
    public void TimeDomainRuler_SplitsInMs_EvenAcrossTempoChange()
    {
        var tempo = new TempoMap(120);
        tempo.AddKeyframe(new TempoKeyframe(TimeRef.Beat(2), 60)); // 1000ms 后变慢
        var g = new RulerGraph(tempo);
        g.Add(Tuplet("R1", TimeRef.Beat(0), TimeRef.Beat(4), div: 4, domain: RulerDomain.Time)); // 0..3000ms
        Assert.AreEqual(750, g.ToMs(new TimeRef(new RulerId("R1"), 1)), Eps);

        g.Add(Tuplet("R2", TimeRef.Beat(0), TimeRef.Beat(4), div: 4, domain: RulerDomain.Beat));
        Assert.AreEqual(500, g.ToMs(new TimeRef(new RulerId("R2"), 1)), Eps);
    }

    [TestMethod]
    public void RulerInsideFreeze_UsesTimeDomain()
    {
        var tempo = new TempoMap(120);
        tempo.AddKeyframe(new TempoKeyframe(TimeRef.Ms(5000), 0));
        tempo.AddKeyframe(new TempoKeyframe(TimeRef.Ms(10000), 120));
        var g = new RulerGraph(tempo);
        g.Add(Tuplet("F", TimeRef.Ms(5000), TimeRef.Ms(10000), div: 5, domain: RulerDomain.Time));
        Assert.AreEqual(7000, g.ToMs(new TimeRef(new RulerId("F"), 2)), Eps);
        Assert.AreEqual(10000, g.ToMs(new TimeRef(new RulerId("F"), 5)), Eps);
    }

    [TestMethod]
    public void RejectsCyclesSelfReferenceAndMissing()
    {
        var g = NewGraph();
        g.Add(Tuplet("R1", TimeRef.Beat(0), TimeRef.Beat(4), 2));
        g.Add(Tuplet("R2", new TimeRef(new RulerId("R1"), 1), TimeRef.Beat(8), 2));

        // R1 改成引用 R2 => 环
        var cyclic = Tuplet("R1", new TimeRef(new RulerId("R2"), 0), TimeRef.Beat(4), 2);
        Assert.IsNotNull(g.Validate(cyclic));
        Assert.ThrowsExactly<InvalidOperationException>(() => g.Replace(cyclic));

        Assert.ThrowsExactly<InvalidOperationException>(() => g.Add(Tuplet("R3", new TimeRef(new RulerId("R3"), 0), TimeRef.Beat(1), 2)));
        Assert.ThrowsExactly<InvalidOperationException>(() => g.Add(Tuplet("R4", new TimeRef(new RulerId("Nope"), 0), TimeRef.Beat(1), 2)));
    }

    [TestMethod]
    public void Remove_BlockedWhileReferenced()
    {
        var g = NewGraph();
        g.Add(Tuplet("R1", TimeRef.Beat(0), TimeRef.Beat(4), 2));
        g.Add(Tuplet("R2", new TimeRef(new RulerId("R1"), 1), TimeRef.Beat(8), 2));

        Assert.IsFalse(g.TryRemove(new RulerId("R1"), out var by));
        CollectionAssert.AreEqual(new[] { new RulerId("R2") }, by.ToArray());
        Assert.IsTrue(g.TryRemove(new RulerId("R2"), out _));
        Assert.IsTrue(g.TryRemove(new RulerId("R1"), out _));
        Assert.IsFalse(g.TryRemove(RulerId.Beat, out _));
    }

    [TestMethod]
    public void ToLocal_InvertsToMs()
    {
        var g = NewGraph();
        g.Add(Tuplet("R1", TimeRef.Beat(4), TimeRef.Beat(6), div: 11, beats: 2));
        var id = new RulerId("R1");
        double ms = g.ToMs(new TimeRef(id, 7));
        Assert.AreEqual(7, g.ToLocal(id, ms), 1e-9);
        Assert.AreEqual(3, g.ToLocal(RulerId.Beat, 1500), 1e-9);
    }

    [TestMethod]
    public void RenamingDoesNotBumpVersion()
    {
        var g = NewGraph();
        g.Add(Tuplet("R1", TimeRef.Beat(0), TimeRef.Beat(4), 2));
        long v = g.Version;
        g.Replace(g.Find(new RulerId("R1"))! with { Name = "triplets" });
        Assert.AreEqual(v, g.Version);
        g.Replace(g.Find(new RulerId("R1"))! with { DivisionsPerBeat = 3 });
        Assert.IsGreaterThan(v, g.Version);
    }

    [TestMethod]
    public void ChangingVisibilityOrSnap_BumpsVersion_AndVersionKeyedDisplayMapFollows()
    {
        var g = NewGraph();
        var id = new RulerId("R1");
        g.Add(Tuplet("R1", TimeRef.Beat(0), TimeRef.Beat(4), 3));
        Assert.AreEqual(id, DisplayRulerMap.Build(g).Spans.Single(s => s.Ruler != RulerId.Beat).Ruler);

        long v = g.Version;
        g.Replace(g.Find(id)! with { Visible = false });
        Assert.IsGreaterThan(v, g.Version, "显示尺只看可见的尺子: 按版本号缓存的显示尺要跟着变");
        Assert.IsFalse(DisplayRulerMap.Build(g).Spans.Any(s => s.Ruler == id));

        v = g.Version;
        g.Replace(g.Find(id)! with { SnapEnabled = false });
        Assert.IsGreaterThan(v, g.Version);

        v = g.Version;
        g.Replace(g.Find(RulerId.Beat)! with { Visible = false });
        Assert.IsGreaterThan(v, g.Version, "根尺子的显隐也算");
    }

    [TestMethod]
    public void NextFreeId_NeverReusesRemovedIds_SnapshotKeepsTheCounter()
    {
        var g = NewGraph();
        Assert.AreEqual(new RulerId("R1"), g.NextFreeId());
        Assert.AreEqual(new RulerId("R2"), g.NextFreeId(1), "一次加几把: 第二把");
        g.Add(Tuplet("R1", TimeRef.Beat(0), TimeRef.Beat(4), 3));
        g.Add(Tuplet("R2", TimeRef.Beat(4), TimeRef.Beat(8), 3));
        Assert.IsTrue(g.TryRemove(new RulerId("R2"), out _));
        Assert.IsTrue(g.TryRemove(new RulerId("R1"), out _));
        Assert.AreEqual(new RulerId("R3"), g.NextFreeId(), "删掉的标识不再用 (撤销添加也一样)");
        Assert.AreEqual(3, g.NextIdNumber);

        // 文件里读到的、元数据里提到的标识: 推到它后面; 只会变大
        g.Add(Tuplet("R7", TimeRef.Beat(0), TimeRef.Beat(4), 3));
        Assert.AreEqual(new RulerId("R8"), g.NextFreeId());
        g.ReserveId(new RulerId("R10"));
        g.ReserveId(new RulerId("Triplet"));
        g.NextIdNumber = 2;
        Assert.AreEqual(new RulerId("R11"), g.NextFreeId());
        Assert.AreEqual(new RulerId("R11"), g.Snapshot().NextFreeId());

        Assert.AreEqual(12, RulerGraph.IdNumber(new RulerId("R12")));
        Assert.IsNull(RulerGraph.IdNumber(new RulerId("R0")));
        Assert.IsNull(RulerGraph.IdNumber(RulerId.Beat));
        Assert.IsNull(RulerGraph.IdNumber(new RulerId("Rx")));
    }
}
