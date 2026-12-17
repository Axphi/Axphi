using System.IO.Compression;
using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.IO;
using Axphi.Core.IO.Official;
using Axphi.Core.IO.Rpe;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests.Animation;

/// <summary>
/// 关键帧表达式: 关键帧的值槽是表达式, 两个关键帧之间 v(t) = a(t)·(1 − p) + b(t)·p。
/// Core 不依赖脚本引擎, 这里用 C# 函数模拟引擎挂上的求值器。
/// </summary>
[TestClass]
public sealed class KeyframeExpressionTests
{
    private static RulerGraph Time(double bpm = 120) => new(new TempoMap(bpm));

    /// <summary>按表达式文本查 C# 函数 (ms, value) → 结果; 记录调用。</summary>
    private sealed class FakeBinding : IKeyframeExpressionBinding
    {
        public Dictionary<string, Func<double, object, object>> Functions { get; } = [];
        public List<(string Expression, double Ms, bool InSlot)> Calls { get; } = [];
        public long Generation { get; set; }

        public object Evaluate(IKeyframe keyframe, bool inSlot, string expression, double ms, ITimeResolver time, object value)
        {
            Calls.Add((expression, ms, inSlot));
            return Functions.TryGetValue(expression, out var f) ? f(ms, value) : value;
        }
    }

    private static Keyframe<T> Kf<T>(double ms, T value, Easing? easing = null, string? expr = null) where T : struct =>
        new Keyframe<T>(TimeRef.Ms(ms), value, easing ?? Easing.Linear) { ValueExpression = expr };

    // ================= 插值 =================

    [TestMethod]
    public void BothEnds_MixedByEasingAtCurrentTime()
    {
        var time = Time();
        var easing = new PresetEasing(EasingPreset.QuadIn);
        var p = new AnimatedProperty<double>();
        p.Add(Kf(0, 5.0, easing, "a"));
        p.Add(Kf(1000, 7.0, expr: "b"));
        var b = new FakeBinding();
        b.Functions["a"] = (ms, v) => (double)v + ms / 100;     // a(t) = 5 + t/100
        b.Functions["b"] = (ms, v) => (double)v * 100 + ms;     // b(t) = 700 + t
        p.KeyframeExpressionBinding = b;

        foreach (double ms in new[] { 0.0, 250, 500, 999 })
        {
            double u = ms / 1000, e = easing.Evaluate(u);
            double a = 5 + ms / 100, bv = 700 + ms;
            Assert.AreEqual(a * (1 - e) + bv * e, p.Evaluate(ms, time), 1e-9, $"t={ms}");
        }
        // 关键帧时刻取离开值; 最后一个之后是它的表达式在当前时刻的值
        Assert.AreEqual(700 + 1000, p.Evaluate(1000, time), 1e-9);
        Assert.AreEqual(700 + 3000, p.Evaluate(3000, time), 1e-9);
        // 第一个之前: 第一个关键帧的表达式在当前时刻的值
        Assert.AreEqual(5 - 2, p.Evaluate(-200, time), 1e-9);
    }

    [TestMethod]
    public void OneEnd_ConstantOtherEnd_AndNoBindingUsesConstants()
    {
        var time = Time();
        var p = new AnimatedProperty<double>();
        p.Add(Kf(0, 0.0));
        p.Add(Kf(1000, 10.0, expr: "b"));
        Assert.AreEqual(5, p.Evaluate(500, time), 1e-12, "没挂接求值器时按存的常量");

        var b = new FakeBinding();
        b.Functions["b"] = (ms, v) => (double)v + ms;
        p.KeyframeExpressionBinding = b;
        // 0·(1 − 0.5) + (10 + 500)·0.5
        Assert.AreEqual(255, p.Evaluate(500, time), 1e-12);
        Assert.IsTrue(p.HasKeyframeExpressions);
    }

    [TestMethod]
    public void Hold_UsesStartOnly_DoesNotEvaluateOtherEnd()
    {
        var time = Time();
        var p = new AnimatedProperty<double>();
        p.Add(Kf(0, 1.0, Easing.Hold, "a"));
        p.Add(Kf(1000, 10.0, expr: "b"));
        var b = new FakeBinding();
        b.Functions["a"] = (ms, v) => (double)v + ms / 1000;
        b.Functions["b"] = (_, _) => throw new AssertFailedException("定格段不应求另一端");
        p.KeyframeExpressionBinding = b;
        Assert.AreEqual(1.5, p.Evaluate(500, time), 1e-12);
        Assert.IsTrue(b.Calls.All(c => c.Expression == "a"));
    }

    [TestMethod]
    public void Split_InAndOutSlotsEvaluatedSeparately()
    {
        var time = Time();
        var p = new AnimatedProperty<double>();
        p.Add(Kf(0, 0.0));
        p.Add(new Keyframe<double>(TimeRef.Ms(1000), 100) { InValue = 10, InValueExpression = "in", ValueExpression = "out" });
        p.Add(Kf(2000, 0.0));
        var b = new FakeBinding();
        b.Functions["in"] = (ms, v) => (double)v * 2;        // 20
        b.Functions["out"] = (ms, v) => (double)v + ms / 10;  // 100 + t/10
        p.KeyframeExpressionBinding = b;

        Assert.AreEqual(10, p.Evaluate(500, time), 1e-12, "前一段终点是进入值的表达式");
        Assert.AreEqual(200, p.Evaluate(1000, time), 1e-12, "这一时刻起是离开值的表达式");
        Assert.AreEqual((100 + 150) * 0.5, p.Evaluate(1500, time), 1e-12);
        Assert.IsTrue(b.Calls.Any(c => c.Expression == "in" && c.InSlot));
        Assert.IsTrue(b.Calls.Any(c => c.Expression == "out" && !c.InSlot));
        // 单独求一个值槽
        var k = p.Keyframes[1];
        Assert.AreEqual(20.0, p.EvaluateSlot(k, true, 300, time));
        Assert.AreEqual(130.0, p.EvaluateSlot(k, false, 300, time));
    }

    [TestMethod]
    public void FirstKeyframeSplit_BeforeRangeUsesInSlotExpression()
    {
        var time = Time();
        var p = new AnimatedProperty<double>();
        p.Add(new Keyframe<double>(TimeRef.Ms(1000), 1) { InValue = 0, InValueExpression = "in" });
        var b = new FakeBinding();
        b.Functions["in"] = (ms, _) => ms;
        p.KeyframeExpressionBinding = b;
        Assert.AreEqual(400, p.Evaluate(400, time), 1e-12);
        Assert.AreEqual(1, p.Evaluate(1000, time), 1e-12);
        Assert.AreEqual(1, p.Evaluate(4000, time), 1e-12);
    }

    [TestMethod]
    public void SingleKeyframe_IsItsValueAtCurrentTime()
    {
        var time = Time();
        var p = new AnimatedProperty<double>();
        p.Add(Kf(1000, 3.0, expr: "e"));
        var b = new FakeBinding();
        b.Functions["e"] = (ms, v) => (double)v + ms;
        p.KeyframeExpressionBinding = b;
        Assert.AreEqual(3, p.Evaluate(0, time), 1e-12);
        Assert.AreEqual(5003, p.Evaluate(5000, time), 1e-12);
    }

    [TestMethod]
    public void Vec2_ComponentsMixed()
    {
        var time = Time();
        var p = new AnimatedProperty<Vec2>();
        p.Add(Kf(0, new Vec2(0, 0), expr: "a"));
        p.Add(Kf(1000, new Vec2(10, 20)));
        var b = new FakeBinding();
        b.Functions["a"] = (ms, _) => new Vec2(ms, -ms);
        p.KeyframeExpressionBinding = b;
        // a(500) = (500, -500), b = (10, 20)
        Assert.AreEqual(new Vec2(255, -240), p.Evaluate(500, time));
    }

    [TestMethod]
    public void DiscreteTypes_DoNotSupportExpressions()
    {
        var kind = new AnimatedProperty<NoteKind>();
        Assert.IsFalse(kind.SupportsKeyframeExpressions);
        var k = new Keyframe<NoteKind>(TimeRef.Ms(0), NoteKind.Tap);
        Assert.AreSame(k, k.WithExpression(false, "value"));
        var tempo = new TempoMap(120);
        Assert.IsFalse(((IAnimatedProperty)new TempoProperty(tempo, new RulerGraph(tempo))).SupportsKeyframeExpressions, "BPM 不支持");
        Assert.IsTrue(new AnimatedProperty<double>().SupportsKeyframeExpressions);
    }

    [TestMethod]
    public void WithExpression_NormalizesAndInSlotNeedsSplit()
    {
        IKeyframe k = Kf(0, 1.0);
        Assert.AreSame(k, k.WithExpression(true, "x"), "普通关键帧没有进入值槽");
        var e = k.WithExpression(false, "value + 1 \r\n");
        Assert.AreEqual("value + 1", e.ValueExpression, "去掉末尾空白 (同属性表达式)");
        Assert.AreEqual("a\nb", k.WithExpression(false, "a\r\nb").ValueExpression);
        Assert.IsTrue(e.HasExpression);
        Assert.IsNull(e.WithExpression(false, "   ").ValueExpression);

        var split = k.WithInValue(2.0).WithExpression(true, "value * 2");
        Assert.AreEqual("value * 2", split.InValueExpression);
        // 转回普通关键帧: 进入值的表达式一起去掉
        var plain = split.WithInValue(null);
        Assert.IsNull(plain.InValueExpression);
        Assert.IsFalse(plain.HasExpression);
    }

    [TestMethod]
    public void MergeSameTime_ExpressionsFollowTheirSlots()
    {
        var time = Time();
        var p = new AnimatedProperty<double>();
        p.SetAll([Kf(0, 0.0), Kf(1000, 5.0, expr: "first"), Kf(1000, 7.0, expr: "second")]);
        KeyframeJumps.Normalize(p, time);
        Assert.HasCount(2, p.Keyframes);
        var k = p.Keyframes[1];
        Assert.IsTrue(k.IsSplit);
        Assert.AreEqual(5.0, k.InValue);
        Assert.AreEqual("first", k.InValueExpression);
        Assert.AreEqual(7.0, k.Value);
        Assert.AreEqual("second", k.ValueExpression);

        // 值相同但表达式不同: 仍然是双向的
        var q = new AnimatedProperty<double>();
        q.SetAll([Kf(1000, 5.0, expr: "x"), Kf(1000, 5.0)]);
        KeyframeJumps.Normalize(q, time);
        Assert.IsTrue(q.Keyframes.Single().IsSplit);
        Assert.AreEqual("x", q.Keyframes.Single().InValueExpression);
        Assert.IsNull(q.Keyframes.Single().ValueExpression);
    }

    [TestMethod]
    public void SignOnlyAndSimplifier_TreatExpressionKeyframesAsVarying()
    {
        var scale = new AnimatedProperty<Vec2>(Vec2.One);
        scale.SetAll([Kf(0, Vec2.One, Easing.Hold), Kf(1000, new Vec2(-1, 1), Easing.Hold)]);
        Assert.IsTrue(SignScale.IsSignOnly(scale));
        scale.Replace(0, scale.Keyframes[0] with { ValueExpression = "value" });
        Assert.IsFalse(SignScale.IsSignOnly(scale), "带表达式的值随时间变, 不再只是翻转");

        // 合并单位斜坡: 带表达式的关键帧不动
        var rulers = Time();
        var p = new AnimatedProperty<double>();
        double unitMs = rulers.ToMs(TimeRef.Beat(KeyframeSimplifier.UnitBeats));
        p.SetAll([Kf(0, 1.0), Kf(1000, 1.0, expr: "value"), Kf(1000 + unitMs, 5.0)]);
        Assert.IsEmpty(KeyframeSimplifier.MergeUnitRamps(p, rulers));
        p.Replace(1, p.Keyframes[1] with { ValueExpression = null });
        Assert.IsNotEmpty(KeyframeSimplifier.MergeUnitRamps(p, rulers));
    }

    // ================= 速度积分 =================

    /// <summary>密集梯形积分 (参照)。</summary>
    private static double Dense(Func<double, double> f, double from, double to, double step = 0.02)
    {
        if (to < from) return -Dense(f, to, from, step);
        int n = (int)Math.Ceiling((to - from) / step);
        double h = (to - from) / n, sum = 0;
        for (int i = 0; i < n; i++)
        {
            double a = from + i * h, b = a + h;
            // 段内取左极限 (跳变处), 与积分器一致
            sum += (f(a) + f(Math.BitDecrement(b))) / 2 * h;
        }
        return sum / 1000;
    }

    private static (AnimatedProperty<double> Speed, FakeBinding Binding) ExpressionSpeed()
    {
        var speed = new AnimatedProperty<double>(1);
        speed.Add(new Keyframe<double>(TimeRef.Ms(500), 1, new PresetEasing(EasingPreset.SineInOut))
            { InValue = 0.5, InValueExpression = "before", ValueExpression = "wave" });
        speed.Add(Kf(1500, 3.0, Easing.Hold));
        speed.Add(Kf(2200, 2.0, new PresetEasing(EasingPreset.QuadOut)));
        speed.Add(new Keyframe<double>(TimeRef.Ms(3000), -1) { InValue = 4, InValueExpression = "rise", ValueExpression = "tail" });
        var b = new FakeBinding();
        b.Functions["before"] = (ms, v) => (double)v + ms / 1000;
        b.Functions["wave"] = (ms, v) => (double)v + Math.Sin(ms / 200);
        b.Functions["rise"] = (ms, v) => (double)v + ms / 500;
        b.Functions["tail"] = (ms, v) => (double)v * Math.Cos(ms / 300);
        speed.KeyframeExpressionBinding = b;
        return (speed, b);
    }

    [TestMethod]
    public void SpeedIntegral_ExpressionSegments_MatchDenseSampling()
    {
        var time = Time();
        var (speed, _) = ExpressionSpeed();
        var s = new SpeedIntegrator(speed);
        double f0 = s.Integral(-300, time);
        foreach (double ms in new[] { 0.0, 250, 500, 777, 1500, 1800, 2200, 2600, 2999, 3000, 3400, 4200 })
        {
            double expected = Dense(t => speed.Evaluate(t, time), -300, ms);
            Assert.AreEqual(expected, s.Integral(ms, time) - f0, 2e-4, $"t={ms}");
        }
        // 查询顺序无关 (前缀和按需推进)
        var fresh = new SpeedIntegrator(speed);
        Assert.AreEqual(s.Integral(4200, time) - s.Integral(100, time), fresh.Distance(100, 4200, time), 1e-9);
    }

    [TestMethod]
    public void SpeedIntegral_ConstantSegmentsStayClosedForm_AndCacheFollowsGeneration()
    {
        var time = Time();
        var (speed, b) = ExpressionSpeed();
        var s = new SpeedIntegrator(speed);
        // [1500, 2200] 两端都是常量 (定格 3): 解析解
        Assert.AreEqual(3 * 0.7, s.Distance(1500, 2200, time), 1e-12);
        double before = s.Distance(0, 4000, time);

        // 表达式结果变了 (引擎重新挂接后 Generation 递增): 积分表重建
        b.Functions["tail"] = (ms, v) => 10.0;
        b.Generation++;
        double after = s.Distance(0, 4000, time);
        Assert.AreNotEqual(before, after, 1e-6);
        Assert.AreEqual(Dense(t => speed.Evaluate(t, time), 0, 4000), after, 2e-4);
    }

    [TestMethod]
    public void SpeedIntegral_WithoutBinding_IsClosedFormOfConstants()
    {
        var time = Time();
        var (speed, _) = ExpressionSpeed();
        speed.KeyframeExpressionBinding = null;
        var s = new SpeedIntegrator(speed);
        Assert.AreEqual(Dense(t => speed.Evaluate(t, time), 0, 3500), s.Distance(0, 3500, time), 1e-5);
    }

    // ================= 文件 =================

    private static Chart ChartWithExpressions()
    {
        var chart = new Chart(120);
        var line = new JudgeLine { Name = "L" };
        line.Properties.Rotation.SetAll([
            Kf(0, 0.0, expr: "value * Math.sin(sec)"),
            new Keyframe<double>(TimeRef.Beat(2), 90) { InValue = 45, InValueExpression = "value * 2" },
            Kf(3000, 10.0),
        ]);
        line.Properties.Position.Add(Kf(500, new Vec2(1, 2), expr: "vec(value.x, beat)"));
        chart.AddLine(line);
        return chart;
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

    private static Chart LoadChartJson(string json)
    {
        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        using (var w = new StreamWriter(zip.CreateEntry("chart.json").Open()))
            w.Write(json);
        ms.Position = 0;
        return AxpFile.Load(ms).Chart;
    }

    [TestMethod]
    public void Axp_RoundTrip_KeepsExpressions_FieldsOmittedWhenNull()
    {
        var chart = ChartWithExpressions();
        string json = ChartJson(chart);
        StringAssert.Contains(json, "\"expr\":\"value * Math.sin(sec)\"");
        StringAssert.Contains(json, "\"inExpr\":\"value * 2\"");
        Assert.AreEqual(2, json.Split("\"expr\"").Length - 1, "只有带表达式的值槽写出 expr");
        Assert.AreEqual(1, json.Split("\"inExpr\"").Length - 1);

        var loaded = LoadChartJson(json);
        var rot = loaded.Lines[0].Properties.Rotation.Keyframes;
        Assert.AreEqual("value * Math.sin(sec)", rot[0].ValueExpression);
        Assert.IsNull(rot[1].ValueExpression);
        Assert.AreEqual("value * 2", rot[1].InValueExpression);
        Assert.AreEqual(45.0, rot[1].InValue);
        Assert.IsNull(rot[2].ValueExpression);
        Assert.AreEqual("vec(value.x, beat)", loaded.Lines[0].Properties.Position.Keyframes[0].ValueExpression);
        // 深拷贝也带着
        Assert.AreEqual("value * 2", AxpFile.CloneChart(chart).Lines[0].Properties.Rotation.Keyframes[1].InValueExpression);
    }

    [TestMethod]
    public void Axp_OldVersions_LoadWithoutExpressions_DiscreteExpressionsDropped()
    {
        var chart = ChartWithExpressions();
        foreach (var k in chart.Lines[0].Properties.Rotation.Keyframes.ToList())
            chart.Lines[0].Properties.Rotation.Replace(k, k with { ValueExpression = null, InValueExpression = null });
        chart.Lines[0].Properties.Position.Clear();
        var note = new Note(NoteKind.Tap, TimeRef.Beat(1));
        note.Properties.Kind.Add(new Keyframe<NoteKind>(TimeRef.Beat(0), NoteKind.Drag, Easing.Hold));
        chart.Lines[0].AddNote(note);
        string json = ChartJson(chart);
        Assert.DoesNotContain("\"expr\"", json);
        Assert.DoesNotContain("\"inExpr\"", json);
        foreach (int version in new[] { 2, 3 })
        {
            var old = LoadChartJson(json.Replace($"\"formatVersion\":{AxpFile.CurrentFormatVersion}", $"\"formatVersion\":{version}"));
            Assert.IsFalse(old.Lines[0].Properties.Rotation.HasKeyframeExpressions, $"v{version}");
            Assert.HasCount(3, old.Lines[0].Properties.Rotation.Keyframes);
        }
        // 离散类型的关键帧不带表达式 (手改的文件里有也丢掉)
        string withDiscreteExpr = json.Replace("\"v\":\"Drag\"", "\"v\":\"Drag\",\"expr\":\"'tap'\"");
        Assert.AreNotEqual(json, withDiscreteExpr);
        var loaded = LoadChartJson(withDiscreteExpr);
        Assert.IsNull(((IKeyframe)loaded.Lines[0].Notes[0].Properties.Kind.Keyframes[0]).ValueExpression);
    }

    // ================= 剪贴板 =================

    [TestMethod]
    public void Clipboard_KeyframeExpressionsRoundTrip()
    {
        var chart = ChartWithExpressions();
        var line = chart.Lines[0];
        var rot = line.Properties.Rotation;
        var sources = rot.Keyframes.Select(k => new KeyframeSource(KeyframeOwnerKind.Line, line.Id, null, "rotation", rot, k));
        var text = ClipboardPayload.FromKeyframes(chart, sources).Serialize();
        StringAssert.Contains(text, "\"inExpr\":\"value * 2\"");
        var track = ClipboardPayload.TryParse(text)!.GetKeyframeTracks().Single();
        Assert.AreEqual("value * Math.sin(sec)", track.Keyframes[0].ValueExpression);
        Assert.IsNull(track.Keyframes[0].InValueExpression);
        Assert.AreEqual("value * 2", track.Keyframes[1].InValueExpression);
        Assert.IsNull(track.Keyframes[1].ValueExpression);
        Assert.IsNull(track.Keyframes[2].ValueExpression);
    }

    // ================= 撤销 =================

    [TestMethod]
    public void KeyframesCommand_UndoRestoresExpression()
    {
        var p = new AnimatedProperty<double>();
        var k = Kf(0, 1.0);
        p.Add(k);
        var withExpr = ((IKeyframe)k).WithExpression(false, "value + 1");
        var cmd = new KeyframesCommand("添加关键帧表达式", [new KeyframeChange(p, k, withExpr)]);
        cmd.Execute();
        Assert.AreEqual("value + 1", p.Keyframes[0].ValueExpression);
        Assert.IsTrue(p.HasKeyframeExpressions);
        cmd.Undo();
        Assert.IsNull(p.Keyframes[0].ValueExpression);
        Assert.IsFalse(p.HasKeyframeExpressions);
    }

    // ================= 导出 =================

    /// <summary>旋转: 0 →(线性) 1000 ms 的表达式关键帧 (值 + 20·sin) →(QuadIn) 2000 ms 的 50 →(线性) 3000 ms 的 0。</summary>
    private static (Project Project, JudgeLine Line) ExportProject()
    {
        var project = new Project { Chart = new Chart(120) { Duration = TimeRef.Ms(5000) } };
        var line = new JudgeLine { Name = "L" };
        line.Properties.Rotation.SetAll([
            Kf(0, 0.0),
            Kf(1000, 100.0, new PresetEasing(EasingPreset.QuadIn), "wobble"),
            Kf(2000, 50.0),
            Kf(3000, 0.0),
        ]);
        var b = new FakeBinding();
        b.Functions["wobble"] = (ms, v) => (double)v + 20 * Math.Sin(ms / 150);
        line.Properties.Rotation.KeyframeExpressionBinding = b;
        project.Chart.AddLine(line);
        return (project, line);
    }

    [TestMethod]
    public void Rpe_ExpressionSegmentsBaked_ConstantSegmentsExact()
    {
        var (project, line) = ExportProject();
        var warnings = new RpeWarnings();
        var rpe = RpeChartExporter.ToRpe(project, warnings);
        Assert.IsTrue(warnings.Messages.Any(m => m.Contains("关键帧表达式")), string.Join("\n", warnings.Messages));
        var back = RpeChartImporter.Import(rpe).Project.Chart;
        var rot = back.Lines[0].Properties.Rotation;
        for (double ms = 0; ms <= 4000; ms += 13.7)
            Assert.AreEqual(line.Properties.Rotation.Evaluate(ms, project.Chart.Rulers), rot.Evaluate(ms, back.Rulers), 0.1, $"t={ms}");
        // 两端都是常量的最后一段照常是一个线性事件 (2000 → 3000)
        var (kfs, times) = rot.Resolve(back.Rulers);
        Assert.AreEqual(0, times.Count(t => t > 2000 + 1e-6 && t < 3000 - 1e-6), "常量段不应被采样");
        Assert.IsGreaterThan(3, times.Count(t => t > 1000 + 1e-6 && t < 2000 - 1e-6), "表达式段采样成多段");
    }

    [TestMethod]
    public void Official_ExpressionSegmentsMatchEvaluator()
    {
        var (project, line) = ExportProject();
        var chart = project.Chart;
        var r = OfficialChartExporter.Export(chart, new OfficialExportOptions { BpmMultiplier = 1 });
        var off = new OfficialLineEvaluator(r.Chart.JudgeLineList[0]);
        const double msPerT = 1875.0 / 120;
        for (double ms = 0; ms < 4000; ms += 9.1)
            Assert.AreEqual(line.Properties.Rotation.Evaluate(ms, chart.Rulers), off.Rotation(ms / msPerT), 0.15, $"t={ms}");
    }
}
