using Axphi.Core.Animation;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests.Timing;

/// <summary>显示尺: 每个位置用哪把尺子 (默认 DAG 终点, 用户指定的盖过默认的), 以及只吸附 / 落到显示尺的刻度。120 BPM: 1 拍 = 500ms。</summary>
[TestClass]
public sealed class DisplayRulerMapTests
{
    private static RulerGraph NewGraph() => new(new TempoMap(120));

    private static Ruler Add(RulerGraph g, string id, TimeRef start, TimeRef end, int n)
    {
        var r = new Ruler { Id = new RulerId(id), Start = start, End = end, DivisionsPerBeat = n, Beats = 1 };
        g.Add(r);
        return r;
    }

    private static double Ms(double beat) => beat * 500;

    private static (double, double, string)[] Spans(DisplayRulerMap map) =>
        map.Spans.Select(s => (s.StartMs, s.EndMs, s.Ruler.Value)).ToArray();

    [TestMethod]
    public void NoDerivedRulers_MotherEverywhere()
    {
        var map = DisplayRulerMap.Build(NewGraph());
        Assert.HasCount(1, map.Spans);
        Assert.AreEqual(RulerId.Beat, map.At(-1e9));
        Assert.AreEqual(RulerId.Beat, map.At(1e9));
    }

    [TestMethod]
    public void Default_IsDagTerminal_NestedReplacesItsMother_LaterOverlapWins()
    {
        var g = NewGraph();
        var tri = Add(g, "T", TimeRef.Beat(4), TimeRef.Beat(8), 12);                // 第 4~8 拍三连音
        var five = Add(g, "F", new TimeRef(tri.Id, 3), new TimeRef(tri.Id, 6), 5);  // 嵌在第 5~6 拍
        var map = DisplayRulerMap.Build(g);
        CollectionAssert.AreEqual(new[]
        {
            (double.NegativeInfinity, Ms(4), "B0"), (Ms(4), Ms(5), "T"), (Ms(5), Ms(6), "F"), (Ms(6), Ms(8), "T"), (Ms(8), double.PositiveInfinity, "B0"),
        }, Spans(map));
        // 交界处取后面那段
        Assert.AreEqual(tri.Id, map.At(Ms(4)));
        Assert.AreEqual(five.Id, map.At(Ms(5)));
        Assert.AreEqual(RulerId.Beat, map.At(Ms(8)));

        // 不相干的重叠: 后建的优先
        var seven = Add(g, "S", TimeRef.Beat(7), TimeRef.Beat(9), 7);
        map = DisplayRulerMap.Build(g);
        Assert.AreEqual(seven.Id, map.At(Ms(7.5)));
        Assert.AreEqual(seven.Id, map.At(Ms(8.5)));
        Assert.AreEqual(tri.Id, map.At(Ms(6.5)));
    }

    [TestMethod]
    public void Chosen_OverridesInItsRange_SeveralAtOnce_MotherCanBeChosen()
    {
        var g = NewGraph();
        var tri = Add(g, "T", TimeRef.Beat(4), TimeRef.Beat(8), 12);
        var five = Add(g, "F", new TimeRef(tri.Id, 3), new TimeRef(tri.Id, 6), 5);
        // 指定三连音尺: 它的整个范围都用它 (五连音尺被盖住)
        var map = DisplayRulerMap.Build(g, [tri.Id]);
        CollectionAssert.AreEqual(new[] { (double.NegativeInfinity, Ms(4), "B0"), (Ms(4), Ms(8), "T"), (Ms(8), double.PositiveInfinity, "B0") }, Spans(map));
        // 两把都指定: 重叠处按嵌套最深的
        map = DisplayRulerMap.Build(g, [tri.Id, five.Id]);
        Assert.AreEqual(five.Id, map.At(Ms(5.5)));
        Assert.AreEqual(tri.Id, map.At(Ms(4.5)));
        // 指定母尺: 到处都是母尺, 除了也指定了的尺子
        map = DisplayRulerMap.Build(g, [RulerId.Beat]);
        Assert.HasCount(1, map.Spans);
        map = DisplayRulerMap.Build(g, [RulerId.Beat, five.Id]);
        CollectionAssert.AreEqual(new[] { (double.NegativeInfinity, Ms(5), "B0"), (Ms(5), Ms(6), "F"), (Ms(6), double.PositiveInfinity, "B0") }, Spans(map));
        // 已不存在的尺子忽略
        map = DisplayRulerMap.Build(g, [new RulerId("Gone")]);
        Assert.AreEqual(five.Id, map.At(Ms(5.5)));
    }

    [TestMethod]
    public void Cliffs_ChosenQ_SplitsAtItsStart_BoundaryOnlyLandableIfATickThere()
    {
        // P 在 [0,1] 小节 (第 0~4 拍, 5 等分), Q 在 [1,2] 小节 (第 4~8 拍, 3 等分);
        // R 从 P 的第 3 格 (第 2.4 拍) 到 Q 的第 1 格 (第 5.333 拍), 4 等分
        var g = NewGraph();
        var p = Add(g, "P", TimeRef.Beat(0), TimeRef.Beat(4), 5);
        var q = Add(g, "Q", TimeRef.Beat(4), TimeRef.Beat(8), 3);
        var r = Add(g, "R", new TimeRef(p.Id, 3), new TimeRef(q.Id, 1), 4);
        double s = g.ToMs(r.Start), t = g.ToMs(r.End);

        // 默认: R 盖住 [s, t]
        CollectionAssert.AreEqual(new[]
        {
            (double.NegativeInfinity, 0.0, "B0"), (0.0, s, "P"), (s, t, "R"), (t, Ms(8), "Q"), (Ms(8), double.PositiveInfinity, "B0"),
        }, Spans(DisplayRulerMap.Build(g)));

        // 指定 Q: [0,s] P, [s,1 小节] R, [1,2 小节] Q
        var map = DisplayRulerMap.Build(g, [q.Id]);
        CollectionAssert.AreEqual(new[]
        {
            (double.NegativeInfinity, 0.0, "B0"), (0.0, s, "P"), (s, Ms(4), "R"), (Ms(4), Ms(8), "Q"), (Ms(8), double.PositiveInfinity, "B0"),
        }, Spans(map));

        // R 的格子是 (t - s) / 4 = 0.733 拍: 第 4 拍 (交界) 不是 R 的刻度。交界左边只能落 R 的刻度, 右边是 Q 的刻度 (第 4 拍是 Q 的第 0 格)
        var near4 = map.TicksAround(Ms(3.9), 32);
        Assert.IsFalse(near4.Any(x => x.Time.Ruler == p.Id), "P 被 R 盖住");
        Assert.IsTrue(near4.Any(x => x.Time == new TimeRef(r.Id, 2)), "R 的第 2 格 (3.867 拍)");
        Assert.IsTrue(near4.Any(x => x.Time == new TimeRef(q.Id, 0)), "Q 的第 0 格 (第 4 拍)");
        Assert.IsFalse(near4.Any(x => x.Time.Ruler == r.Id && Math.Abs(x.Ms - Ms(4)) < 1e-6));
    }

    [TestMethod]
    public void TicksAround_OnlyDisplayedTicks_MotherAtGivenDivision()
    {
        var g = NewGraph();
        var tri = Add(g, "T", TimeRef.Beat(4), TimeRef.Beat(8), 12);
        var map = DisplayRulerMap.Build(g);
        // 三连音尺的范围里: 只有三连音的刻度, 没有母尺的 1/4 拍
        var ticks = map.TicksAround(Ms(4.26), 4);
        CollectionAssert.AreEquivalent(new[] { new TimeRef(tri.Id, 0), new TimeRef(tri.Id, 1) }, ticks.Select(x => x.Time).ToArray());
        // 范围外: 母尺每拍 4 份
        CollectionAssert.AreEquivalent(new[] { TimeRef.Beat(3.25), TimeRef.Beat(3.5) }, map.TicksAround(Ms(3.3), 4).Select(x => x.Time).ToArray());
        // 刚好在范围前面: 母尺那一段的刻度, 包括交界处的第 4 拍 (也是三连音尺的第 0 格)
        var edge = map.TicksAround(Ms(3.95), 4).Select(x => x.Time).ToArray();
        CollectionAssert.AreEquivalent(new[] { TimeRef.Beat(3.75), TimeRef.Beat(4) }, edge);
        // 刚进范围: 三连音尺的刻度
        CollectionAssert.AreEquivalent(new[] { new TimeRef(tri.Id, 0), new TimeRef(tri.Id, 1) }, map.TicksAround(Ms(4.05), 4).Select(x => x.Time).ToArray());
        // 指定母尺: 三连音尺不再是候选
        Assert.IsTrue(DisplayRulerMap.Build(g, [RulerId.Beat]).TicksAround(Ms(4.26), 4).All(x => x.Time.Ruler == RulerId.Beat));

        // 画刻度: 这一段里的全部刻度
        var span = map.Spans.Single(x => x.Ruler == tri.Id);
        Assert.HasCount(13, map.TicksIn(span, 0, 1e9, 4)!);
    }

    [TestMethod]
    public void BpmCurveGeneratedRuler_NotPartOfDisplay()
    {
        var tempo = new TempoMap(120);
        tempo.SetKeyframes([new TempoKeyframe(TimeRef.Beat(4), 120) { Easing = Easing.Linear, Steps = 8 }, new TempoKeyframe(TimeRef.Beat(12), 60)]);
        Assert.HasCount(1, tempo.Ramps);
        var g = new RulerGraph(tempo);
        var map = DisplayRulerMap.Build(g);
        Assert.HasCount(1, map.Spans, "生成的等分尺不是尺子, 不参与显示尺");
        // 曲线里落点是母尺的刻度 (每拍 32 份), 不是等分点
        Assert.IsTrue(map.TicksAround(g.ToMs(TimeRef.Beat(5.03)), 32).All(x => x.Time.Ruler == RulerId.Beat));
    }

    [TestMethod]
    public void InvisibleAndDegenerateRulers_Ignored()
    {
        var g = NewGraph();
        g.Add(new Ruler { Id = new RulerId("H"), Start = TimeRef.Beat(0), End = TimeRef.Beat(4), DivisionsPerBeat = 3, Visible = false });
        g.Add(new Ruler { Id = new RulerId("Z"), Start = TimeRef.Beat(2), End = TimeRef.Beat(2), DivisionsPerBeat = 3 });
        Assert.HasCount(1, DisplayRulerMap.Build(g, [new RulerId("H")]).Spans);
    }
}
