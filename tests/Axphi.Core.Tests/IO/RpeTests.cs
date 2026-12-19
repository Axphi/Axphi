using System.IO.Compression;
using System.Numerics;
using System.Text;
using Axphi.Core.Animation;
using Axphi.Core.IO.Rpe;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Scene;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests.IO;

[TestClass]
public sealed class RpeTests
{
    private static string Resource(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "IO", "Rpe", name));

    // ---------------- 构造小谱面 ----------------

    private static string Ev(double s, double e, double a, double b, int type = 1, double l = 0, double r = 1, double[]? bezier = null) =>
        $$"""{"startTime":[{{T(s)}}],"endTime":[{{T(e)}}],"start":{{N(a)}},"end":{{N(b)}},"easingType":{{type}},"easingLeft":{{N(l)}},"easingRight":{{N(r)}},"bezier":{{(bezier is null ? 0 : 1)}},"bezierPoints":[{{string.Join(",", (bezier ?? [0, 0, 0, 0]).Select(N))}}],"linkgroup":0}""";

    private static string T(double beat)
    {
        var t = RpeTime.FromBeats(beat);
        return $"{t.Bar},{t.Numerator},{t.Denominator}";
    }

    private static string N(double v) => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

    private static string Layer(string? x = null, string? y = null, string? rot = null, string? alpha = null, string? speed = null) =>
        "{" + string.Join(",", new[] { ("moveXEvents", x), ("moveYEvents", y), ("rotateEvents", rot), ("alphaEvents", alpha), ("speedEvents", speed) }
            .Where(p => p.Item2 is not null).Select(p => $"\"{p.Item1}\":[{p.Item2}]")) + "}";

    private static string LineJson(string layers, string notes = "", int father = -1, bool rotateWithFather = false, int group = 0) =>
        $$"""{"Name":"L","Group":{{group}},"father":{{father}},"rotateWithFather":{{(rotateWithFather ? "true" : "false")}},"isCover":1,"Texture":"line.png","eventLayers":[{{layers}}],"notes":[{{notes}}]}""";

    private static string ChartJson(string lines, string bpm = """{"bpm":120,"startTime":[0,0,1]}""", string groups = "\"Default\"", int version = 160) =>
        $$"""{"BPMList":[{{bpm}}],"META":{"RPEVersion":{{version}},"name":"T","offset":0,"song":"","background":"","charter":"","composer":"","illustration":"","level":"0","id":"1"},"judgeLineGroup":[{{groups}}],"judgeLineList":[{{lines}}]}""";

    private static string NoteJson(double beat, int type = 1, double x = 0, double? end = null, int above = 1, double speed = 1, int fake = 0, double yOffset = 0) =>
        $$"""{"type":{{type}},"startTime":[{{T(beat)}}],"endTime":[{{T(end ?? beat)}}],"positionX":{{N(x)}},"above":{{above}},"isFake":{{fake}},"speed":{{N(speed)}},"size":1,"alpha":255,"yOffset":{{N(yOffset)}},"visibleTime":999999}""";

    private static Chart ImportChart(string json) => RpeChartImporter.Import(json).Project.Chart;

    private static double Ms(Chart c, double beat) => c.Tempo.BeatToMs(beat);

    private static double Angle(LineVisual l) => Math.Atan2(l.World.M12, l.World.M11) * 180 / Math.PI;

    private static void AssertAngle(double expected, double actual, double tol, string message)
    {
        double d = ((expected - actual) % 360 + 540) % 360 - 180;
        Assert.IsLessThanOrEqualTo(tol, Math.Abs(d), $"{message}: expected {expected}, actual {actual}");
    }

    // ---------------- 单位 ----------------

    [TestMethod]
    public void Units_PositionRotationAlphaSpeed()
    {
        var chart = ImportChart(ChartJson(LineJson(Layer(
            x: Ev(0, 1, 675, 675), y: Ev(0, 1, 450, 450), rot: Ev(0, 1, 90, 90), alpha: Ev(0, 1, 255, 255), speed: Ev(0, 1, 10, 10)))));
        var p = chart.Lines[0].Properties;
        Assert.AreEqual(8, p.Position.InitialValue.X, 1e-12);
        Assert.AreEqual(4.5, p.Position.InitialValue.Y, 1e-12);
        Assert.AreEqual(-90, p.Rotation.InitialValue, 1e-12, "RPE 顺时针为正, Axphi 逆时针为正");
        Assert.AreEqual(1, p.Opacity.InitialValue, 1e-12);
        // 速度 10 = 每秒 1200 RPE 像素 = 12 世界单位
        Assert.AreEqual(12, p.Speed.InitialValue * SceneMetrics.FlowPerSecond, 1e-9);
        Assert.AreEqual(SpeedMode.Integral, chart.Lines[0].SpeedMode);
        Assert.IsFalse(p.Position.IsAnimated);
    }

    [TestMethod]
    public void Times_AreBeatsOnB0_AndBpmListBecomesTempo()
    {
        var chart = ImportChart(ChartJson(
            LineJson(Layer(x: Ev(1.5, 6.25, 0, 100))),
            bpm: """{"bpm":100,"startTime":[0,0,1]},{"bpm":200,"startTime":[4,0,1]},{"bpm":150,"startTime":[8,1,2]}"""));
        Assert.AreEqual(100, chart.Tempo.InitialBpm);
        CollectionAssert.AreEqual(new[] { 4.0, 8.5 }, chart.Tempo.Keyframes.Select(k => k.Time.Local).ToArray());
        Assert.IsTrue(chart.Tempo.Keyframes.All(k => k.Time.Ruler == RulerId.Beat));
        CollectionAssert.AreEqual(new[] { 200.0, 150.0 }, chart.Tempo.Keyframes.Select(k => k.Bpm).ToArray());
        var kfs = chart.Lines[0].Properties.Position.Keyframes;
        CollectionAssert.AreEqual(new[] { TimeRef.Beat(1.5), TimeRef.Beat(4), TimeRef.Beat(6.25) }, kfs.Select(k => k.Time).ToArray(), "第 4 拍处拆开，保留按秒的运动");
    }

    [TestMethod]
    public void RpeTime_FromBeats()
    {
        Assert.AreEqual(new RpeTime(3, 1, 4), RpeTime.FromBeats(3.25));
        Assert.AreEqual(new RpeTime(0, 1, 3), RpeTime.FromBeats(1.0 / 3));
        Assert.AreEqual(new RpeTime(-2, 1, 2), RpeTime.FromBeats(-1.5));
        Assert.AreEqual(new RpeTime(5, 0, 1), RpeTime.FromBeats(4.9999999999));
        var t = RpeTime.FromBeats(Math.PI);
        Assert.AreEqual(Math.PI, t.Beats, 1e-9);
    }

    // ---------------- 缓动 ----------------

    [TestMethod]
    public void EasingTable_MatchesRpeOrder()
    {
        var expected = new Dictionary<int, EasingPreset>
        {
            [2] = EasingPreset.SineOut, [3] = EasingPreset.SineIn, [4] = EasingPreset.QuadOut, [5] = EasingPreset.QuadIn,
            [6] = EasingPreset.SineInOut, [7] = EasingPreset.QuadInOut, [8] = EasingPreset.CubicOut, [9] = EasingPreset.CubicIn,
            [10] = EasingPreset.QuartOut, [11] = EasingPreset.QuartIn, [12] = EasingPreset.CubicInOut, [13] = EasingPreset.QuartInOut,
            [14] = EasingPreset.QuintOut, [15] = EasingPreset.QuintIn, [16] = EasingPreset.ExpoOut, [17] = EasingPreset.ExpoIn,
            [18] = EasingPreset.CircOut, [19] = EasingPreset.CircIn, [20] = EasingPreset.BackOut, [21] = EasingPreset.BackIn,
            [22] = EasingPreset.CircInOut, [23] = EasingPreset.BackInOut, [24] = EasingPreset.ElasticOut, [25] = EasingPreset.ElasticIn,
            [26] = EasingPreset.BounceOut, [27] = EasingPreset.BounceIn, [28] = EasingPreset.BounceInOut, [29] = EasingPreset.ElasticInOut,
        };
        foreach (var (type, preset) in expected)
        {
            Assert.AreEqual(preset, RpeEasings.ToPreset(type), $"type {type}");
            Assert.AreEqual(type, RpeEasings.ToEasingType(preset));
            Assert.AreEqual(new PresetEasing(preset), RpeEasings.FromRpe(type, 0, 1));
        }
        Assert.IsNull(RpeEasings.ToPreset(0));
        Assert.IsNull(RpeEasings.ToPreset(1));
        Assert.IsNull(RpeEasings.ToPreset(30));
        Assert.AreEqual(Easing.Linear, RpeEasings.FromRpe(1, 0, 1));
        Assert.AreEqual(Easing.Linear, RpeEasings.FromRpe(99, 0, 1));
        Assert.IsNull(RpeEasings.ToEasingType(EasingPreset.QuintInOut));
        Assert.IsNull(RpeEasings.ToEasingType(EasingPreset.ExpoInOut));
    }

    [TestMethod]
    public void ClampedExpression_MatchesPennerCurves_AndRoundTrips()
    {
        foreach (var preset in Enum.GetValues<EasingPreset>())
        {
            var f = PennerEasings.Get(preset);
            // 完整区间的表达式与预设逐点一致 (验证公式模板)
            var full = new MathEasing(RpeEasings.ClampedExpression(preset, 0, 1));
            Assert.IsTrue(full.IsValid, $"{preset}: {full.Error}");
            for (double t = 0.01; t < 1; t += 0.049)
                Assert.AreEqual(f(t), full.Evaluate(t), 1e-9, $"{preset} at {t}");

            foreach (var (l, r) in new[] { (0.2, 0.7), (0.0, 0.5), (0.35, 1.0) })
            {
                var e = (MathEasing)RpeEasings.Clamped(preset, l, r);
                Assert.IsTrue(e.IsValid, e.Error);
                double f0 = f(Math.Max(l, 1e-300)), f1 = r >= 1 ? 1 : f(r);
                if (l <= 0) f0 = 0;
                if (Math.Abs(f1 - f0) < 1e-9) continue;
                for (double t = 0; t <= 1; t += 0.1)
                {
                    double x = l + (r - l) * t;
                    double fx = x <= 0 ? 0 : x >= 1 ? 1 : f(x);
                    Assert.AreEqual((fx - f0) / (f1 - f0), e.Evaluate(t), 1e-9, $"{preset} [{l},{r}] at {t}");
                }
                Assert.IsTrue(RpeEasings.TryParseClamped(e, out var p2, out double l2, out double r2));
                Assert.AreEqual(preset, p2);
                Assert.AreEqual(l, l2);
                Assert.AreEqual(r, r2);
            }
        }
        Assert.IsFalse(RpeEasings.TryParseClamped(new MathEasing("t*t"), out _, out _, out _));
    }

    [TestMethod]
    public void Import_EventEasings_PresetBezierAndSubRange()
    {
        var chart = ImportChart(ChartJson(LineJson(Layer(
            x: Ev(0, 2, 0, 100, 4) + "," + Ev(2, 4, 100, 0, 1, bezier: [0.1, 0.9, 0.3, 1]) + "," + Ev(4, 6, 0, 50, 9, 0.2, 0.7)))));
        var kfs = chart.Lines[0].Properties.Position.Keyframes;
        Assert.HasCount(4, kfs);
        Assert.AreEqual(new PresetEasing(EasingPreset.QuadOut), kfs[0].Easing);
        Assert.AreEqual(new BezierEasing(0.1, 0.9, 0.3, 1), kfs[1].Easing);
        Assert.IsInstanceOfType<MathEasing>(kfs[2].Easing);
        Assert.IsTrue(RpeEasings.TryParseClamped((MathEasing)kfs[2].Easing, out var preset, out _, out _));
        Assert.AreEqual(EasingPreset.CubicIn, preset);
        Assert.AreEqual(Easing.Hold, kfs[3].Easing);
    }

    [TestMethod]
    public void Import_GapsHoldPreviousValue_AndJumpsAreExact()
    {
        // 0→100 (0~1 拍), 空 1~2 拍 (保持 100), 2 拍时跳到 300, 300→0 (2~3 拍)
        var chart = ImportChart(ChartJson(LineJson(Layer(x: Ev(0, 1, 0, 100) + "," + Ev(2, 3, 300, 0)))));
        var pos = chart.Lines[0].Properties.Position;
        double k = RpeUnits.XScale;
        Assert.AreEqual(50 * k, pos.Evaluate(Ms(chart, 0.5), chart.Time).X, 1e-9);
        Assert.AreEqual(100 * k, pos.Evaluate(Ms(chart, 1.5), chart.Time).X, 1e-9);
        Assert.AreEqual(100 * k, pos.Evaluate(Ms(chart, 2) - 1e-6, chart.Time).X, 1e-9);
        Assert.AreEqual(300 * k, pos.Evaluate(Ms(chart, 2), chart.Time).X, 1e-9);
        Assert.AreEqual(150 * k, pos.Evaluate(Ms(chart, 2.5), chart.Time).X, 1e-9);
        Assert.AreEqual(0, pos.Evaluate(Ms(chart, 9), chart.Time).X, 1e-9);
        Assert.AreEqual(0, pos.Evaluate(-500, chart.Time).X, 1e-9);
    }

    // ---------------- 事件层求和 ----------------

    [TestMethod]
    public void MultiLayer_OneVaryingLayer_IsExactWithSameEasing()
    {
        // 第二层是常量 50: 结果 = 第一层 + 50, 缓动不变, 不需要采样
        var chart = ImportChart(ChartJson(LineJson(
            Layer(x: Ev(0, 4, 0, 100, 8)) + "," + Layer(x: Ev(0, 1, 50, 50)))));
        var kfs = chart.Lines[0].Properties.Position.Keyframes;
        Assert.HasCount(2, kfs);
        Assert.AreEqual(50 * RpeUnits.XScale, kfs[0].Value.X, 1e-12);
        Assert.AreEqual(150 * RpeUnits.XScale, kfs[1].Value.X, 1e-12);
        Assert.AreEqual(new PresetEasing(EasingPreset.CubicOut), kfs[0].Easing);
    }

    [TestMethod]
    public void MultiLayer_SplitsLayerEasingExactly_AndBakesOverlaps()
    {
        // 层 1: 0→120 (0~4 拍, QuadOut); 层 2: 0→30 (2~3 拍, 线性) → 2~3 拍重叠需采样, 其余区间精确
        var chart = ImportChart(ChartJson(LineJson(
            Layer(x: Ev(0, 4, 0, 120, 4)) + "," + Layer(x: Ev(2, 3, 0, 30)))));
        var pos = chart.Lines[0].Properties.Position;
        double F(double beat)
        {
            double a = Math.Clamp(beat / 4, 0, 1);
            double l1 = 120 * (1 - (1 - a) * (1 - a));
            double l2 = beat < 2 ? 0 : beat >= 3 ? 30 : 30 * (beat - 2);
            return (l1 + l2) * RpeUnits.XScale;
        }
        for (double b = 0; b <= 5; b += 0.01)
            Assert.AreEqual(F(b), pos.Evaluate(Ms(chart, b), chart.Time).X, 0.0031, $"beat {b}");
        // 0~2 拍是 QuadOut 的前半段 → 截取表达式
        var first = pos.Keyframes[0];
        Assert.IsInstanceOfType<MathEasing>(first.Easing);
    }

    [TestMethod]
    public void MultiLayer_SpeedSumIsLinear()
    {
        var chart = ImportChart(ChartJson(LineJson(
            Layer(speed: Ev(0, 4, 9, 9)) + "," + Layer(speed: Ev(1, 3, 0, 9)))));
        var speed = chart.Lines[0].Properties.Speed;
        Assert.AreEqual(9 * RpeUnits.SpeedScale, speed.Evaluate(Ms(chart, 0.5), chart.Time), 1e-12);
        Assert.AreEqual(13.5 * RpeUnits.SpeedScale, speed.Evaluate(Ms(chart, 2), chart.Time), 1e-12);
        Assert.AreEqual(18 * RpeUnits.SpeedScale, speed.Evaluate(Ms(chart, 3.5), chart.Time), 1e-12);
        Assert.IsTrue(speed.Keyframes.All(k => k.Easing is LinearEasing or HoldEasing));
    }

    [TestMethod]
    public void LegacySpeedEvents_IgnoreEasing_ModernUseIt()
    {
        string line = LineJson(Layer(speed: Ev(0, 4, 0, 9, 9)));
        var legacy = ImportChart(ChartJson(line, version: 160)).Lines[0].Properties.Speed;
        var modern = ImportChart(ChartJson(line, version: 170)).Lines[0].Properties.Speed;
        Assert.AreEqual(Easing.Linear, legacy.Keyframes[0].Easing);
        Assert.AreEqual(new PresetEasing(EasingPreset.CubicIn), modern.Keyframes[0].Easing);
    }

    // ---------------- father ----------------

    [TestMethod]
    public void Father_PositionFollowsParentRotation_ChildRotationNotInherited()
    {
        string parent = LineJson(Layer(x: Ev(0, 1, 100, 100), rot: Ev(0, 4, 0, 90)));
        string child = LineJson(Layer(x: Ev(0, 1, 200, 200), rot: Ev(0, 1, 10, 10)), father: 0);
        var chart = ImportChart(ChartJson(parent + "," + child));
        Assert.AreEqual(chart.Lines[0].Id, chart.Lines[1].ParentId);
        var eval = new SceneEvaluator(chart);
        var f = eval.Evaluate(Ms(chart, 2)); // 父线顺时针转了 45°
        // 子线位置 = 父线位置 + R(-45°)·(200, 0)
        double a = -45 * Math.PI / 180, k = RpeUnits.XScale;
        Assert.AreEqual((100 + 200 * Math.Cos(a)) * k, f.Lines[1].World.M31, 1e-4);
        Assert.AreEqual(200 * Math.Sin(a) * k, f.Lines[1].World.M32, 1e-4);
        // 角度只有子线自己的 10° (顺时针)
        AssertAngle(-10, Angle(f.Lines[1]), 1e-3, "child angle");
    }

    [TestMethod]
    public void Father_RotateWithFather_InheritsRotation()
    {
        string parent = LineJson(Layer(rot: Ev(0, 4, 0, 90)));
        string child = LineJson(Layer(rot: Ev(0, 1, 10, 10)), father: 0, rotateWithFather: true);
        var chart = ImportChart(ChartJson(parent + "," + child));
        var f = new SceneEvaluator(chart).Evaluate(Ms(chart, 2));
        AssertAngle(-55, Angle(f.Lines[1]), 1e-3, "child angle");
        Assert.AreEqual(-10, chart.Lines[1].Properties.Rotation.InitialValue, 1e-12);
    }

    [TestMethod]
    public void LineGroups_BecomeFolders()
    {
        var chart = ImportChart(ChartJson(LineJson(Layer()) + "," + LineJson(Layer(), group: 1) + "," + LineJson(Layer(), group: 1),
            groups: "\"Default\",\"Side\""));
        var folders = chart.Layout.Children.OfType<LineGroup>().ToList();
        CollectionAssert.AreEqual(new[] { "Default", "Side" }, folders.Select(g => g.Name).ToArray());
        Assert.HasCount(2, folders[1].Children);

        var single = ImportChart(ChartJson(LineJson(Layer()) + "," + LineJson(Layer())));
        Assert.IsFalse(single.Layout.Children.OfType<LineGroup>().Any());
    }

    // ---------------- note ----------------

    [TestMethod]
    public void Notes_TypesSidesFakeHold()
    {
        string notes = string.Join(",",
            NoteJson(1, 1, x: 675),
            NoteJson(2, 2, end: 3.5),
            NoteJson(3, 3, above: 2, speed: 1.5),
            NoteJson(4, 4, fake: 1, yOffset: 30));
        var line = ImportChart(ChartJson(LineJson(Layer(speed: Ev(0, 1, 10, 10)), notes))).Lines[0];
        var n = line.Notes;
        CollectionAssert.AreEqual(new[] { NoteKind.Tap, NoteKind.Hold, NoteKind.Flick, NoteKind.Drag },
            n.Select(x => x.Properties.Kind.InitialValue).ToArray(), "1 Tap, 2 Hold, 3 Flick, 4 Drag");
        Assert.AreEqual(TimeRef.Beat(1), n[0].HitTime);
        Assert.AreEqual(8, n[0].Properties.Position.InitialValue.X, 1e-12);
        Assert.AreEqual(TimeRef.Beat(3.5), n[1].HoldEnd);
        Assert.AreEqual(-1.5, n[2].Properties.Speed.InitialValue, "above = 2 → 负速度 (从线下方来)");
        Assert.IsTrue(n[3].Properties.IsFake.InitialValue);
        Assert.IsFalse(n[0].Properties.IsFake.InitialValue);
        Assert.AreEqual(0.3, n[3].Properties.Position.InitialValue.Y, 1e-12);
    }

    // ---------------- 与独立求值比较 ----------------

    private static (int Lines, int Notes, double MaxPos, double MaxAngle, double MaxNote) CompareWithReference(string json, double toBeat)
    {
        var project = RpeChartImporter.Import(json).Project;
        var chart = project.Chart;
        var reference = new RpeReference(json);
        var eval = new SceneEvaluator(chart);
        double maxPos = 0, maxAngle = 0, maxNote = 0;
        int noteSamples = 0;
        double endMs = Ms(chart, toBeat);
        for (double ms = 0; ms <= endMs; ms += 23.7)
        {
            var f = eval.Evaluate(ms);
            double sec = ms / 1000;
            for (int i = 0; i < reference.LineCount; i++)
            {
                var (x, y) = reference.WorldPosition(i, sec);
                double dp = Math.Max(Math.Abs(x - f.Lines[i].World.M31), Math.Abs(y - f.Lines[i].World.M32));
                maxPos = Math.Max(maxPos, dp);
                Assert.IsLessThan(0.01, dp, $"line {i} position at {ms}ms: ref ({x},{y}) vs ({f.Lines[i].World.M31},{f.Lines[i].World.M32})");

                double expected = -reference.WorldRotationRpe(i, sec);
                double d = Math.Abs(((expected - Angle(f.Lines[i])) % 360 + 540) % 360 - 180);
                maxAngle = Math.Max(maxAngle, d);
                Assert.IsLessThan(0.1, d, $"line {i} angle at {ms}ms");
                Assert.AreEqual(reference.Opacity(i, sec), f.Lines[i].Opacity, 0.005, $"line {i} opacity at {ms}ms");

                var notes = reference.Notes(i);
                for (int j = 0; j < notes.Count; j++)
                {
                    if (reference.NoteHitSec(i, j) <= sec + 1e-6) continue;
                    var (nx, ny) = reference.NoteWorld(i, j, sec);
                    if (Math.Abs(nx) > 20 || Math.Abs(ny) > 12) continue; // 画面外被剔除
                    var visual = f.Notes.Where(v => v.LineIndex == i && v.NoteIndex == j).ToList();
                    Assert.HasCount(1, visual, $"note {i}/{j} at {ms}ms");
                    var w = Vector2.Transform(Vector2.Zero, f.NoteWorld(visual[0]));
                    double dn = Math.Max(Math.Abs(nx - w.X), Math.Abs(ny - w.Y));
                    maxNote = Math.Max(maxNote, dn);
                    Assert.IsLessThan(0.02, dn, $"note {i}/{j} at {ms}ms: ref ({nx},{ny}) vs ({w.X},{w.Y})");
                    noteSamples++;
                }
            }
        }
        return (reference.LineCount, noteSamples, maxPos, maxAngle, maxNote);
    }

    [TestMethod]
    public void Sample_SceneMatchesIndependentRpeEvaluation()
    {
        var r = CompareWithReference(Resource("rpe_sample.json"), 13);
        Assert.AreEqual(3, r.Lines);
        Assert.IsGreaterThan(100, r.Notes);
        Console.WriteLine($"sample: maxPos {r.MaxPos:E2}, maxAngle {r.MaxAngle:E2}, maxNote {r.MaxNote:E2}, note samples {r.Notes}");
    }

    [TestMethod]
    public void RealChart_SceneMatchesIndependentRpeEvaluation()
    {
        var r = CompareWithReference(Resource("rpe_real_a.json"), 12);
        Assert.IsGreaterThan(10, r.Notes);
        Console.WriteLine($"real: maxPos {r.MaxPos:E2}, maxAngle {r.MaxAngle:E2}, maxNote {r.MaxNote:E2}, note samples {r.Notes}");
    }

    [TestMethod]
    public void Sample_MetaAndWarnings()
    {
        var result = RpeChartImporter.Import(Resource("rpe_sample.json"));
        var info = result.Project.Chart.Info;
        Assert.AreEqual("Sample", info.SongName);
        Assert.AreEqual(Difficulty.IN, info.Difficulty);
        Assert.AreEqual(12, info.Level);
        Assert.AreEqual("artist", info.Illustrator);
        Assert.AreEqual(-50, result.Project.Metadata.AudioOffsetMs, "Phira: 谱面时间 = 音乐时间 - offset → 音频提前");
        Assert.IsGreaterThanOrEqualTo(Ms(result.Project.Chart, 12), result.Project.Chart.Time.ToMs(result.Project.Chart.Duration));
    }

    // ---------------- 导出 ----------------

    private static void AssertScenesEqual(Chart a, Chart b, double toMs, double tol)
    {
        var ea = new SceneEvaluator(a);
        var eb = new SceneEvaluator(b);
        for (double ms = 0; ms <= toMs; ms += 19.3)
        {
            var fa = ea.Evaluate(ms);
            var fb = eb.Evaluate(ms);
            Assert.HasCount(fa.Lines.Length, fb.Lines);
            for (int i = 0; i < fa.Lines.Length; i++)
            {
                Assert.AreEqual(fa.Lines[i].World.M31, fb.Lines[i].World.M31, tol, $"line {i} x at {ms}");
                Assert.AreEqual(fa.Lines[i].World.M32, fb.Lines[i].World.M32, tol, $"line {i} y at {ms}");
                AssertAngle(Angle(fa.Lines[i]), Angle(fb.Lines[i]), 0.1, $"line {i} angle at {ms}");
                Assert.AreEqual(fa.Lines[i].Opacity, fb.Lines[i].Opacity, 0.005, $"line {i} opacity at {ms}");
            }
            Assert.HasCount(fa.Notes.Length, fb.Notes, $"notes at {ms}");
            var na = fa.Notes.OrderBy(n => n.LineIndex).ThenBy(n => n.NoteIndex).ToArray();
            var nb = fb.Notes.OrderBy(n => n.LineIndex).ThenBy(n => n.NoteIndex).ToArray();
            for (int i = 0; i < na.Length; i++)
            {
                Assert.AreEqual(na[i].Kind, nb[i].Kind);
                Assert.AreEqual(na[i].Flags, nb[i].Flags);
                var pa = Vector2.Transform(Vector2.Zero, fa.NoteWorld(na[i]));
                var pb = Vector2.Transform(Vector2.Zero, fb.NoteWorld(nb[i]));
                Assert.AreEqual(pa.X, pb.X, tol * 2, $"note x at {ms}");
                Assert.AreEqual(pa.Y, pb.Y, tol * 2, $"note y at {ms}");
            }
        }
    }

    [TestMethod]
    public void RoundTrip_ImportExportImport_IsStable()
    {
        var first = RpeChartImporter.Import(Resource("rpe_sample.json")).Project;
        var exported = RpeChartExporter.Export(first);
        var second = RpeChartImporter.Import(exported.Json).Project;
        AssertScenesEqual(first.Chart, second.Chart, Ms(first.Chart, 13), 0.005);

        // 第二次导出与第一次一致 (事件数、时间、缓动; 数值允许浮点误差)
        var again = RpeChartExporter.Export(second);
        var a = exported.Chart;
        var b = again.Chart;
        Assert.HasCount(a.Lines.Count, b.Lines);
        for (int i = 0; i < a.Lines.Count; i++)
        {
            Assert.AreEqual(a.Lines[i].Father, b.Lines[i].Father);
            Assert.HasCount(a.Lines[i].Notes.Count, b.Lines[i].Notes);
            var la = a.Lines[i].EventLayers[0];
            var lb = b.Lines[i].EventLayers[0];
            foreach (var (xa, xb) in new[] { (la.MoveX, lb.MoveX), (la.MoveY, lb.MoveY), (la.Rotate, lb.Rotate), (la.Alpha, lb.Alpha), (la.Speed, lb.Speed) })
            {
                var ea = xa!;
                var eb = xb!;
                Assert.HasCount(ea.Count, eb, $"line {i} event count");
                for (int k = 0; k < ea.Count; k++)
                {
                    Assert.AreEqual(ea[k].StartTime, eb[k].StartTime);
                    Assert.AreEqual(ea[k].EndTime, eb[k].EndTime);
                    Assert.AreEqual(ea[k].EasingType, eb[k].EasingType);
                    Assert.AreEqual(ea[k].Bezier, eb[k].Bezier);
                    Assert.AreEqual(ea[k].EasingLeft, eb[k].EasingLeft, 1e-9);
                    Assert.AreEqual(ea[k].EasingRight, eb[k].EasingRight, 1e-9);
                    Assert.AreEqual(ea[k].Start, eb[k].Start, 1e-6);
                    Assert.AreEqual(ea[k].End, eb[k].End, 1e-6);
                }
            }
        }
    }

    [TestMethod]
    public void Export_EasingsAndUnits()
    {
        var chart = new Chart(120);
        var line = new JudgeLine { Name = "X" };
        chart.AddLine(line);
        var p = line.Properties;
        p.Position.SetAll([
            new Keyframe<Vec2>(TimeRef.Beat(0), new Vec2(0, 0), new PresetEasing(EasingPreset.CubicOut)),
            new Keyframe<Vec2>(TimeRef.Beat(2), new Vec2(8, 4.5), new BezierEasing(0.2, 0.1, 0.3, 0.9)),
            new Keyframe<Vec2>(TimeRef.Beat(3), new Vec2(0, 0), new PresetEasing(EasingPreset.QuintInOut)),
            new Keyframe<Vec2>(TimeRef.Beat(4), new Vec2(-8, 0)),
        ]);
        p.Rotation.InitialValue = 30;
        p.Opacity.InitialValue = 0.5;
        p.Speed.InitialValue = 1;
        var r = RpeChartExporter.Export(new Project { Chart = chart });
        var layer = r.Chart.Lines[0].EventLayers[0];
        Assert.AreEqual(8, layer.MoveX![0].EasingType, "CubicOut = 8");
        Assert.AreEqual(675, layer.MoveX[0].End, 1e-9);
        Assert.AreEqual(450, layer.MoveY![0].End, 1e-9);
        Assert.IsTrue(layer.MoveX[1].Bezier);
        CollectionAssert.AreEqual(new[] { 0.2, 0.1, 0.3, 0.9 }, layer.MoveX[1].BezierPoints);
        Assert.IsGreaterThan(3, layer.MoveX.Count, "QuintInOut 没有 RPE 编号, 采样成多个线性事件");
        Assert.AreEqual(-30, layer.Rotate![0].Start, 1e-12);
        Assert.AreEqual(127.5, layer.Alpha![0].Start, 1e-12);
        Assert.AreEqual(4.5, layer.Speed![0].Start, 1e-9, "Axphi 速度 1 = RPE 4.5");
        Assert.IsTrue(r.Warnings.Any(w => w.Contains("QuintInOut")));
        // 导回来与原谱面一致
        var back = RpeChartImporter.Import(r.Json).Project.Chart;
        for (double b = 0; b <= 5; b += 0.05)
        {
            var va = p.Position.Evaluate(Ms(chart, b), chart.Time);
            var vb = back.Lines[0].Properties.Position.Evaluate(Ms(back, b), back.Time);
            Assert.AreEqual(va.X, vb.X, 0.003, $"x at beat {b}");
            Assert.AreEqual(va.Y, vb.Y, 0.003, $"y at beat {b}");
        }
    }

    [TestMethod]
    public void Export_FromPreviousEasingDirection_MatchesEvaluation()
    {
        var chart = new Chart(120) { EasingDirection = EasingDirection.FromPrevious };
        var line = new JudgeLine();
        chart.AddLine(line);
        line.Properties.Rotation.SetAll([
            new Keyframe<double>(TimeRef.Beat(0), 0, Easing.Hold),
            new Keyframe<double>(TimeRef.Beat(1), 90, new PresetEasing(EasingPreset.SineIn)),
            new Keyframe<double>(TimeRef.Beat(2), 45, Easing.Hold),
            new Keyframe<double>(TimeRef.Beat(3), 0, Easing.Linear),
        ]);
        var back = RpeChartImporter.Import(RpeChartExporter.Export(new Project { Chart = chart }).Json).Project.Chart;
        for (double b = -0.5; b <= 4; b += 0.05)
            Assert.AreEqual(line.Properties.Rotation.Evaluate(Ms(chart, b), chart.Time),
                back.Lines[0].Properties.Rotation.Evaluate(Ms(back, b), back.Time), 1e-6, $"beat {b}");
    }

    [TestMethod]
    public void Export_ActiveRange_UsesNegativeAlpha_AndParentFlag()
    {
        var chart = new Chart(120);
        var a = new JudgeLine { Start = TimeRef.Beat(2), End = TimeRef.Beat(4) };
        var b = new JudgeLine();
        chart.AddLine(a);
        chart.AddLine(b);
        chart.SetParent(b, a.Id);
        var rpe = RpeChartExporter.Export(new Project { Chart = chart }).Chart;
        var alpha = rpe.Lines[0].EventLayers[0].Alpha!;
        Assert.AreEqual(-255, alpha[0].Start);
        Assert.AreEqual(new RpeTime(2, 0, 1), alpha[1].StartTime);
        Assert.AreEqual(255, alpha[1].Start);
        Assert.AreEqual(-255, alpha[^1].Start);
        Assert.AreEqual(new RpeTime(4, 0, 1), alpha[^1].StartTime);
        Assert.AreEqual(0, rpe.Lines[1].Father);
        Assert.IsTrue(rpe.Lines[1].RotateWithFather);
    }

    [TestMethod]
    public void Export_Notes_AboveBelowFakeHold()
    {
        var chart = new Chart(120);
        var line = new JudgeLine();
        chart.AddLine(line);
        var tap = new Note(NoteKind.Tap, TimeRef.Beat(4));
        tap.Properties.Position.InitialValue = new Vec2(4, 0);
        var below = new Note(NoteKind.Flick, TimeRef.Beat(2));
        below.Properties.Speed.InitialValue = -2;
        var hold = new Note(NoteKind.Hold, TimeRef.Beat(1)) { HoldEnd = TimeRef.Beat(1.75) };
        hold.Properties.IsFake.InitialValue = true;
        var moving = new Note(NoteKind.Drag, TimeRef.Beat(3));
        moving.Properties.Position.SetAll([new Keyframe<Vec2>(TimeRef.Beat(0), Vec2.Zero), new Keyframe<Vec2>(TimeRef.Beat(3), new Vec2(1, 0))]);
        foreach (var n in new[] { tap, below, hold, moving }) line.AddNote(n);

        var r = RpeChartExporter.Export(new Project { Chart = chart });
        var notes = r.Chart.Lines[0].Notes;
        CollectionAssert.AreEqual(new[] { 2, 3, 4, 1 }, notes.Select(n => n.Type).ToArray(), "按时间排序; Hold 2 Flick 3 Drag 4 Tap 1");
        Assert.AreEqual(new RpeTime(1, 3, 4), notes[0].EndTime);
        Assert.IsTrue(notes[0].IsFake);
        Assert.AreEqual(2, notes[1].Above);
        Assert.AreEqual(2, notes[1].Speed);
        Assert.AreEqual(337.5, notes[3].PositionX, 1e-9);
        Assert.AreEqual(675 / 8.0, notes[2].PositionX, 1e-9, "按打击时刻的位置");
        Assert.IsTrue(r.Warnings.Any(w => w.Contains("note 自身")));
        Assert.AreEqual(3, r.Chart.Lines[0].Notes.Count(n => !n.IsFake));
        StringAssert.Contains(r.Json, "\"numOfNotes\": 3");
    }

    // ---------------- 翻转 (合法模式下的缩放 ±1) ----------------

    /// <summary>两份谱面里每个 note 的世界位置一致 (按线、note 下标对应)。</summary>
    private static void AssertNotePositionsEqual(Chart a, Chart b, double toMs, double tol = 0.01)
    {
        var ea = new SceneEvaluator(a);
        var eb = new SceneEvaluator(b);
        int compared = 0;
        for (double ms = 0; ms <= toMs; ms += 23.1)
        {
            var fa = ea.Evaluate(ms);
            var fb = eb.Evaluate(ms);
            var na = fa.Notes.OrderBy(n => n.LineIndex).ThenBy(n => n.NoteIndex).ToArray();
            var nb = fb.Notes.OrderBy(n => n.LineIndex).ThenBy(n => n.NoteIndex).ToArray();
            Assert.HasCount(na.Length, nb, $"notes at {ms}");
            for (int i = 0; i < na.Length; i++)
            {
                var pa = Vector2.Transform(Vector2.Zero, fa.NoteWorld(na[i]));
                var pb = Vector2.Transform(Vector2.Zero, fb.NoteWorld(nb[i]));
                Assert.AreEqual(0, (pa - pb).Length(), tol, $"note {na[i].LineIndex}/{na[i].NoteIndex} at {ms}: {pa} vs {pb}");
                compared++;
            }
        }
        Assert.IsGreaterThan(0, compared);
    }

    [TestMethod]
    public void Export_LegalFlip_BakedIntoNotes_NoScaleEvents()
    {
        var chart = new Chart(120) { Duration = TimeRef.Beat(12) };
        var line = new JudgeLine { SpeedMode = SpeedMode.Integral };
        line.Properties.Position.InitialValue = new Vec2(1, -1);
        line.Properties.Rotation.InitialValue = 20;
        line.Properties.Scale.InitialValue = new Vec2(-1, -1);
        chart.AddLine(line);
        var tap = new Note(NoteKind.Tap, TimeRef.Beat(4));
        tap.Properties.Position.InitialValue = new Vec2(4, 0);
        var below = new Note(NoteKind.Drag, TimeRef.Beat(5));
        below.Properties.Speed.InitialValue = -1;
        below.Properties.Position.InitialValue = new Vec2(-2, 0);
        line.AddNote(tap);
        line.AddNote(below);

        var r = RpeChartExporter.Export(new Project { Chart = chart });
        var l = r.Chart.Lines[0];
        Assert.IsNull(l.ScaleX, "合法模式的翻转不写缩放事件 (RPE 的线缩放不作用于 note)");
        Assert.IsNull(l.ScaleY);
        Assert.AreEqual(-337.5, l.Notes[0].PositionX, 1e-9, "X 翻转: positionX 取反");
        Assert.AreEqual(2, l.Notes[0].Above, "Y 翻转: 换到下方");
        Assert.AreEqual(1, l.Notes[1].Above, "从下方来的换到上方");
        Assert.AreEqual(-20, l.EventLayers[0].Rotate![0].Start, 1e-9, "没有父线: 角度不变");

        var back = RpeChartImporter.Import(r.Json).Project.Chart;
        AssertNotePositionsEqual(chart, back, Ms(chart, 6));
    }

    [TestMethod]
    public void Export_ParentFlip_MirrorsChildPositionAndReversesRotation()
    {
        var chart = new Chart(120) { Duration = TimeRef.Beat(12) };
        var parent = new JudgeLine { SpeedMode = SpeedMode.Integral };
        parent.Properties.Position.InitialValue = new Vec2(-1, 0.5);
        parent.Properties.Rotation.InitialValue = 30;
        parent.Properties.Scale.InitialValue = new Vec2(-1, 1);
        var child = new JudgeLine { SpeedMode = SpeedMode.Integral };
        child.Properties.Position.InitialValue = new Vec2(3, 1);
        child.Properties.Rotation.InitialValue = 10;
        chart.AddLine(parent);
        chart.AddLine(child);
        chart.SetParent(child, parent.Id);
        var tap = new Note(NoteKind.Tap, TimeRef.Beat(4));
        tap.Properties.Position.InitialValue = new Vec2(1, 0);
        child.AddNote(tap);
        var hold = new Note(NoteKind.Hold, TimeRef.Beat(5)) { HoldEnd = TimeRef.Beat(6) };
        hold.Properties.Position.InitialValue = new Vec2(-1.5, 0);
        child.AddNote(hold);

        var r = RpeChartExporter.Export(new Project { Chart = chart });
        var lc = r.Chart.Lines[1];
        Assert.AreEqual(-3 / RpeUnits.XScale, lc.EventLayers[0].MoveX![0].Start, 1e-6, "父线 X 翻转: 子线相对父线的位置镜像");
        Assert.AreEqual(10, lc.EventLayers[0].Rotate![0].Start, 1e-9, "父线镜像: 子线角度取反 (RPE 角度本来就取负)");
        Assert.IsLessThan(0, lc.Notes[0].PositionX, "子线上的 note 跟着父线镜像");

        var back = RpeChartImporter.Import(r.Json).Project.Chart;
        var ea = new SceneEvaluator(chart);
        var eb = new SceneEvaluator(back);
        for (double ms = 0; ms < 3000; ms += 97)
        {
            var wa = ea.LineWorldAt(1, ms);
            var wb = eb.LineWorldAt(1, ms);
            Assert.AreEqual(wa.M31, wb.M31, 0.01, $"x at {ms}");
            Assert.AreEqual(wa.M32, wb.M32, 0.01, $"y at {ms}");
        }
        AssertNotePositionsEqual(chart, back, Ms(chart, 6));
    }

    [TestMethod]
    public void Export_IllegalMode_KeepsScaleEvents()
    {
        var chart = new Chart(120) { IsIllegalMode = true };
        var line = new JudgeLine();
        line.Properties.Scale.InitialValue = new Vec2(-1, 1);
        chart.AddLine(line);
        var tap = new Note(NoteKind.Tap, TimeRef.Beat(4));
        tap.Properties.Position.InitialValue = new Vec2(4, 0);
        line.AddNote(tap);
        var l = RpeChartExporter.Export(new Project { Chart = chart }).Chart.Lines[0];
        Assert.AreEqual(-1, l.ScaleX![0].Start);
        Assert.AreEqual(337.5, l.Notes[0].PositionX, 1e-9, "非法模式照旧写缩放事件, note 不镜像");
    }

    [TestMethod]
    public void Export_TimeVaryingFlip_NoteAtHitTimeState_WarnsWhenVisible()
    {
        var chart = new Chart(120) { Duration = TimeRef.Beat(20) };
        var line = new JudgeLine { SpeedMode = SpeedMode.Integral };
        line.Properties.Scale.SetAll([
            new Keyframe<Vec2>(TimeRef.Beat(0), Vec2.One, Easing.Hold),
            new Keyframe<Vec2>(TimeRef.Beat(4), new Vec2(-1, 1), Easing.Hold),
        ]);
        chart.AddLine(line);
        var before = new Note(NoteKind.Tap, TimeRef.Beat(2));
        before.Properties.Position.InitialValue = new Vec2(1, 0);
        var crossing = new Note(NoteKind.Tap, TimeRef.Beat(4.5)); // 翻转时在画面上
        crossing.Properties.Position.InitialValue = new Vec2(1, 0);
        var far = new Note(NoteKind.Tap, TimeRef.Beat(16)); // 翻转时远在画面外
        far.Properties.Position.InitialValue = new Vec2(1, 0);
        foreach (var n in new[] { before, crossing, far }) line.AddNote(n);

        var r = RpeChartExporter.Export(new Project { Chart = chart });
        var notes = r.Chart.Lines[0].Notes;
        Assert.IsGreaterThan(0, notes[0].PositionX, "翻转前打击: 不镜像");
        Assert.IsLessThan(0, notes[1].PositionX, "按打击时刻的翻转状态");
        Assert.IsLessThan(0, notes[2].PositionX);
        var warn = r.Warnings.Single(w => w.Contains("判定线翻转时画面上有 note"));
        Assert.DoesNotContain("×", warn, "只有一个 note 受影响");
    }

    [TestMethod]
    public void Export_MathEasing_IsBaked()
    {
        var chart = new Chart(120);
        var line = new JudgeLine();
        chart.AddLine(line);
        line.Properties.Opacity.SetAll([
            new Keyframe<double>(TimeRef.Beat(0), 0, new MathEasing("t^3")),
            new Keyframe<double>(TimeRef.Beat(4), 1),
        ]);
        var r = RpeChartExporter.Export(new Project { Chart = chart });
        Assert.IsGreaterThan(4, r.Chart.Lines[0].EventLayers[0].Alpha!.Count);
        var back = RpeChartImporter.Import(r.Json).Project.Chart;
        for (double b = 0; b <= 4; b += 0.1)
            Assert.AreEqual(Math.Pow(b / 4, 3), back.Lines[0].Properties.Opacity.Evaluate(Ms(back, b), back.Time), 0.005);
    }

    [TestMethod]
    public void Export_DomainMathEasing_NotTreatedAsClampedPreset_IsBaked()
    {
        // 表达式文本与截取曲线一模一样, 但带了定义域: 不能当成预设的一段导出
        string expr = RpeEasings.ClampedExpression(EasingPreset.QuadIn, 0.2, 0.7);
        Assert.IsTrue(RpeEasings.TryParseClamped(new MathEasing(expr), out _, out _, out _));
        var withDomain = new MathEasing(expr, 0.25, 0.75);
        Assert.IsTrue(withDomain.IsValid, withDomain.Error);
        Assert.IsFalse(RpeEasings.TryParseClamped(withDomain, out _, out _, out _));
        Assert.IsFalse(RpeEasings.TryParseClamped(new MathEasing("sin(x)", 5, 10), out _, out _, out _));

        var chart = new Chart(120);
        var line = new JudgeLine();
        chart.AddLine(line);
        var sine = new MathEasing("sin(x)", 5, 10);
        line.Properties.Rotation.SetAll([
            new Keyframe<double>(TimeRef.Beat(0), 0, sine),
            new Keyframe<double>(TimeRef.Beat(4), 90),
        ]);
        var r = RpeChartExporter.Export(new Project { Chart = chart });
        Assert.IsGreaterThan(4, r.Chart.Lines[0].EventLayers[0].Rotate!.Count, "烘焙成多段");
        var back = RpeChartImporter.Import(r.Json).Project.Chart;
        for (double b = 0; b <= 4; b += 0.1)
            Assert.AreEqual(90 * sine.Evaluate(b / 4), back.Lines[0].Properties.Rotation.Evaluate(Ms(back, b), back.Time), 0.5, $"beat {b}");
    }

    [TestMethod]
    public void Package_ExportAndImport_CarriesAssets()
    {
        var project = RpeChartImporter.Import(Resource("rpe_sample.json")).Project;
        project.Audio = new ProjectAsset("music.ogg", [1, 2, 3, 4]);
        project.Illustration = new ProjectAsset("cover.png", [9, 8, 7]);
        using var ms = new MemoryStream();
        RpeChartExporter.ExportPackage(project, ms);
        ms.Position = 0;
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: true))
        {
            var names = zip.Entries.Select(e => e.FullName).ToList();
            CollectionAssert.Contains(names, "info.txt");
            CollectionAssert.Contains(names, "music.ogg");
            CollectionAssert.Contains(names, "cover.png");
            Assert.IsTrue(names.Any(n => n.EndsWith(".json")));
            using var reader = new StreamReader(zip.GetEntry("info.txt")!.Open(), Encoding.UTF8);
            StringAssert.Contains(reader.ReadToEnd(), "Song: music.ogg");
        }
        ms.Position = 0;
        var back = RpeChartImporter.ImportPackage(ms).Project;
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3, 4 }, back.Audio!.Data);
        Assert.AreEqual("music.ogg", back.Audio.FileName);
        CollectionAssert.AreEqual(new byte[] { 9, 8, 7 }, back.Illustration!.Data);
        Assert.AreEqual("Sample", back.Chart.Info.SongName);
    }

    [TestMethod]
    public void RealPackage_ImportsChartAndAssets()
    {
        const string path = @"E:\project\phi\a.pez";
        if (!File.Exists(path)) Assert.Inconclusive($"没有 {path}");
        var r = RpeChartImporter.ImportFile(path);
        var chart = r.Project.Chart;
        Assert.HasCount(1, chart.Lines);
        Assert.HasCount(6, chart.Lines[0].Notes);
        Assert.AreEqual(123, chart.Tempo.InitialBpm);
        Assert.IsNotNull(r.Project.Audio);
        Assert.IsNotNull(r.Project.Illustration);
        Assert.AreEqual("a", chart.Info.SongName);
    }

    [TestMethod]
    public void OfficialChart_IsRejectedWithClearMessage()
    {
        var ex = Assert.ThrowsExactly<InvalidDataException>(() => RpeChartImporter.Import("""{"formatVersion":3,"offset":0,"judgeLineList":[]}"""));
        StringAssert.Contains(ex.Message, "官谱");
    }
}
