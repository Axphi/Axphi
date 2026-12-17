using System.IO.Compression;
using Axphi.Core.Animation;
using Axphi.Core.IO;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests.IO;

[TestClass]
public sealed class AxpFileTests
{
    private static Project BuildProject()
    {
        var chart = new Chart(150);
        chart.Info.SongName = "测试曲";
        chart.Info.Difficulty = Difficulty.AT;
        chart.Info.Level = 15.8;
        chart.IsIllegalMode = true;
        chart.Duration = TimeRef.Beat(256);
        chart.Tempo.AddKeyframe(new TempoKeyframe(TimeRef.Beat(64), 0));
        chart.Tempo.AddKeyframe(new TempoKeyframe(TimeRef.Ms(30000), 150));

        // 故意让 R2 先于 R1 出现在添加顺序之外的依赖里: R2 依赖 R1
        chart.Rulers.Add(new Ruler { Id = new RulerId("R1"), Start = TimeRef.Beat(16), End = TimeRef.Beat(48), DivisionsPerBeat = 11 });
        chart.Rulers.Add(new Ruler
        {
            Id = new RulerId("R2"), Name = "冻结", Domain = RulerDomain.Time,
            Start = new TimeRef(new RulerId("R1"), 5), End = TimeRef.Ms(30000), DivisionsPerBeat = 7, Visible = false,
        });

        var parent = new JudgeLine { Name = "主线", SpeedMode = SpeedMode.Integral };
        parent.Properties.Position.Add(new Keyframe<Vec2>(TimeRef.Beat(0), new Vec2(0, -3), new PresetEasing(EasingPreset.CubicOut)));
        parent.Properties.Position.Add(new Keyframe<Vec2>(TimeRef.Beat(4), new Vec2(1.5, 2), new BezierEasing(0.2, 1.4, 0.6, 1)));
        parent.Properties.Rotation.Add(new Keyframe<double>(new TimeRef(new RulerId("R1"), 3), 370, new MathEasing("1 - (1 - t)^3")));
        parent.Properties.Opacity.InitialValue = 0; // 非默认值, 必须写出

        var tap = new Note(NoteKind.Tap, TimeRef.Beat(8)) { Name = "a" };
        tap.Properties.Speed.InitialValue = -1;
        tap.Properties.Kind.Add(new Keyframe<NoteKind>(TimeRef.Beat(6), NoteKind.Flick, Easing.Hold));
        var hold = new Note(NoteKind.Hold, TimeRef.Beat(10)) { HoldEnd = new TimeRef(new RulerId("R1"), 40), AnchorMode = NoteAnchorMode.LineCenter };
        hold.Properties.IsFake.InitialValue = true;
        parent.AddNote(tap);
        parent.AddNote(hold);

        var deco = new JudgeLine { Name = "装饰", Start = TimeRef.Beat(2), End = TimeRef.Beat(30) };
        chart.AddLine(parent);
        var group = new LineGroup { Name = "装饰线", IsExpanded = false };
        chart.Layout.Add(group);
        chart.AddLine(deco, group);
        chart.SetParent(deco, parent.Id);

        return new Project
        {
            Chart = chart,
            Metadata = new ProjectMetadata { AudioOffsetMs = 35, PlayheadMs = 1234, WorkAreaStart = TimeRef.Beat(4), PreservePitch = false },
            Audio = new ProjectAsset("song.ogg", [1, 2, 3, 4]),
            Illustration = new ProjectAsset("cover.png", [9, 8, 7]),
        };
    }

    private static Project RoundTrip(Project p)
    {
        using var ms = new MemoryStream();
        AxpFile.Save(p, ms);
        ms.Position = 0;
        return AxpFile.Load(ms);
    }

    [TestMethod]
    public void RoundTrip_PreservesEverything()
    {
        var original = BuildProject();
        var loaded = RoundTrip(original);
        var c = loaded.Chart;

        Assert.AreEqual("测试曲", c.Info.SongName);
        Assert.AreEqual(Difficulty.AT, c.Info.Difficulty);
        Assert.AreEqual(15.8, c.Info.Level);
        Assert.IsTrue(c.IsIllegalMode);
        Assert.AreEqual(TimeRef.Beat(256), c.Duration);
        Assert.AreEqual(150, c.Tempo.InitialBpm);
        Assert.HasCount(2, c.Tempo.Keyframes);

        var r2 = c.Rulers.Find(new RulerId("R2"))!;
        Assert.AreEqual(RulerDomain.Time, r2.Domain);
        Assert.AreEqual("冻结", r2.Name);
        Assert.IsFalse(r2.Visible);
        Assert.AreEqual(7, r2.DivisionsPerBeat);

        // 所有时间解析结果一致
        var oc = original.Chart;
        foreach (var (a, b) in oc.Lines.Zip(c.Lines))
        {
            Assert.AreEqual(a.Id, b.Id);
            Assert.AreEqual(a.Name, b.Name);
            for (double t = -1000; t < 40000; t += 777)
            {
                Assert.AreEqual(a.Properties.Position.Evaluate(t, oc.Time), b.Properties.Position.Evaluate(t, c.Time));
                Assert.AreEqual(a.Properties.Rotation.Evaluate(t, oc.Time), b.Properties.Rotation.Evaluate(t, c.Time));
                Assert.AreEqual(a.Properties.Opacity.Evaluate(t, oc.Time), b.Properties.Opacity.Evaluate(t, c.Time));
            }
        }

        var line = c.Lines[0];
        Assert.AreEqual(SpeedMode.Integral, line.SpeedMode);
        Assert.AreEqual(0, line.Properties.Opacity.InitialValue);
        Assert.IsInstanceOfType<MathEasing>(line.Properties.Rotation.Keyframes[0].Easing);
        Assert.AreEqual(new BezierEasing(0.2, 1.4, 0.6, 1), line.Properties.Position.Keyframes[1].Easing);

        var tap = line.Notes[0];
        Assert.AreEqual("a", tap.Name);
        Assert.AreEqual(-1, tap.Properties.Speed.InitialValue);
        Assert.AreEqual(NoteKind.Flick, tap.JudgedKind(c.Time));
        var hold = line.Notes[1];
        Assert.AreEqual(NoteKind.Hold, hold.Properties.Kind.InitialValue);
        Assert.AreEqual(new TimeRef(new RulerId("R1"), 40), hold.HoldEnd);
        Assert.AreEqual(NoteAnchorMode.LineCenter, hold.AnchorMode);
        Assert.IsTrue(hold.Properties.IsFake.InitialValue);

        var deco = c.Lines[1];
        Assert.AreEqual(line.Id, deco.ParentId);
        Assert.AreEqual(TimeRef.Beat(2), deco.Start);

        // 布局: [主线, 线组(装饰线: [装饰])]
        Assert.HasCount(2, c.Layout.Children);
        var group = (LineGroup)c.Layout.Children[1];
        Assert.AreEqual("装饰线", group.Name);
        Assert.IsFalse(group.IsExpanded);
        Assert.AreEqual(deco.Id, ((LineTrack)group.Children[0]).LineId);

        Assert.AreEqual(35, loaded.Metadata.AudioOffsetMs);
        Assert.AreEqual(TimeRef.Beat(4), loaded.Metadata.WorkAreaStart);
        Assert.IsFalse(loaded.Metadata.PreservePitch);
        Assert.AreEqual("song.ogg", loaded.Audio!.FileName);
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3, 4 }, loaded.Audio.Data);
        Assert.AreEqual("cover.png", loaded.Illustration!.FileName);
    }

    [TestMethod]
    public void UntouchedPropertiesAreOmitted()
    {
        var chart = new Chart();
        chart.AddLine(new JudgeLine());
        using var ms = new MemoryStream();
        AxpFile.Save(new Project { Chart = chart }, ms);
        ms.Position = 0;
        using var zip = new ZipArchive(ms);
        using var reader = new StreamReader(zip.GetEntry("chart.json")!.Open());
        string json = reader.ReadToEnd();
        StringAssert.Contains(json, "\"props\":{}");
    }

    private static string ChartJson(Chart chart)
    {
        using var ms = new MemoryStream();
        AxpFile.Save(new Project { Chart = chart }, ms);
        ms.Position = 0;
        using var zip = new ZipArchive(ms);
        using var reader = new StreamReader(zip.GetEntry("chart.json")!.Open());
        return reader.ReadToEnd();
    }

    private static MemoryStream ZipWithChart(string chartJson)
    {
        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        using (var w = new StreamWriter(zip.CreateEntry("chart.json").Open()))
            w.Write(chartJson);
        ms.Position = 0;
        return ms;
    }

    [TestMethod]
    public void Meters_RoundTrip_DefaultOmitted_OldFilesAreFourFour()
    {
        var chart = new Chart();
        Assert.DoesNotContain("\"meters\"", ChartJson(chart), "只有默认 4/4 时不写出");

        chart.Meters.SetPoints([new MeterPoint(0, new TimeSignature(3, 4)), new MeterPoint(12, new TimeSignature(7, 8))]);
        string json = ChartJson(chart);
        StringAssert.Contains(json, "\"meters\":[{\"beat\":0,\"num\":3,\"den\":4},{\"beat\":12,\"num\":7,\"den\":8}]");
        var loaded = AxpFile.Load(ZipWithChart(json)).Chart;
        CollectionAssert.AreEqual(chart.Meters.Points.ToArray(), loaded.Meters.Points.ToArray());
        // 深拷贝也带着拍号
        CollectionAssert.AreEqual(chart.Meters.Points.ToArray(), AxpFile.CloneChart(chart).Meters.Points.ToArray());

        // 旧文件 (没有 meters 字段) 读成全曲 4/4
        var old = AxpFile.Load(ZipWithChart("{\"formatVersion\":2}")).Chart;
        Assert.IsFalse(old.Meters.HasChanges);
        Assert.AreEqual(TimeSignature.Common, old.Meters.SignatureAt(100));

        // 非法拍号
        Assert.ThrowsExactly<InvalidDataException>(() =>
            AxpFile.Load(ZipWithChart("{\"formatVersion\":2,\"meters\":[{\"beat\":0,\"num\":3,\"den\":5}]}")));
    }

    [TestMethod]
    public void RejectsFutureAndLegacyVersions()
    {
        static MemoryStream Make(string chartJson)
        {
            var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            using (var w = new StreamWriter(zip.CreateEntry("chart.json").Open()))
                w.Write(chartJson);
            ms.Position = 0;
            return ms;
        }

        Assert.ThrowsExactly<InvalidDataException>(() => AxpFile.Load(Make("{\"formatVersion\":99}")));
        Assert.ThrowsExactly<InvalidDataException>(() => AxpFile.Load(Make("{\"formatVersion\":6}")));
        // 旧版 (WPF) 工程: 交给 LegacyAxpImporter 转换
        Assert.ThrowsExactly<LegacyAxpFormatException>(() => AxpFile.Load(Make("{\"judgementLines\":[]}")));
        Assert.ThrowsExactly<LegacyAxpFormatException>(() => AxpFile.Load(Make("{\"Duration\":0,\"JudgementLines\":[],\"formatVersion\":\"1.0\"}")));
        Assert.ThrowsExactly<LegacyAxpFormatException>(() => AxpFile.Load(Make("{\"formatVersion\":1}")));
    }

    [TestMethod]
    public void Version5_Written_Version2To4StillLoad()
    {
        StringAssert.StartsWith(ChartJson(new Chart()), "{\"formatVersion\":5");
        var v2 = AxpFile.Load(ZipWithChart("{\"formatVersion\":2,\"lines\":[]}"));
        Assert.IsNotNull(v2.Chart);
        var v3 = AxpFile.Load(ZipWithChart("{\"formatVersion\":3,\"lines\":[]}"));
        Assert.IsNotNull(v3.Chart);
        var v4 = AxpFile.Load(ZipWithChart("{\"formatVersion\":4,\"lines\":[]}"));
        Assert.IsNotNull(v4.Chart);
    }

    [TestMethod]
    public void HoldTail_RoundTrip_OldFilesAreFixed()
    {
        var chart = new Chart();
        var fixedLine = new JudgeLine { Name = "a" };
        var varying = new JudgeLine { Name = "b", HoldTail = HoldTailMode.Varying };
        chart.AddLine(fixedLine);
        chart.AddLine(varying);
        Assert.AreEqual(HoldTailMode.Fixed, fixedLine.HoldTail, "新判定线默认不变");

        string json = ChartJson(chart);
        StringAssert.Contains(json, "\"holdTail\":\"Varying\"");
        var loaded = AxpFile.Load(ZipWithChart(json)).Chart;
        Assert.AreEqual(HoldTailMode.Fixed, loaded.Lines[0].HoldTail);
        Assert.AreEqual(HoldTailMode.Varying, loaded.Lines[1].HoldTail);
        // 深拷贝 (后台任务、导出用) 也带着
        Assert.AreEqual(HoldTailMode.Varying, AxpFile.CloneChart(chart).Lines[1].HoldTail);

        // 旧文件 (版本 4, 没有 holdTail 字段) 的线一律是不变, 不管流速模式
        var old = AxpFile.Load(ZipWithChart(
            "{\"formatVersion\":4,\"lines\":[{\"id\":\"x\",\"speedMode\":\"Realtime\",\"props\":{},\"notes\":[]},{\"id\":\"y\",\"speedMode\":\"Integral\",\"props\":{},\"notes\":[]}]}")).Chart;
        Assert.HasCount(2, old.Lines);
        Assert.AreEqual(SpeedMode.Realtime, old.Lines[0].SpeedMode);
        Assert.IsTrue(old.Lines.All(l => l.HoldTail == HoldTailMode.Fixed));
    }

    [TestMethod]
    public void MathEasing_Domain_JsonRoundTrip_OmittedWhenDefault()
    {
        var opts = new System.Text.Json.JsonSerializerOptions { Converters = { new EasingJsonConverter() } };
        string Write(Easing e) => System.Text.Json.JsonSerializer.Serialize(e, opts);
        Easing Read(string json) => System.Text.Json.JsonSerializer.Deserialize<Easing>(json, opts)!;

        var plain = new MathEasing("t*t");
        Assert.AreEqual("{\"math\":\"t*t\"}", Write(plain), "默认定义域不写 domain");
        Assert.AreEqual(plain, Read(Write(plain)));

        var dom = new MathEasing("Math.sin(x)", 5, 10);
        StringAssert.Contains(Write(dom), "\"domain\":[5,10]");
        var back = (MathEasing)Read(Write(dom));
        Assert.AreEqual(dom, back);
        Assert.AreEqual(5, back.DomainStart);
        Assert.AreEqual(10, back.DomainEnd);
        Assert.AreEqual(dom.Evaluate(0.3), back.Evaluate(0.3), 1e-15);

        // 旧文件 (版本 3, 没有 domain) 的表达式照常读
        Assert.AreEqual(new MathEasing("1 - (1 - t)^3"), Read("{\"math\":\"1 - (1 - t)^3\"}"));
        Assert.ThrowsExactly<System.Text.Json.JsonException>(() => Read("{\"math\":\"t\",\"domain\":[1,2,3]}"));
    }

    [TestMethod]
    public void MathEasing_LimitFactor_Json()
    {
        var opts = new System.Text.Json.JsonSerializerOptions { Converters = { new EasingJsonConverter() } };
        string Write(Easing e) => System.Text.Json.JsonSerializer.Serialize(e, opts);
        Easing Read(string json) => System.Text.Json.JsonSerializer.Deserialize<Easing>(json, opts)!;

        // 有截取: 总是写倍数 (默认值也写), 读回相同
        var clamped = new MathEasing("1/x", -1, 1);
        Assert.AreEqual("{\"math\":\"1/x\",\"domain\":[-1,1],\"limit\":10000}", Write(clamped));
        var back = (MathEasing)Read(Write(clamped));
        Assert.AreEqual(clamped, back);
        Assert.AreEqual(1e4, back.LimitFactor);
        var big = new MathEasing("1/x", -1, 1, 1e6);
        Assert.AreEqual(big, Read(Write(big)));

        // 没有截取且是默认值: 不写; 不是默认值: 写 (改大到不截取的倍数不丢)
        Assert.AreEqual("{\"math\":\"t*t\"}", Write(new MathEasing("t*t")));
        var raised = new MathEasing("1/(x^2 + 1e-8)", -1, 3, 1e9);
        StringAssert.Contains(Write(raised), "\"limit\":1000000000");
        Assert.AreEqual(1e9, ((MathEasing)Read(Write(raised))).LimitFactor);

        // 旧文件 (没有 limit): 会被截取的按旧版的 1e6 读, 曲线与以前完全相同; 不会被截取的按默认值
        var legacy = (MathEasing)Read("{\"math\":\"1/x\",\"domain\":[-1,1]}");
        Assert.AreEqual(1e6, legacy.LimitFactor);
        Assert.AreEqual((1e6 + 1) / 2, legacy.Evaluate(0.5), 1e-6);
        Assert.AreEqual(legacy, Read(Write(legacy)), "再存一次也不变");
        Assert.AreEqual(1e4, ((MathEasing)Read("{\"math\":\"sin(x)\",\"domain\":[5,10]}")).LimitFactor);
    }

    [TestMethod]
    public void MathEasing_Domain_ProjectRoundTrip()
    {
        var project = new Project();
        var line = new JudgeLine();
        project.Chart.AddLine(line);
        line.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Ms(0), 0, new MathEasing("sin(x)", 5, 10)));
        line.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Ms(1000), 90, Easing.Linear));
        using var ms = new MemoryStream();
        AxpFile.Save(project, ms);
        ms.Position = 0;
        var loaded = AxpFile.Load(ms).Chart.Lines[0].Properties.Rotation.Keyframes[0].Easing;
        Assert.AreEqual(new MathEasing("sin(x)", 5, 10), loaded);
    }

    private static string MetadataJson(Project project)
    {
        using var ms = new MemoryStream();
        AxpFile.Save(project, ms);
        ms.Position = 0;
        using var zip = new ZipArchive(ms);
        using var reader = new StreamReader(zip.GetEntry("metadata.json")!.Open());
        return reader.ReadToEnd();
    }

    [TestMethod]
    public void NoteRowHeights_RoundTrip_OptionalField()
    {
        // 都是默认高度时不写出
        Assert.DoesNotContain("noteRowHeights", MetadataJson(new Project()));

        var project = BuildProject();
        string id = project.Chart.Lines[0].Id;
        project.Metadata.NoteRowHeights = new() { [id] = 64 };
        using var ms = new MemoryStream();
        AxpFile.Save(project, ms);
        ms.Position = 0;
        var loaded = AxpFile.Load(ms);
        Assert.AreEqual(64, loaded.Metadata.NoteRowHeights![id]);

        // 没有这个字段的文件 (版本 2、3) 照常读入, 全部默认
        var ms2 = new MemoryStream();
        using (var zip = new ZipArchive(ms2, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var w = new StreamWriter(zip.CreateEntry("chart.json").Open())) w.Write("{\"formatVersion\":2,\"lines\":[]}");
            using (var w = new StreamWriter(zip.CreateEntry("metadata.json").Open())) w.Write("{\"formatVersion\":2,\"editor\":{\"playheadMs\":5}}");
        }
        ms2.Position = 0;
        var old = AxpFile.Load(ms2);
        Assert.AreEqual(5, old.Metadata.PlayheadMs);
        Assert.IsNull(old.Metadata.NoteRowHeights);
    }

    [TestMethod]
    public void SaveToPath_IsAtomicReplace()
    {
        string dir = Path.Combine(Path.GetTempPath(), "axphi-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "a.axp");
            AxpFile.Save(BuildProject(), path);
            AxpFile.Save(BuildProject(), path); // 覆盖
            Assert.AreEqual("测试曲", AxpFile.Load(path).Chart.Info.SongName);
            Assert.IsFalse(File.Exists(path + ".saving"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
