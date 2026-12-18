using System.IO.Compression;
using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.IO;
using Axphi.Core.IO.Official;
using Axphi.Core.IO.Rpe;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests.Timing;

/// <summary>BPM 曲线: 阶梯的取值 (积分相等 / 下和 ↔ 上和)、拍 ↔ 毫秒、文件、剪贴板、撤销、导出。</summary>
[TestClass]
public sealed class TempoCurveTests
{
    /// <summary>曲线 from → to (按缓动) 在 [u0, u1] 上的 ∫ 60000 / bpm du (高精度 Simpson, 作为参照)。</summary>
    private static double ReferenceMsPerUnit(double from, double to, Easing easing, double u0, double u1, int n = 200_000)
    {
        double h = (u1 - u0) / n, sum = 0;
        for (int k = 0; k <= n; k++)
        {
            double w = k == 0 || k == n ? 1 : k % 2 == 1 ? 4 : 2;
            sum += w * 60000.0 / TempoCurve.CurveBpm(from, to, easing, u0 + k * h);
        }
        return sum * h / 3;
    }

    // ================= 每份的取值 =================

    [TestMethod]
    public void EqualTime_IsHarmonicMean_NotArithmeticMean()
    {
        // 线性 100 → 200, 4 份: 第 i 份上 bpm 从 a = 100 + 25i 线性走到 b = a + 25, 调和平均 = (b − a) / ln(b / a)
        var values = TempoCurve.StepValues(100, 200, Easing.Linear, 4, null);
        Assert.HasCount(4, values);
        for (int i = 0; i < 4; i++)
        {
            double a = 100 + 25 * i, b = a + 25;
            double harmonic = 25 / Math.Log(b / a);
            Assert.AreEqual(harmonic, values[i], 1e-7, $"第 {i} 份是调和平均");
            Assert.IsLessThan((a + b) / 2, values[i], "调和平均小于算术平均");
        }
    }

    [TestMethod]
    public void LowerUpperSums_Monotonic()
    {
        CollectionAssert.AreEqual(new[] { 100.0, 125, 150, 175 }, Round(TempoCurve.StepValues(100, 200, Easing.Linear, 4, 0)));
        CollectionAssert.AreEqual(new[] { 125.0, 150, 175, 200 }, Round(TempoCurve.StepValues(100, 200, Easing.Linear, 4, 1)));
        // 下降的曲线: 下和取每份的右端
        CollectionAssert.AreEqual(new[] { 150.0, 100 }, Round(TempoCurve.StepValues(200, 100, Easing.Linear, 2, 0)));
        CollectionAssert.AreEqual(new[] { 200.0, 150 }, Round(TempoCurve.StepValues(200, 100, Easing.Linear, 2, 1)));
        // 混合: min + λ (max − min)
        CollectionAssert.AreEqual(new[] { 106.25, 131.25, 156.25, 181.25 }, Round(TempoCurve.StepValues(100, 200, Easing.Linear, 4, 0.25)));
    }

    [TestMethod]
    public void LowerUpperSums_NonMonotonic_UseExtremumInsideThePart()
    {
        // 4x(1−x) 段内按原样求值 (段末跳到 1; 即旧文件里两端相同的默认定义域公式换算后的形式), x = 0.5 处最大 1
        var bump = MathEasing.UpgradeLegacy(MathEasing.FromStored("4*x*(1-x)", 0, 1, null))!;
        Assert.AreEqual(1, bump.Evaluate(0.5), 1e-12);
        var lower = TempoCurve.StepValues(100, 200, bump, 3, 0);
        var upper = TempoCurve.StepValues(100, 200, bump, 3, 1);
        // 中间一份 [1/3, 2/3]: 两端是 100 + 100·8/9, 最大值 200 在份内 (不在端点)
        Assert.AreEqual(100 + 800.0 / 9, lower[1], 1e-6);
        Assert.AreEqual(200, upper[1], 1e-6);
        Assert.AreEqual(100, lower[0], 1e-9);
        Assert.AreEqual(100 + 800.0 / 9, upper[0], 1e-6);
        var half = TempoCurve.StepValues(100, 200, bump, 3, 0.5);
        Assert.AreEqual((lower[1] + upper[1]) / 2, half[1], 1e-9);
    }

    [TestMethod]
    public void Steps_AreClamped_AndValuesStayPositive()
    {
        Assert.HasCount(TempoCurve.MinSteps, TempoCurve.StepValues(1, 2, Easing.Linear, 1, null));
        Assert.HasCount(TempoCurve.MaxSteps, TempoCurve.StepValues(1, 2, Easing.Linear, 10_000, null));
        // 过冲到负数 (BackIn 从 10 到 0 会先冲上去再冲到负数前回来; 这里 0 → 100 的 BackIn 开头是负的): 不低于下限
        foreach (double? blend in new double?[] { null, 0, 1 })
            Assert.IsTrue(TempoCurve.StepValues(0, 100, new PresetEasing(EasingPreset.BackIn), 16, blend).All(v => v >= TempoCurve.MinStepBpm));
        Assert.AreEqual(TempoCurve.MinSteps, new TempoKeyframe(TimeRef.Beat(0), 1) { Steps = -5 }.Steps);
        Assert.AreEqual(0.0, new TempoKeyframe(TimeRef.Beat(0), 1) { Blend = -3 }.Blend);
        Assert.IsNull(new TempoKeyframe(TimeRef.Beat(0), 1) { Blend = double.NaN }.Blend);
    }

    private static double[] Round(double[] v) => v.Select(x => Math.Round(x, 9)).ToArray();

    // ================= 拍 ↔ 毫秒 =================

    /// <summary>120 BPM; 第 4 拍 (2000ms) 120 → 第 12 拍 60, 缓动 <paramref name="easing"/>。</summary>
    private static (TempoMap Tempo, TempoKeyframe A, TempoKeyframe B) Ramp(Easing easing, int steps = 16, double? blend = null)
    {
        var tempo = new TempoMap(120);
        var a = new TempoKeyframe(TimeRef.Beat(4), 120) { Easing = easing, Steps = steps, Blend = blend };
        var b = new TempoKeyframe(TimeRef.Beat(12), 60);
        tempo.SetKeyframes([a, b]);
        return (tempo, a, b);
    }

    [TestMethod]
    public void EqualTime_PartBoundaries_LandWhereTheSmoothCurveDoes()
    {
        var easing = new PresetEasing(EasingPreset.QuadInOut);
        var (tempo, a, b) = Ramp(easing);
        var ramp = tempo.Ramps.Single();
        Assert.AreSame(a, ramp.From);
        Assert.AreSame(b, ramp.To);
        Assert.AreEqual(16, ramp.Steps);
        for (int i = 0; i <= 16; i++)
        {
            double u = i / 16.0;
            double smooth = 2000 + 8 * ReferenceMsPerUnit(120, 60, easing, 0, u); // 段长 8 拍
            Assert.AreEqual(smooth, tempo.BeatToMs(4 + 8 * u), 1e-4, $"第 {i} 个等分点");
            Assert.AreEqual(smooth, ramp.BoundaryMs[i], 1e-4);
        }
        // 之后的一切也一样: 第 20 拍 = 曲线终点 + 8 拍 × 500ms
        double end = 2000 + 8 * ReferenceMsPerUnit(120, 60, easing, 0, 1);
        Assert.AreEqual(end + 8 * 1000, tempo.BeatToMs(20), 1e-4);
        Assert.AreEqual(end, ramp.EndMs, 1e-4);
    }

    [TestMethod]
    public void SteppedSegments_ConvertBothWays_AndBpmIsTheStepValue()
    {
        var (tempo, _, _) = Ramp(Easing.Linear, steps: 4, blend: 0);
        var ramp = tempo.Ramps.Single();
        CollectionAssert.AreEqual(new[] { 105.0, 90, 75, 60 }, Round(ramp.Values.ToArray()), "下降的线性曲线, 下和取每份右端");
        // 段: 初始 + 4 份 + 终点关键帧
        Assert.HasCount(6, tempo.Segments);
        double ms = 2000;
        for (int i = 0; i < 4; i++)
        {
            double beat = 4 + 2 * i;
            Assert.AreEqual(ms, tempo.BeatToMs(beat), 1e-9);
            Assert.AreEqual(ramp.Values[i], tempo.BpmAtMs(ms + 1));
            Assert.AreEqual(beat + 1, tempo.MsToBeat(ms + 60000.0 / ramp.Values[i]), 1e-9, "每份内是常值");
            ms += 2 * 60000.0 / ramp.Values[i];
        }
        Assert.AreEqual(ms, tempo.BeatToMs(12), 1e-9);
        Assert.AreEqual(60, tempo.BpmAtMs(ms + 1));
        for (double b = 0; b < 16; b += 0.37) Assert.AreEqual(b, tempo.MsToBeat(tempo.BeatToMs(b)), 1e-9);
    }

    [TestMethod]
    public void HoldAndLastKeyframe_HaveNoRamp()
    {
        var tempo = new TempoMap(120);
        var a = new TempoKeyframe(TimeRef.Beat(4), 120);
        var b = new TempoKeyframe(TimeRef.Beat(8), 60) { Easing = Easing.Linear }; // 最后一个: 后面没有关键帧
        tempo.SetKeyframes([a, b]);
        Assert.IsEmpty(tempo.Ramps);
        Assert.HasCount(3, tempo.Segments);
        Assert.IsNull(tempo.RampFrom(a));
    }

    [TestMethod]
    public void RampToTimeKeyframe_EndsExactlyThere()
    {
        var tempo = new TempoMap(120);
        var a = new TempoKeyframe(TimeRef.Beat(4), 120) { Easing = Easing.Linear, Steps = 8 };
        var b = new TempoKeyframe(TimeRef.Ms(7000), 240);
        tempo.SetKeyframes([a, b]);
        var ramp = tempo.Ramps.Single();
        Assert.AreEqual(7000, ramp.EndMs);
        Assert.AreEqual(7000, tempo.BeatToMs(ramp.EndBeat), 1e-9);
        // 段长 = 用时 / 每拍毫秒数
        double length = 5000 / TempoCurve.MsPerBeat(ramp.Values);
        Assert.AreEqual(4 + length, ramp.EndBeat, 1e-9);
        Assert.AreEqual(240, tempo.BpmAtMs(7001));
    }

    [TestMethod]
    public void ChainedRamps_AndBeatKeyframeBeforeTimeKeyframe()
    {
        var tempo = new TempoMap(120);
        var a = new TempoKeyframe(TimeRef.Beat(4), 120) { Easing = Easing.Linear, Steps = 4 };
        var b = new TempoKeyframe(TimeRef.Beat(8), 180) { Easing = new PresetEasing(EasingPreset.SineOut), Steps = 2 };
        var c = new TempoKeyframe(TimeRef.Ms(100_000), 90);
        tempo.SetKeyframes([c, b, a]);
        Assert.HasCount(2, tempo.Ramps);
        Assert.AreSame(b, tempo.Ramps[0].To);
        Assert.AreSame(b, tempo.Ramps[1].From);
        Assert.AreSame(c, tempo.Ramps[1].To);
        Assert.AreEqual(100_000, tempo.Ramps[1].EndMs);
        Assert.AreEqual(tempo.Ramps[0].EndMs, tempo.BeatToMs(8), 1e-9);
    }

    [TestMethod]
    public void FreezeToFreeze_IsLikeHold_RampToZeroStillEnds()
    {
        var tempo = new TempoMap(120);
        tempo.SetKeyframes([new TempoKeyframe(TimeRef.Beat(4), 0) { Easing = Easing.Linear }, new TempoKeyframe(TimeRef.Ms(5000), 0)]);
        Assert.IsEmpty(tempo.Ramps);

        tempo.SetKeyframes([new TempoKeyframe(TimeRef.Beat(4), 120) { Easing = Easing.Linear }, new TempoKeyframe(TimeRef.Beat(8), 0)]);
        var ramp = tempo.Ramps.Single();
        Assert.IsTrue(double.IsFinite(ramp.EndMs), "曲线降到 0 时每份不低于下限, 能走完");
        Assert.IsTrue(ramp.Values.All(v => v >= TempoCurve.MinStepBpm));
        Assert.AreEqual(0, tempo.BpmAtMs(ramp.EndMs + 1), "终点关键帧照常冻结");
    }

    [TestMethod]
    public void Snapshot_KeepsRampWhileOriginalChanges()
    {
        var (tempo, a, b) = Ramp(Easing.Linear);
        var rulers = new RulerGraph(tempo);
        double end = rulers.ToMs(TimeRef.Beat(12));
        var frozen = rulers.Snapshot();
        Assert.AreEqual(rulers.Version, frozen.Version, "映射相同, 版本号相同");

        tempo.RemoveKeyframe(b);
        Assert.IsEmpty(tempo.Ramps);
        Assert.AreSame(a, frozen.Tempo.Ramps.Single().From, "副本不受影响");
        Assert.AreEqual(end, frozen.ToMs(TimeRef.Beat(12)), 1e-9);
        Assert.AreNotEqual(end, rulers.ToMs(TimeRef.Beat(12)), 1e-9);
        Assert.AreNotEqual(rulers.Version, frozen.Version);
    }

    // ================= 撤销 =================

    [TestMethod]
    public void ApplyEasing_UndoRedo_ChangesTiming()
    {
        var chart = new Chart(120);
        var a = new TempoKeyframe(TimeRef.Beat(4), 120);
        var b = new TempoKeyframe(TimeRef.Beat(8), 240);
        chart.Tempo.SetKeyframes([a, b]);
        double holdMs = chart.Rulers.ToMs(TimeRef.Beat(8));
        var undo = new Core.History.UndoStack();
        var eased = (TempoKeyframe)a.WithEasing(Easing.Linear);
        Assert.AreEqual(a.Time, eased.Time);
        undo.Execute(new KeyframesCommand("缓动", [new KeyframeChange(chart.TempoProperty, a, eased)]));
        Assert.IsLessThan(holdMs, chart.Rulers.ToMs(TimeRef.Beat(8)), "BPM 渐快, 第 8 拍提前");
        undo.Execute(new KeyframesCommand("等分", [new KeyframeChange(chart.TempoProperty, eased, eased with { Steps = 32, Blend = 1 })]));
        Assert.AreEqual(32, chart.Tempo.Ramps.Single().Steps);
        undo.Undo();
        Assert.AreSame(eased, chart.Tempo.Ramps.Single().From);
        undo.Undo();
        Assert.IsEmpty(chart.Tempo.Ramps);
        Assert.AreEqual(holdMs, chart.Rulers.ToMs(TimeRef.Beat(8)), 1e-9);
        undo.Redo();
        Assert.AreSame(eased, chart.Tempo.Ramps.Single().From);
    }

    // ================= 文件与剪贴板 =================

    private static string ChartJson(Chart chart)
    {
        using var ms = new MemoryStream();
        AxpFile.Save(new Project { Chart = chart }, ms);
        ms.Position = 0;
        using var zip = new ZipArchive(ms);
        using var reader = new StreamReader(zip.GetEntry("chart.json")!.Open());
        return reader.ReadToEnd();
    }

    private static Chart Load(string chartJson)
    {
        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        using (var w = new StreamWriter(zip.CreateEntry("chart.json").Open()))
            w.Write(chartJson);
        ms.Position = 0;
        return AxpFile.Load(ms).Chart;
    }

    [TestMethod]
    public void OldFiles_LoadAsHold()
    {
        foreach (int v in new[] { 2, 3, 4, 5 })
        {
            var chart = Load($"{{\"formatVersion\":{v},\"tempo\":{{\"initialBpm\":120,\"keyframes\":[{{\"t\":\"B0:4\",\"bpm\":150}},{{\"t\":\"B0:8\",\"bpm\":90}}]}},\"lines\":[]}}");
            var k = chart.Tempo.Keyframes[0];
            Assert.AreEqual(Easing.Hold, k.Easing, $"版本 {v}");
            Assert.AreEqual(TempoCurve.DefaultSteps, k.Steps);
            Assert.IsNull(k.Blend);
            Assert.IsEmpty(chart.Tempo.Ramps);
            Assert.AreEqual(2000 + 4 * 400, chart.Rulers.ToMs(TimeRef.Beat(8)), 1e-9);
        }
    }

    [TestMethod]
    public void RoundTrip_KeepsEasingStepsAndSampling()
    {
        var chart = new Chart(120);
        var bezier = new BezierEasing(0.25, 0.1, 0.25, 1);
        chart.Tempo.SetKeyframes(
        [
            new TempoKeyframe(TimeRef.Beat(4), 120) { Easing = bezier, Steps = 32, Blend = 0.3 },
            new TempoKeyframe(TimeRef.Beat(8), 200) { Easing = MathEasing.FromStored("x^3", 0, 1, null) },
            new TempoKeyframe(TimeRef.Beat(12), 90),
        ]);
        string json = ChartJson(chart);
        StringAssert.Contains(json, "\"steps\":32");
        StringAssert.Contains(json, "\"blend\":0.3");
        StringAssert.Contains(json, "{\"t\":\"B0:12\",\"bpm\":90}", "定格、默认设置的关键帧和旧版本写法一样");

        var back = Load(json).Tempo.Keyframes;
        Assert.AreEqual(bezier, back[0].Easing);
        Assert.AreEqual(32, back[0].Steps);
        Assert.AreEqual(0.3, back[0].Blend);
        Assert.IsInstanceOfType<MathEasing>(back[1].Easing);
        Assert.AreEqual(TempoCurve.DefaultSteps, back[1].Steps);
        Assert.IsNull(back[1].Blend);
        Assert.AreEqual(Easing.Hold, back[2].Easing);
        var loaded = Load(json);
        Assert.AreEqual(chart.Rulers.ToMs(TimeRef.Beat(20)), loaded.Rulers.ToMs(TimeRef.Beat(20)), 1e-9);
    }

    [TestMethod]
    public void Clipboard_KeepsCurveSettings()
    {
        var chart = new Chart(120);
        var a = new TempoKeyframe(TimeRef.Beat(4), 120) { Easing = new PresetEasing(EasingPreset.CubicOut), Steps = 8, Blend = 0.75 };
        var b = new TempoKeyframe(TimeRef.Beat(8), 150);
        chart.Tempo.SetKeyframes([a, b]);
        var sources = new[] { a, b }.Select(k =>
            new KeyframeSource(KeyframeOwnerKind.Chart, null, null, "bpm", chart.TempoProperty, k));
        var payload = ClipboardPayload.TryParse(ClipboardPayload.FromKeyframes(chart, sources).Serialize())!;
        var kfs = payload.GetKeyframeTracks().Single().Keyframes;
        Assert.AreEqual(new PresetEasing(EasingPreset.CubicOut), kfs[0].Easing);
        Assert.AreEqual(8, kfs[0].TempoSteps);
        Assert.AreEqual(0.75, kfs[0].TempoBlend);
        Assert.AreEqual(Easing.Hold, kfs[1].Easing);
        Assert.AreEqual(TempoCurve.DefaultSteps, kfs[1].TempoSteps);
        Assert.IsNull(kfs[1].TempoBlend);
    }

    // ================= 导出 =================

    [TestMethod]
    public void RpeExport_SeesConstantPieces()
    {
        var chart = new Chart(120);
        chart.Tempo.SetKeyframes(
        [
            new TempoKeyframe(TimeRef.Beat(4), 120) { Easing = Easing.Linear, Steps = 4, Blend = 1 },
            new TempoKeyframe(TimeRef.Beat(8), 200),
        ]);
        var rpe = RpeChartExporter.Export(new Project { Chart = chart }).Chart;
        var list = rpe.BpmList.Select(x => (x.StartTime.Beats, x.Bpm)).ToList();
        CollectionAssert.AreEqual(new[] { (0.0, 120.0), (4.0, 140), (5.0, 160), (6.0, 180), (7.0, 200), (8.0, 200) }, list);
    }

    [TestMethod]
    public void OfficialExport_NoteTimesFollowTheSteps()
    {
        var chart = new Chart(120);
        var line = new JudgeLine();
        chart.AddLine(line);
        chart.Tempo.SetKeyframes(
        [
            new TempoKeyframe(TimeRef.Beat(4), 120) { Easing = new PresetEasing(EasingPreset.SineInOut), Steps = 16 },
            new TempoKeyframe(TimeRef.Beat(8), 60),
        ]);
        var note = new Note(NoteKind.Tap, TimeRef.Beat(10));
        line.AddNote(note);
        var l = OfficialChartExporter.Export(chart, new OfficialExportOptions { BpmMultiplier = 1 }).Chart.JudgeLineList[0];
        double msPerT = 1875.0 / l.Bpm;
        Assert.AreEqual(chart.Rulers.ToMs(note.HitTime), l.NotesAbove.Concat(l.NotesBelow).Single().Time * msPerT, msPerT);
        Assert.AreNotEqual(5000, chart.Rulers.ToMs(note.HitTime), 1, "BPM 曲线改变了 note 的时刻");
    }
}
