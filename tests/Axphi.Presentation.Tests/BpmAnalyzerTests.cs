using Axphi.Core.Timing;
using Axphi.Presentation.Audio;
using Axphi.Presentation.Documents;
using Axphi.Presentation.ViewModels;

namespace Axphi.Presentation.Tests;

/// <summary>BPM 分析: 合成的节拍器音轨 (恒定、渐变、突变)。</summary>
[TestClass]
public sealed class BpmAnalyzerTests
{
    /// <summary>在给定时刻 (毫秒) 放短促的 "嗒" 声 (1.5kHz 衰减正弦 + 低频), 加一点噪声。</summary>
    internal static float[] ClickTrack(IEnumerable<double> clicksMs, double durationMs, int sampleRate, int seed = 1)
    {
        var x = new float[(int)(durationMs / 1000 * sampleRate)];
        var rng = new Random(seed);
        for (int i = 0; i < x.Length; i++) x[i] = (float)((rng.NextDouble() - 0.5) * 0.004);
        int k = 0;
        foreach (double c in clicksMs)
        {
            int start = (int)Math.Round(c / 1000 * sampleRate);
            float amp = k++ % 4 == 0 ? 0.9f : 0.6f; // 强拍重一点
            for (int j = 0; j < sampleRate * 0.08 && start + j < x.Length; j++)
            {
                if (start + j < 0) continue;
                double t = (double)j / sampleRate;
                x[start + j] += (float)(amp * Math.Exp(-t / 0.012) * (Math.Sin(2 * Math.PI * 1500 * t) + 0.5 * Math.Sin(2 * Math.PI * 90 * t)));
            }
        }
        return x;
    }

    private static IEnumerable<double> Constant(double bpm, double offsetMs, double durationMs)
    {
        for (double t = offsetMs; t < durationMs - 100; t += 60000 / bpm) yield return t;
    }

    private static string Describe(BpmAnalysisResult? r) => r is null ? "null" :
        $"{string.Join(" | ", r.Primary.Segments.Select(s => $"{s.StartBeat}:{s.Bpm}"))} first={r.Primary.FirstBeatMs:0.0} conf={r.Confidence:0.00} beats={r.BeatCount}";

    [TestMethod]
    [DataRow(120.0, 250.0, 22050)]
    [DataRow(128.0, 1234.0, 44100)]
    [DataRow(174.0, 80.0, 22050)]
    [DataRow(95.0, 610.0, 48000)]
    public void ConstantTempo_BpmAndFirstBeat(double bpm, double offset, int sampleRate)
    {
        const double duration = 30_000;
        var x = ClickTrack(Constant(bpm, offset, duration), duration, sampleRate);
        var r = BpmAnalyzer.Analyze(x, sampleRate);
        Assert.IsNotNull(r);
        string d = Describe(r);
        Assert.IsTrue(r.Primary.IsConstant, d);
        Assert.AreEqual(bpm, r.Primary.Bpm, 0.5, d);
        Assert.AreEqual(offset, r.Primary.FirstBeatMs, 10, d);
        Assert.IsGreaterThan(0.7, r.Confidence, d);
        // 一半 / 两倍作为其他可能
        Assert.IsTrue(r.Alternatives.Any(a => Math.Abs(a.Bpm - bpm / 2) < 0.5), d);
        if (bpm * 2 <= 400) Assert.IsTrue(r.Alternatives.Any(a => Math.Abs(a.Bpm - bpm * 2) < 0.5), d);
    }

    [TestMethod]
    public void ConstantTempo_IntegerBpmIsExact()
    {
        var x = ClickTrack(Constant(140, 300, 40_000), 40_000, 22050);
        var r = BpmAnalyzer.Analyze(x, 22050)!;
        Assert.AreEqual(140, r.Primary.Bpm, Describe(r));
    }

    [TestMethod]
    public void NearConstant_WithTimingJitter_StillOneBpm()
    {
        // 人手打的节奏: 每拍随机早晚 ±8ms
        var rng = new Random(3);
        var clicks = Constant(128, 400, 40_000).Select(t => t + (rng.NextDouble() - 0.5) * 16).ToList();
        var r = BpmAnalyzer.Analyze(ClickTrack(clicks, 40_000, 22050), 22050)!;
        Assert.IsTrue(r.Primary.IsConstant, Describe(r));
        Assert.AreEqual(128, r.Primary.Bpm, 0.5, Describe(r));
        Assert.AreEqual(400, r.Primary.FirstBeatMs, 10, Describe(r));
    }

    [TestMethod]
    public void HalfTempoAlternative_StartsOnStrongerBeat()
    {
        // 每两拍一个重音: 一半速度时从重音开始
        var clicks = Constant(160, 200, 30_000).ToList();
        var x = ClickTrack(clicks, 30_000, 22050);
        var r = BpmAnalyzer.Analyze(x, 22050)!;
        var half = r.Alternatives.First(a => Math.Abs(a.Bpm - 80) < 0.5);
        double p = 60000 / 160.0;
        double k = (half.FirstBeatMs - 200) / p;
        Assert.AreEqual(0, Math.Abs(k - Math.Round(k)) * p, 10, "一半速度的网格也对准节拍");
    }

    [TestMethod]
    public void StepChange_TwoSegments()
    {
        var clicks = new List<double>();
        double t = 400;
        while (t < 20_000) { clicks.Add(t); t += 500; }   // 120 BPM
        while (t < 40_000) { clicks.Add(t); t += 400; }   // 150 BPM
        var x = ClickTrack(clicks, 40_000, 22050);
        var r = BpmAnalyzer.Analyze(x, 22050)!;
        string d = Describe(r);
        Assert.HasCount(2, r.Primary.Segments, d);
        Assert.AreEqual(120, r.Primary.Segments[0].Bpm, 0.5, d);
        Assert.AreEqual(150, r.Primary.Segments[1].Bpm, 0.5, d);
        Assert.AreEqual(400, r.Primary.FirstBeatMs, 10, d);
        // 变化发生在第 40 拍 (20 秒处)
        Assert.AreEqual(40, r.Primary.Segments[1].StartBeat, 1, d);
        AssertGridMatches(r.Primary, clicks, 15);
        Assert.IsTrue(r.Alternatives.Any(a => a.IsConstant && a.Note == "忽略变速"), d);
    }

    [TestMethod]
    public void TempoRamp_GridFollowsClicks()
    {
        // 40 秒内从 100 BPM 线性加速到 140 BPM
        var clicks = new List<double>();
        double t = 500, dur = 40_000;
        while (t < dur - 200)
        {
            clicks.Add(t);
            double bpm = 100 + 40 * Math.Min(1, t / dur);
            t += 60000 / bpm;
        }
        var x = ClickTrack(clicks, dur, 22050);
        var r = BpmAnalyzer.Analyze(x, 22050)!;
        string d = Describe(r);
        Assert.IsGreaterThan(2, r.Primary.Segments.Count, d);
        Assert.AreEqual(100, r.Primary.Segments[0].Bpm, 4, d);
        Assert.AreEqual(140, r.Primary.Segments[^1].Bpm, 4, d);
        AssertGridMatches(r.Primary, clicks, 25);
    }

    /// <summary>建议的网格每一拍都落在某个 click 上 (容差内), 且 click 数与拍数相符。</summary>
    private static void AssertGridMatches(BpmProposal p, IReadOnlyList<double> clicks, double tol)
    {
        int first = clicks.Select((c, i) => (c, i)).MinBy(x => Math.Abs(x.c - p.FirstBeatMs)).i;
        for (int k = 0; first + k < clicks.Count - 1; k++)
            Assert.AreEqual(clicks[first + k], p.BeatToMs(k), tol, $"第 {k} 拍; {string.Join(" | ", p.Segments)}");
    }

    [TestMethod]
    public void Silence_ReturnsNull()
    {
        Assert.IsNull(BpmAnalyzer.Analyze(new float[22050 * 10], 22050));
        Assert.IsNull(BpmAnalyzer.Analyze(new float[22050], 22050), "太短");
    }

    [TestMethod]
    public void Cancellation_Throws()
    {
        var x = ClickTrack(Constant(120, 0, 20_000), 20_000, 22050);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsExactly<OperationCanceledException>(() => BpmAnalyzer.Analyze(x, 22050, ct: cts.Token));
    }

    [TestMethod]
    public void ApplyPlan_VariableTempo_ChartBeatsLandOnAudioBeats()
    {
        var p = new BpmProposal([new(0, 120), new(8, 150), new(20, 100)], FirstBeatMs: 1700);
        var plan = BpmApplyPlan.For(p);
        Assert.AreEqual(4, plan.FirstBeat, "1700ms 之后的第一个整拍 (120 BPM: 2000ms)");
        Assert.AreEqual(300, plan.AudioOffsetMs, 1e-9);
        Assert.AreEqual(120, plan.InitialBpm);
        CollectionAssert.AreEqual(new[] { TimeRef.Beat(12), TimeRef.Beat(24) }, plan.Keyframes.Select(k => k.Time).ToArray());

        var s = new DocumentSession();
        s.Chart.Tempo.AddKeyframe(new TempoKeyframe(TimeRef.Beat(3), 90));
        plan.Apply(s);
        Assert.AreEqual(300, s.Metadata.AudioOffsetMs);
        CollectionAssert.AreEqual(new[] { 150.0, 100.0 }, s.Chart.Tempo.Keyframes.Select(k => k.Bpm).ToArray(), "原有的 BPM 关键帧被替换");
        foreach (double k in new[] { 0, 3, 8, 13, 20, 27.5 })
            Assert.AreEqual(p.BeatToMs(k) + plan.AudioOffsetMs, s.Chart.Rulers.ToMs(TimeRef.Beat(plan.FirstBeat + k)), 1e-6, $"第 {k} 拍");

        s.History.Undo();
        Assert.AreEqual(0, s.Metadata.AudioOffsetMs);
        Assert.AreEqual(90, s.Chart.Tempo.Keyframes.Single().Bpm);
    }

    [TestMethod]
    public void ApplyPlan_FirstBeatOnWholeBeat_NoOffset()
    {
        var plan = BpmApplyPlan.For(new BpmProposal([new(0, 100)], FirstBeatMs: 1200));
        Assert.AreEqual(2, plan.FirstBeat);
        Assert.AreEqual(0, plan.AudioOffsetMs);
    }

    [TestMethod]
    public void Proposal_ScaledHalf_KeepsGridTimes()
    {
        var p = new BpmProposal([new(0, 120), new(8, 150)], 500);
        var half = p.Scaled(0.5, "一半");
        Assert.AreEqual(60, half.Bpm);
        Assert.AreEqual(4, half.Segments[1].StartBeat);
        Assert.AreEqual(p.BeatToMs(10), half.BeatToMs(5), 1e-9);
    }

    [TestMethod]
    public void ViewModel_DescribesOptions()
    {
        var r = new BpmAnalysisResult
        {
            Primary = new BpmProposal([new(0, 174)], 80),
            Alternatives = [new BpmProposal([new(0, 87)], 80) { Note = "一半" }],
            Confidence = 0.4,
            BeatCount = 100,
        };
        var vm = new BpmAnalysisViewModel(r, new Core.Model.Chart(), 0, "song.ogg");
        Assert.AreEqual("174 BPM", vm.Options[0].Title);
        Assert.AreEqual("87 BPM (一半)", vm.Options[1].Title);
        Assert.IsTrue(vm.HasWarning, "可信度低时提示");
        StringAssert.Contains(vm.Summary, "低");
        vm.SelectedOption = vm.Options[1];
        Assert.AreEqual(87, vm.Plan!.InitialBpm);
    }
}
