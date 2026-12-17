using System.IO.Compression;
using Axphi.Core.IO;
using Axphi.Core.IO.Rpe;
using Axphi.Core.Model;

namespace Axphi.Core.Tests.IO;

/// <summary>难度可以是任意文本: 内置难度 (EZ / HD / IN / AT / SP / Legacy) 或自定义 (存在 CustomDifficulty, 可选字段)。</summary>
[TestClass]
public sealed class DifficultyTests
{
    [TestMethod]
    public void ParseLabel_BuiltInNamesIgnoreCase_OtherTextIsCustom_BlankClearsCustom()
    {
        Assert.AreEqual((Difficulty.HD, (string?)null), ChartInfo.ParseDifficultyLabel("hd", Difficulty.IN));
        Assert.AreEqual((Difficulty.Legacy, (string?)null), ChartInfo.ParseDifficultyLabel(" LEGACY ", Difficulty.IN));
        Assert.AreEqual((Difficulty.AT, (string?)"SP?"), ChartInfo.ParseDifficultyLabel(" SP? ", Difficulty.AT));
        Assert.AreEqual((Difficulty.IN, (string?)"2"), ChartInfo.ParseDifficultyLabel("2", Difficulty.IN), "数字不当作枚举值");
        Assert.AreEqual((Difficulty.EZ, (string?)null), ChartInfo.ParseDifficultyLabel("  ", Difficulty.EZ));
        Assert.AreEqual((Difficulty.EZ, (string?)null), ChartInfo.ParseDifficultyLabel(null, Difficulty.EZ));
    }

    [TestMethod]
    public void Label_CustomOverridesBuiltIn()
    {
        var info = new ChartInfo { Difficulty = Difficulty.AT };
        Assert.AreEqual("AT", info.DifficultyLabel);
        info.CustomDifficulty = "Special";
        Assert.AreEqual("Special", info.DifficultyLabel);
        info.CustomDifficulty = " ";
        Assert.AreEqual("AT", info.DifficultyLabel);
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

    private static string ChartJson(Chart chart)
    {
        using var ms = new MemoryStream();
        AxpFile.Save(new Project { Chart = chart }, ms);
        ms.Position = 0;
        using var zip = new ZipArchive(ms);
        using var reader = new StreamReader(zip.GetEntry("chart.json")!.Open());
        return reader.ReadToEnd();
    }

    [TestMethod]
    public void AxpFile_CustomDifficulty_RoundTrips_OmittedWhenNone()
    {
        var chart = new Chart();
        chart.Info.Difficulty = Difficulty.SP;
        Assert.DoesNotContain("customDifficulty", ChartJson(chart), "没有自定义时不写出 (可选字段)");

        chart.Info.CustomDifficulty = "SP? 测试";
        string json = ChartJson(chart);
        StringAssert.StartsWith(json, $"{{\"formatVersion\":{AxpFile.CurrentFormatVersion}");
        var loaded = AxpFile.Load(ZipWithChart(json)).Chart.Info;
        Assert.AreEqual(Difficulty.SP, loaded.Difficulty);
        Assert.AreEqual("SP? 测试", loaded.CustomDifficulty);
        Assert.AreEqual("SP? 测试", loaded.DifficultyLabel);
    }

    [TestMethod]
    public void AxpFile_Version2_WithAndWithoutCustomDifficulty_Loads()
    {
        var plain = AxpFile.Load(ZipWithChart("""{"formatVersion":2,"info":{"songName":"a","difficulty":"HD","level":12.5},"lines":[]}""")).Chart.Info;
        Assert.AreEqual(Difficulty.HD, plain.Difficulty);
        Assert.IsNull(plain.CustomDifficulty);
        Assert.AreEqual("HD", plain.DifficultyLabel);
        Assert.AreEqual(12.5, plain.Level);

        var custom = AxpFile.Load(ZipWithChart("""{"formatVersion":2,"info":{"difficulty":"AT","customDifficulty":"XX"},"lines":[]}""")).Chart.Info;
        Assert.AreEqual(Difficulty.AT, custom.Difficulty);
        Assert.AreEqual("XX", custom.DifficultyLabel);
    }

    [TestMethod]
    public void Rpe_LevelText_UsesCustomLabel_FullLevelTextKeptVerbatim()
    {
        var info = new ChartInfo { Difficulty = Difficulty.IN, Level = 14.5 };
        Assert.AreEqual("IN Lv.14.5", RpeChartExporter.LevelText(info));
        info.CustomDifficulty = "SP?";
        Assert.AreEqual("SP? Lv.14.5", RpeChartExporter.LevelText(info));
        info.CustomDifficulty = "SP Lv.?"; // 从 RPE 导入的完整等级文本
        Assert.AreEqual("SP Lv.?", RpeChartExporter.LevelText(info));
    }

    [TestMethod]
    public void Rpe_ApplyLevel_CustomLabelWithLevel_RoundTrips()
    {
        foreach (var (text, label, level) in new[] { ("SP? Lv.15", "SP?", 15.0), ("AT Lv.15.8", "AT", 15.8), ("SP Lv.?", "SP Lv.?", 0.0) })
        {
            var info = new ChartInfo();
            RpeChartImporter.ApplyLevel(info, text);
            Assert.AreEqual(label, info.DifficultyLabel, text);
            Assert.AreEqual(level, info.Level, 1e-9, text);
            Assert.AreEqual(text, RpeChartExporter.LevelText(info), "导入再导出不变: " + text);
        }
    }
}
