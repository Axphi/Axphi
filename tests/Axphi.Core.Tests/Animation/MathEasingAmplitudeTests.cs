using System.IO.Compression;
using System.Text.Json;
using Axphi.Core.Animation;
using Axphi.Core.IO;
using Axphi.Core.IO.Rpe;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests.Animation;

/// <summary>
/// 公式缓动的幅度 k: 一段 A→B 写成 A + k·(f(x) − f(a))。两端值相同的公式 (f(a) = f(b)) 与前后值相同的关键帧 (A = B)
/// 时 k 是曲线带的参数; 其余情况 k 自动 (或无意义)。按分量 (标量、Vec2 的 x / y) 分四种情况。
/// </summary>
[TestClass]
public sealed class MathEasingAmplitudeTests
{
    private static RulerGraph Time(double bpm = 120) => new(new TempoMap(bpm));

    /// <summary>sin 在 [0, 2π] 上: 两端都是 0。</summary>
    private static MathEasing Sine(double kx = 1, double ky = 1) => new MathEasing("sin(x)", 0, 2 * Math.PI).WithAmplitude(kx, ky);

    private static AnimatedProperty<double> Scalar(double a, double b, Easing easing)
    {
        var p = new AnimatedProperty<double>();
        p.Add(new Keyframe<double>(TimeRef.Ms(0), a, easing));
        p.Add(new Keyframe<double>(TimeRef.Ms(1000), b));
        return p;
    }

    [TestMethod]
    public void FlatEnds_IsValid_NotAnError()
    {
        var m = Sine();
        Assert.IsTrue(m.IsValid, m.Error);
        Assert.IsTrue(m.HasFlatEnds);
        Assert.AreEqual(1, m.AmplitudeX);
        Assert.AreEqual(1, m.AmplitudeY);
        Assert.AreEqual(0, m.Offset(0), 1e-12);
        Assert.AreEqual(1, m.Offset(0.25), 1e-12);
        Assert.AreEqual(-1, m.Offset(0.75), 1e-12);
        Assert.AreEqual(0, m.Offset(1), 1e-12);

        // 普通公式没有幅度 (换了也是 1), Offset 为 0
        var normal = new MathEasing("x^2", 0, 1).WithAmplitude(5, 6);
        Assert.IsFalse(normal.HasFlatEnds);
        Assert.AreEqual(1, normal.AmplitudeX);
        Assert.AreEqual(1, normal.AmplitudeY);
        Assert.IsFalse(normal.StoresAmplitude);
        Assert.AreEqual(new MathEasing("x^2", 0, 1), normal);
        Assert.AreEqual(0, normal.Offset(0.5));

        // 两端都截到同一侧仍是错误 (端点本身无定义), 不算两端相同
        var huge = new MathEasing("1 / (x * (1 - x))", 0, 1);
        Assert.IsFalse(huge.IsValid);
        Assert.IsFalse(huge.HasFlatEnds);
    }

    [TestMethod]
    public void Equality_IncludesAmplitude()
    {
        Assert.AreEqual(Sine(2, 3), Sine(2, 3));
        Assert.AreNotEqual(Sine(2, 3), Sine(2, 4));
        Assert.AreNotEqual(Sine(), Sine(2));
        Assert.IsTrue(Sine(2).StoresAmplitude);
        Assert.IsFalse(Sine().StoresAmplitude);
        Assert.AreEqual(1, Sine(double.NaN).AmplitudeX, "非有限数按 1");
    }

    [TestMethod]
    public void Case2_SameValues_FlatEnds_UsesStoredK()
    {
        var time = Time();
        var p = Scalar(10, 10, Sine(50));
        Assert.AreEqual(10, p.Evaluate(0, time), 1e-9);
        Assert.AreEqual(60, p.Evaluate(250, time), 1e-9);   // 10 + 50·sin(π/2)
        Assert.AreEqual(10, p.Evaluate(500, time), 1e-9);
        Assert.AreEqual(-40, p.Evaluate(750, time), 1e-9);
        Assert.AreEqual(10, p.Evaluate(999.999, time), 1e-3);
        Assert.AreEqual(10, p.Evaluate(1000, time));

        // 默认 k = 1: 公式的输出就是属性的单位
        Assert.AreEqual(11, Scalar(10, 10, Sine()).Evaluate(250, time), 1e-9);
        // k = 0: 不动
        Assert.AreEqual(10, Scalar(10, 10, Sine(0)).Evaluate(250, time), 1e-12);
        // 默认定义域 [0, 1] 的两端相同的公式也一样
        Assert.AreEqual(10 + 3 * Math.Sin(Math.PI * 0.3), Scalar(10, 10, new MathEasing("sin(pi*x)").WithAmplitude(3, 1)).Evaluate(300, time), 1e-9);
    }

    [TestMethod]
    public void Case1_DifferentValues_NormalFormula_Unchanged()
    {
        var time = Time();
        var m = new MathEasing("x^2", 1, 3);
        var p = Scalar(0, 100, m);
        // (x² − 1) / 8 在 x = 2 处为 3/8
        Assert.AreEqual(37.5, p.Evaluate(500, time), 1e-9);
        Assert.AreEqual(100 * m.Evaluate(0.3), p.Evaluate(300, time), 1e-12);
        // 自动 k = (B − A) / (f(b) − f(a))
        Assert.AreEqual(8, m.EndpointSpan, 1e-12);
        Assert.AreEqual(1, m.CaseOf(0, 100));
    }

    [TestMethod]
    public void Case3_SameValues_NormalFormula_Flat()
    {
        var time = Time();
        var m = new MathEasing("x^2", 1, 3);
        var p = Scalar(7, 7, m);
        for (double t = 0; t <= 1000; t += 125) Assert.AreEqual(7, p.Evaluate(t, time), 1e-12);
        Assert.AreEqual(3, m.CaseOf(7, 7));
    }

    [TestMethod]
    public void Case4_DifferentValues_FlatEnds_Fallback()
    {
        var time = Time();
        // 缓动和关键帧冲突: 线性
        var p = Scalar(0, 100, Sine(50));
        Assert.AreEqual(25, p.Evaluate(250, time), 1e-9);
        Assert.AreEqual(4, Sine().CaseOf(0, 100));
        // 默认定义域 [0, 1] 没有特殊规则: 同样线性
        var q = Scalar(0, 100, new MathEasing("sin(pi*x)"));
        Assert.AreEqual(30, q.Evaluate(300, time), 1e-9);
        // 冲突检测 (纯函数)
        var (kfs, _) = ((IAnimatedProperty)q).ResolveSorted(time);
        Assert.IsTrue(EasingConflicts.DegradesToLinear(q, kfs[0], kfs[1], time));
        Assert.AreEqual(1, EasingConflicts.FindDegraded(q, time).Count());
        var same = Scalar(5, 5, Sine());
        Assert.IsFalse(EasingConflicts.DegradesToLinear(same, same.Keyframes[0], same.Keyframes[1], time), "值相同的段用幅度, 不冲突");
        Assert.IsFalse(EasingConflicts.DegradesToLinear(new MathEasing("x^2"), 0.0, 100.0));
        Assert.IsTrue(EasingConflicts.DegradesToLinear(Sine(), new Vec2(1, 2), new Vec2(1, 3)), "Vec2 有一个分量不同");
        Assert.IsFalse(EasingConflicts.DegradesToLinear(Sine(), new Vec2(1, 2), new Vec2(1, 2)));
    }

    [TestMethod]
    public void Vec2_PerComponent()
    {
        var time = Time();
        var p = new AnimatedProperty<Vec2>();
        // x: 相同 (情况 2, kx = 20); y: 不同 (情况 4, 线性退路)
        p.Add(new Keyframe<Vec2>(TimeRef.Ms(0), new Vec2(5, 0), Sine(20, 30)));
        p.Add(new Keyframe<Vec2>(TimeRef.Ms(1000), new Vec2(5, 8)));
        var v = p.Evaluate(250, time);
        Assert.AreEqual(25, v.X, 1e-9);
        Assert.AreEqual(2, v.Y, 1e-9);

        // 两个分量都相同: 各用各的 k
        var q = new AnimatedProperty<Vec2>();
        q.Add(new Keyframe<Vec2>(TimeRef.Ms(0), new Vec2(1, 2), Sine(20, -30)));
        q.Add(new Keyframe<Vec2>(TimeRef.Ms(1000), new Vec2(1, 2)));
        var w = q.Evaluate(250, time);
        Assert.AreEqual(21, w.X, 1e-9);
        Assert.AreEqual(-28, w.Y, 1e-9);
    }

    [TestMethod]
    public void Tolerance_NearlyEqualCounts()
    {
        Assert.IsTrue(MathEasing.SameValue(100, 100 + 5e-8));     // 1e-9 · 100 = 1e-7
        Assert.IsFalse(MathEasing.SameValue(100, 100 + 2e-7));
        Assert.IsTrue(MathEasing.SameValue(0, 5e-10));             // 小数值按 1 算
        Assert.IsFalse(MathEasing.SameValue(0, 2e-9));

        var time = Time();
        // 几乎相同的两端值按情况 2
        Assert.AreEqual(60, Scalar(10, 10 + 1e-12, Sine(50)).Evaluate(250, time), 1e-6);
        // 公式两端几乎相同 (相对 1e-6 以内) 也算两端相同, 不会把 k 放大成噪声
        var near = new MathEasing("sin(x) + 1e-8 * x", 0, 2 * Math.PI).WithAmplitude(50, 1);
        Assert.IsTrue(near.HasFlatEnds);
        Assert.AreEqual(60, Scalar(10, 10, near).Evaluate(250, time), 1e-5);
    }

    [TestMethod]
    public void KeyframeExpressions_DecidedByCurrentValues()
    {
        var time = Time();
        var p = new AnimatedProperty<double>();
        p.Add(new Keyframe<double>(TimeRef.Ms(0), 0, Sine(10)) { ValueExpression = "a" });
        p.Add(new Keyframe<double>(TimeRef.Ms(1000), 0) { ValueExpression = "b" });
        var binding = new FakeBinding();
        binding.Functions["a"] = ms => ms / 10;          // a(t) = t/10
        binding.Functions["b"] = ms => ms / 10;          // 与 a 相同
        p.KeyframeExpressionBinding = binding;
        // 两端在当前时刻相同: a(t) + k·(f(x) − f(a))
        Assert.AreEqual(25 + 10, p.Evaluate(250, time), 1e-9);

        // b 与 a 不同: 情况 4 (线性退路), 两端在当前时刻混合
        binding.Functions["b"] = ms => 100 + ms;
        double u = 0.25;
        Assert.AreEqual(25 * (1 - u) + 350 * u, p.Evaluate(250, time), 1e-9);
    }

    [TestMethod]
    public void SpeedIntegral_UsesAmplitude()
    {
        var time = Time();
        var speed = Scalar(2, 2, new MathEasing("x * (1 - x)", 0, 1).WithAmplitude(6, 1));
        var s = new SpeedIntegrator(speed);
        // ∫₀¹ 2 + 6·x(1 − x) dx = 2 + 1 = 3 (速度 × 秒, 1 秒)
        Assert.AreEqual(3, s.Distance(0, 1000, time), 1e-9);
        // 前一半: ∫₀^½ 2 + 6(x − x²) = 1 + 6(1/8 − 1/24) = 1.5
        Assert.AreEqual(1.5, s.Distance(0, 500, time), 1e-9);
    }

    [TestMethod]
    public void Shape_FlatEndsScaledByOwnRange()
    {
        var m = Sine(50);
        // sin 的值域 [−1, 1] 缩放到 [0, 1]: 起点 0.5, 峰 1, 谷 0
        Assert.AreEqual(0.5, m.Shape(0), 1e-9);
        Assert.AreEqual(1, m.Shape(0.25), 1e-6);
        Assert.AreEqual(0, m.Shape(0.75), 1e-6);
        Assert.AreEqual(0.5, m.Shape(1), 1e-9);
        // 常数: 0
        Assert.AreEqual(0, new MathEasing("5", 0, 1).Shape(0.4));
        // 普通曲线就是 Evaluate
        var q = new MathEasing("x^2", 0, 2);
        Assert.AreEqual(q.Evaluate(0.3), q.Shape(0.3));
    }

    [TestMethod]
    public void Json_RoundTrip_AndDefaultOmitted()
    {
        var opts = new JsonSerializerOptions { Converters = { new EasingJsonConverter() } };
        string Write(Easing e) => JsonSerializer.Serialize(e, opts);
        Easing Read(string s) => JsonSerializer.Deserialize<Easing>(s, opts)!;

        var withK = Sine(50, -2.5);
        string json = Write(withK);
        StringAssert.Contains(json, "\"k\":[50,-2.5]");
        Assert.AreEqual(withK, Read(json));
        Assert.DoesNotContain("\"k\"", Write(Sine()), "k = 1 不写");
        Assert.DoesNotContain("\"k\"", Write(new MathEasing("x^2", 0, 2)), "普通公式不写");
        // 一个数: 两个分量相同
        var one = (MathEasing)Read("{\"math\":\"sin(x)\",\"domain\":[0,6.283185307179586],\"k\":7}");
        Assert.AreEqual(7, one.AmplitudeX);
        Assert.AreEqual(7, one.AmplitudeY);
        // 没有 k (旧文件): 1
        Assert.AreEqual(1, ((MathEasing)Read("{\"math\":\"sin(x)\",\"domain\":[0,6.283185307179586]}")).AmplitudeX);
    }

    [TestMethod]
    public void AxpFile_RoundTrip_AndOldFileLoadsWithDefaultK()
    {
        var chart = new Chart(120);
        var line = new JudgeLine();
        chart.AddLine(line);
        line.Properties.Rotation.SetAll([
            new Keyframe<double>(TimeRef.Beat(0), 30, Sine(45)),
            new Keyframe<double>(TimeRef.Beat(4), 30),
        ]);
        line.Properties.Position.SetAll([
            new Keyframe<Vec2>(TimeRef.Beat(0), new Vec2(1, 2), Sine(3, -4)),
            new Keyframe<Vec2>(TimeRef.Beat(4), new Vec2(1, 2)),
        ]);
        var json = ChartJson(chart);
        StringAssert.StartsWith(json, $"{{\"formatVersion\":{AxpFile.CurrentFormatVersion}");

        var loaded = AxpFile.Load(ZipWithChart(json)).Chart;
        var lp = loaded.Lines[0].Properties;
        Assert.AreEqual(Sine(45), lp.Rotation.Keyframes[0].Easing);
        Assert.AreEqual(Sine(3, -4), lp.Position.Keyframes[0].Easing);
        for (double b = 0; b <= 4; b += 0.25)
        {
            double ms = chart.Tempo.BeatToMs(b);
            Assert.AreEqual(line.Properties.Rotation.Evaluate(ms, chart.Time), lp.Rotation.Evaluate(ms, loaded.Time), 1e-9);
            Assert.AreEqual(line.Properties.Position.Evaluate(ms, chart.Time), lp.Position.Evaluate(ms, loaded.Time));
        }

        // 版本 7 的文件 (没有 k 字段): k = 1
        var old = json.Replace($"\"formatVersion\":{AxpFile.CurrentFormatVersion}", "\"formatVersion\":7").Replace(",\"k\":[45,1]", "");
        Assert.DoesNotContain("[45,1]", old);
        var oldChart = AxpFile.Load(ZipWithChart(old)).Chart;
        var e = (MathEasing)oldChart.Lines[0].Properties.Rotation.Keyframes[0].Easing;
        Assert.AreEqual(1, e.AmplitudeX);
        Assert.AreEqual(31, oldChart.Lines[0].Properties.Rotation.Evaluate(oldChart.Tempo.BeatToMs(1), oldChart.Time), 1e-9);
    }

    [TestMethod]
    public void RpeExport_BakesAmplitudeSegment()
    {
        var chart = new Chart(120);
        var line = new JudgeLine();
        chart.AddLine(line);
        line.Properties.Rotation.SetAll([
            new Keyframe<double>(TimeRef.Beat(0), 0, Easing.Linear),
            new Keyframe<double>(TimeRef.Beat(1), 30, Sine(45)),
            new Keyframe<double>(TimeRef.Beat(3), 30, new PresetEasing(EasingPreset.SineIn)),
            new Keyframe<double>(TimeRef.Beat(4), 0),
        ]);
        var back = RpeChartImporter.Import(RpeChartExporter.Export(new Project { Chart = chart }).Json).Project.Chart;
        var rot = line.Properties.Rotation;
        var backRot = back.Lines[0].Properties.Rotation;
        // 情况 2 的段确实在动
        Assert.AreEqual(30 - 45, rot.Evaluate(chart.Tempo.BeatToMs(2.5), chart.Time), 1e-9);
        for (double b = -0.5; b <= 4.5; b += 0.03125)
            Assert.AreEqual(rot.Evaluate(chart.Tempo.BeatToMs(b), chart.Time),
                backRot.Evaluate(back.Tempo.BeatToMs(b), back.Time), 0.1, $"beat {b}");
    }

    [TestMethod]
    public void LegalScale_FlatFormula_IsNotSignOnly()
    {
        var p = new AnimatedProperty<Vec2>(Vec2.One);
        p.SetAll([
            new Keyframe<Vec2>(TimeRef.Beat(0), Vec2.One, Sine(0.5, 0.5)),
            new Keyframe<Vec2>(TimeRef.Beat(1), Vec2.One),
        ]);
        Assert.IsFalse(SignScale.IsSignOnly(p), "值相同的关键帧之间也会动");
    }

    // ---- 默认定义域 [0, 1] 不再特殊 ----

    [TestMethod]
    public void DefaultDomain_SameRulesAsAnyDomain()
    {
        Assert.AreEqual(0.125, new MathEasing("t^3").Evaluate(0.5));
        Assert.AreEqual(0.25, new MathEasing("x^2+2").Evaluate(0.5), 1e-12);
        // 两端相同: 与自定义定义域一样, Evaluate 是线性 (值不同的段), 值相同的段按幅度动
        var flat = new MathEasing("sin(pi*x)");
        Assert.IsTrue(flat.HasFlatEnds);
        Assert.AreEqual(0.3, flat.Evaluate(0.3), 1e-15);
        Assert.AreEqual(10 + Math.Sin(Math.PI * 0.3), Scalar(10, 10, flat).Evaluate(300, Time()), 1e-9);
    }

    [TestMethod]
    public void UpgradeLegacy_SameValuesInsideTheSegment()
    {
        // f(0) = 0
        var old = new MathEasing("sin(pi*x)");
        var up = MathEasing.UpgradeLegacy(old)!;
        Assert.AreEqual("t < 1 ? (sin(pi*x)) : 1", up.Expression);
        Assert.IsFalse(up.HasFlatEnds);
        for (int i = 1; i < 100; i++)
        {
            double t = i / 100.0;
            Assert.AreEqual(Math.Sin(Math.PI * t), up.Evaluate(t), 0, $"t={t}");
        }
        Assert.AreEqual(0, up.Evaluate(0));
        Assert.AreEqual(1, up.Evaluate(1));

        // f(0) ≠ 0: 段内相同, 只有 t = 0 那一刻不同
        var offset = MathEasing.UpgradeLegacy(new MathEasing("0.5 + 0.3*sin(2*pi*x)"))!;
        Assert.AreEqual("0 < t ? (t < 1 ? (0.5 + 0.3*sin(2*pi*x)) : 1) : 0", offset.Expression);
        for (int i = 1; i < 100; i++)
        {
            double t = i / 100.0;
            Assert.AreEqual(0.5 + 0.3 * Math.Sin(2 * Math.PI * t), offset.Evaluate(t), 1e-15);
        }

        // 不需要换的
        Assert.IsNull(MathEasing.UpgradeLegacy(new MathEasing("x^2")));
        Assert.IsNull(MathEasing.UpgradeLegacy(Sine()), "有定义域的本来就没有特殊规则");
        Assert.IsNull(MathEasing.UpgradeLegacy(new MathEasing("x +")));
    }

    [TestMethod]
    public void OldFile_DefaultDomainFlatFormula_KeepsOldValues()
    {
        var chart = new Chart(120);
        var line = new JudgeLine();
        chart.AddLine(line);
        line.Properties.Rotation.SetAll([
            new Keyframe<double>(TimeRef.Ms(0), 0, new MathEasing("sin(pi*x)")),
            new Keyframe<double>(TimeRef.Ms(1000), 100),
        ]);
        chart.Tempo.AddKeyframe(new TempoKeyframe(TimeRef.Beat(8), 120) { Easing = new MathEasing("sin(pi*x)") });
        chart.Tempo.AddKeyframe(new TempoKeyframe(TimeRef.Beat(16), 180));
        string json = ChartJson(chart);

        // 版本 7: 按旧规则 (原样 f(t)) 的值
        var old = AxpFile.Load(ZipWithChart(json.Replace($"\"formatVersion\":{AxpFile.CurrentFormatVersion}", "\"formatVersion\":7"))).Chart;
        var rot = old.Lines[0].Properties.Rotation;
        Assert.AreEqual(new MathEasing("t < 1 ? (sin(pi*x)) : 1"), rot.Keyframes[0].Easing);
        for (int ms = 50; ms < 1000; ms += 50)
            Assert.AreEqual(100 * Math.Sin(Math.PI * ms / 1000.0), rot.Evaluate(ms, old.Time), 1e-9, $"{ms}");
        Assert.AreEqual(new MathEasing("t < 1 ? (sin(pi*x)) : 1"), old.Tempo.Keyframes[0].Easing, "BPM 曲线也换");

        // 版本 8: 现在的规则 (冲突, 线性)
        var now = AxpFile.Load(ZipWithChart(json)).Chart;
        Assert.AreEqual(30, now.Lines[0].Properties.Rotation.Evaluate(300, now.Time), 1e-9);
    }

    [TestMethod]
    public void RpeClamped_SameValuesAsRpe()
    {
        // 普通的截取曲线: 现在也归一化, 只差舍入
        foreach (var (preset, l, r) in new[] { (EasingPreset.QuadIn, 0.2, 0.7), (EasingPreset.SineOut, 0.0, 0.5), (EasingPreset.ElasticOut, 0.1, 0.9), (EasingPreset.BackIn, 0.3, 1.0) })
        {
            var e = (MathEasing)RpeEasings.Clamped(preset, l, r);
            Assert.IsFalse(e.HasFlatEnds);
            for (int i = 0; i <= 64; i++)
            {
                double t = i / 64.0;
                Assert.AreEqual(RpeEasings.EvaluateClamped(preset, l, r, t), e.Evaluate(t), 1e-12, $"{preset} [{l}, {r}] t={t}");
            }
        }

        // 两端等值的截取 (BounceOut 在 [1/2.75, 1] 上两端都是 1): RPE 按原样求值, 段内相同
        double bl = 1 / 2.75;
        var flat = (MathEasing)RpeEasings.Clamped(EasingPreset.BounceOut, bl, 1);
        Assert.IsFalse(flat.HasFlatEnds, "换成了能归一化的等价形式");
        for (int i = 1; i < 64; i++)
        {
            double t = i / 64.0;
            Assert.AreEqual(RpeEasings.EvaluateClamped(EasingPreset.BounceOut, bl, 1, t), flat.Evaluate(t), 1e-12, $"t={t}");
        }
        Assert.IsTrue(RpeEasings.TryParseClamped(flat, out var p, out double l2, out double r2));
        Assert.AreEqual(EasingPreset.BounceOut, p);
        Assert.AreEqual(bl, l2);
        Assert.AreEqual(1, r2);

        // 旧工程里存的是旧写法 (没有外层): 读入时换算后与现在导入的写法逐字相同, 导出时仍认得出
        string wrapped = flat.Expression;
        Assert.IsTrue(wrapped.StartsWith("t < 1 ? (", StringComparison.Ordinal) || wrapped.StartsWith("0 < t ? (", StringComparison.Ordinal), wrapped);
        string oldText = wrapped.StartsWith("t < 1 ? (", StringComparison.Ordinal)
            ? wrapped["t < 1 ? (".Length..^") : 1".Length]
            : wrapped["0 < t ? (t < 1 ? (".Length..^") : 1) : 0".Length];
        Assert.AreEqual(wrapped, MathEasing.UpgradeLegacy(new MathEasing(oldText))!.Expression);
    }

    // ---- 工具 ----

    private sealed class FakeBinding : IKeyframeExpressionBinding
    {
        public Dictionary<string, Func<double, double>> Functions { get; } = [];
        public long Generation => 0;

        public object Evaluate(IKeyframe keyframe, bool inSlot, string expression, double ms, ITimeResolver time, object value) =>
            Functions.TryGetValue(expression, out var f) ? f(ms) : value;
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
}
