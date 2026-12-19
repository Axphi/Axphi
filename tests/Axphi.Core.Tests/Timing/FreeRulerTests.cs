using System.IO.Compression;
using Axphi.Core.IO;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests.Timing;

/// <summary>自由尺 (<see cref="RulerKind.Free"/>): 局部坐标是离起点的毫秒数, 整毫秒是刻度, 是 DAG 的终点。120 BPM: 1 拍 = 500ms。</summary>
[TestClass]
public sealed class FreeRulerTests
{
    private static readonly RulerId R1 = new("R1");

    /// <summary>R1: 第 4~8 拍 (2000~4000ms) 的自由尺。</summary>
    private static RulerGraph WithFree()
    {
        var g = new RulerGraph(new TempoMap(120));
        g.Add(new Ruler { Id = R1, Kind = RulerKind.Free, Start = TimeRef.Beat(4), End = TimeRef.Beat(8) });
        return g;
    }

    [TestMethod]
    public void LocalIsMillisecondsFromStart()
    {
        var g = WithFree();
        Assert.AreEqual(2500, g.ToMs(new TimeRef(R1, 500)), 1e-9);
        Assert.AreEqual(5, g.ToBeat(new TimeRef(R1, 500)), 1e-9);
        Assert.AreEqual(1000, g.ToLocal(R1, 3000), 1e-9);
        Assert.AreEqual(2000, g.MaxLocal(R1), 1e-9);
        Assert.AreEqual(double.PositiveInfinity, g.MaxLocal(RulerId.Beat));
        // BPM 变了: 跨度跟着端点变, 局部坐标仍按毫秒
        g.Tempo.InitialBpm = 60;
        Assert.AreEqual(4000 + 500, g.ToMs(new TimeRef(R1, 500)), 1e-9);
        Assert.AreEqual(4000, g.MaxLocal(R1), 1e-9);
    }

    [TestMethod]
    public void IsADagSink()
    {
        var g = WithFree();
        var child = new Ruler { Id = new RulerId("R2"), Start = new TimeRef(R1, 0), End = new TimeRef(R1, 1000), DivisionsPerBeat = 2 };
        StringAssert.Contains(g.Validate(child), "自由尺");
        Assert.IsFalse(RulerEdits.CanAttach(g, new RulerId("R2"), R1));
        var (draft, problem) = RulerEdits.DefaultDraft(g, new MeterMap(g), R1, 3000);
        Assert.IsNull(draft);
        Assert.AreEqual(RulerEdits.CannotCreateOnFree, problem);
    }

    [TestMethod]
    public void PlacementInsideIsWholeMilliseconds()
    {
        var g = WithFree();
        var display = DisplayRulerMap.Build(g);
        Assert.AreEqual(R1, display.At(3000), "自由尺是那一段的显示尺");
        Assert.AreEqual(new TimeRef(R1, 500), TimePlacement.Place(2500.4, display));
        Assert.AreEqual(new TimeRef(R1, 501), TimePlacement.Place(2500.6, display));
        Assert.AreEqual(2501, TimePlacement.Step(2500, 1, display, 4), 1e-9, "一个刻度一毫秒");
        Assert.AreEqual(TimeRef.Beat(9), TimePlacement.Place(4500, display), "外面照常");
        Assert.IsNull(display.TicksIn(display.Spans[display.IndexAt(3000)], 2000, 4000, 1, max: 100), "太密时不给网格");
        Assert.HasCount(11, display.TicksIn(display.Spans[display.IndexAt(3000)], 3000, 3010, 1)!);
    }

    [TestMethod]
    public void TicksAndNames()
    {
        var g = WithFree();
        var m = new MeterMap(g);
        var r = g.Find(R1)!;
        Assert.AreEqual("自由", RulerNames.Label(r));
        Assert.AreEqual("自由尺 第 2 小节", RulerNames.NameFor(g, m, r));
        StringAssert.Contains(RulerNames.Describe(g, m, r), "毫秒");
        Assert.IsNull(RulerEdits.WithDivisions(g, m, r, 4), "自由尺没有等分数");

        Assert.IsTrue(TimeTicks.IsOnTick(new TimeRef(R1, 500), g));
        Assert.IsFalse(TimeTicks.IsOnTick(new TimeRef(R1, 500.5), g));
        Assert.IsTrue(TimeTicks.IsOnTick(TimeRef.Ms(12), g));
        Assert.IsFalse(TimeTicks.IsOnTick(TimeRef.Ms(12.5), g));
        Assert.IsTrue(TimeTicks.IsOnTick(TimeRef.Beat(0.25), g), "母尺的最小单位");
        Assert.IsFalse(TimeTicks.IsOnTick(TimeRef.Beat(1.0 / 3), g), "三连音的刻度不在母尺上");
        Assert.IsTrue(TimeTicks.IsOnTick(new TimeRef(new RulerId("R9"), 0.5), g), "不存在的尺子不归这里管");
    }

    [TestMethod]
    public void CreateFromFreeDraft()
    {
        var g = new RulerGraph(new TempoMap(120));
        var m = new MeterMap(g);
        var (ruler, problem) = RulerEdits.Create(g, g, m, new RulerDraft(TimeRef.Beat(4), TimeRef.Beat(8), 12, Free: true));
        Assert.IsNull(problem);
        Assert.IsTrue(ruler!.IsFree);
        Assert.AreEqual(1, ruler.DivisionsPerBeat);
        g.Add(ruler);
        Assert.IsNotNull(RulerEdits.Create(g, g, m, new RulerDraft(TimeRef.Beat(4), TimeRef.Beat(8), 3, Free: true)).Problem, "已经有一把同样的");
        Assert.IsNull(RulerEdits.Create(g, g, m, new RulerDraft(TimeRef.Beat(4), TimeRef.Beat(8), 3)).Problem, "等分尺不算重复");
    }

    [TestMethod]
    public void SaveLoad_RoundTrip_AndOldFilesLoadUnchanged()
    {
        var chart = new Chart(120);
        chart.Rulers.Add(new Ruler { Id = R1, Kind = RulerKind.Free, Start = TimeRef.Beat(4), End = TimeRef.Beat(8), Name = "自由尺 第 2 小节" });
        var line = new JudgeLine();
        chart.AddLine(line);
        line.AddNote(new Note(NoteKind.Tap, new TimeRef(R1, 333)));
        using var ms = new MemoryStream();
        AxpFile.Save(new Project { Chart = chart }, ms);
        ms.Position = 0;
        string json;
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: true))
        using (var reader = new StreamReader(zip.GetEntry("chart.json")!.Open()))
            json = reader.ReadToEnd();
        Assert.AreEqual(10, AxpFile.CurrentFormatVersion);
        StringAssert.StartsWith(json, "{\"formatVersion\":10");
        StringAssert.Contains(json, "\"kind\":\"Free\"");
        ms.Position = 0;
        var loaded = AxpFile.Load(ms).Chart;
        Assert.IsTrue(loaded.Rulers.Find(R1)!.IsFree);
        Assert.AreEqual(2333, loaded.Rulers.ToMs(loaded.Lines[0].Notes[0].HitTime), 1e-9);

        // 等分尺不写种类; 版本 8 的文件 (没有种类) 读成等分尺
        var divided = new Chart(120);
        divided.Rulers.Add(new Ruler { Id = R1, Start = TimeRef.Beat(4), End = TimeRef.Beat(8), DivisionsPerBeat = 3, Beats = 4 });
        Assert.DoesNotContain("\"kind\"", Json(divided));
        string v8 = Json(divided).Replace("\"formatVersion\":10", "\"formatVersion\":8");
        var old = AxpFile.Load(Zip(v8)).Chart;
        Assert.AreEqual(RulerKind.Divided, old.Rulers.Find(R1)!.Kind);
        Assert.AreEqual(12, old.Rulers.Find(R1)!.Segments);
    }

    private static string Json(Chart chart)
    {
        using var ms = new MemoryStream();
        AxpFile.Save(new Project { Chart = chart }, ms);
        ms.Position = 0;
        using var zip = new ZipArchive(ms);
        using var reader = new StreamReader(zip.GetEntry("chart.json")!.Open());
        return reader.ReadToEnd();
    }

    private static MemoryStream Zip(string chartJson)
    {
        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        using (var w = new StreamWriter(zip.CreateEntry("chart.json").Open()))
            w.Write(chartJson);
        ms.Position = 0;
        return ms;
    }
}
