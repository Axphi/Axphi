using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Axphi.Core.Animation;
using Axphi.Core.IO;
using Axphi.Core.IO.Official;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Scene;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests.IO;

[TestClass]
public sealed class OfficialChartImporterTests
{
    public TestContext TestContext { get; set; } = null!;

    // ================= 构造官谱 =================

    private static string Num(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    private static string Ev(double t0, double t1, double a, double b) =>
        $"{{\"startTime\":{Num(t0)},\"endTime\":{Num(t1)},\"start\":{Num(a)},\"end\":{Num(b)}}}";

    private static string MoveEv(double t0, double t1, double x0, double x1, double y0, double y1) =>
        $"{{\"startTime\":{Num(t0)},\"endTime\":{Num(t1)},\"start\":{Num(x0)},\"end\":{Num(x1)},\"start2\":{Num(y0)},\"end2\":{Num(y1)}}}";

    private static string Line(double bpm, string move = "", string rotate = "", string alpha = "", string speed = "", string above = "", string below = "") =>
        $"{{\"bpm\":{Num(bpm)},\"notesAbove\":[{above}],\"notesBelow\":[{below}],\"speedEvents\":[{speed}]," +
        $"\"judgeLineMoveEvents\":[{move}],\"judgeLineRotateEvents\":[{rotate}],\"judgeLineDisappearEvents\":[{alpha}]}}";

    private static string Chart(double offset, params string[] lines) =>
        $"{{\"formatVersion\":3,\"offset\":{Num(offset)},\"judgeLineList\":[{string.Join(",", lines)}]}}";

    private static string NoteJson(int type, double time, double x, double hold = 0, double speed = 1, double? fp = null) =>
        $"{{\"type\":{type},\"time\":{Num(time)},\"positionX\":{Num(x)},\"holdTime\":{Num(hold)},\"speed\":{Num(speed)}" +
        (fp is { } f ? $",\"floorPosition\":{Num(f)}" : "") + "}";

    /// <summary>把 f(u), u∈[0,1] 按 1 T 烘焙成事件 (同官方谱面)。</summary>
    private static IEnumerable<(double T0, double T1, double V0, double V1)> Bake(double t0, double t1, double v0, double v1, Func<double, double> ease)
    {
        for (double t = t0; t < t1; t++)
        {
            double a = v0 + (v1 - v0) * ease((t - t0) / (t1 - t0));
            double b = v0 + (v1 - v0) * ease((t + 1 - t0) / (t1 - t0));
            yield return (t, t + 1, a, b);
        }
    }

    private static string Scalar(IEnumerable<(double T0, double T1, double V0, double V1)> evs) =>
        string.Join(",", evs.Select(e => Ev(e.T0, e.T1, e.V0, e.V1)));

    private static double CubicOut(double u) => 1 - Math.Pow(1 - u, 3);

    // ================= 换算 =================

    [TestMethod]
    public void UnitConversion_PositionRotationOpacityNotesOffset()
    {
        var json = Chart(0.25, Line(120,
            move: MoveEv(-999999, 1e9, 0.25, 0.25, 0.75, 0.75),
            rotate: Ev(-999999, 1e9, 30, 30),
            alpha: Ev(-999999, 1e9, 0.5, 0.5),
            speed: "{\"startTime\":0,\"endTime\":1e9,\"value\":2}",
            above: NoteJson(1, 64, 2, fp: 2 * 1.0)));
        var (project, report) = OfficialChartImporter.Import(json);
        var chart = project.Chart;
        var line = chart.Lines.Single();
        var p = line.Properties;

        Assert.AreEqual(-250, project.Metadata.AudioOffsetMs, 1e-9);
        Assert.AreEqual(120, chart.Tempo.InitialBpm);
        Assert.AreEqual(SpeedMode.Integral, line.SpeedMode);
        Assert.IsFalse(p.Position.IsAnimated);
        Assert.AreEqual(new Vec2(-4, 2.25), p.Position.InitialValue);
        Assert.AreEqual(30, p.Rotation.InitialValue);
        Assert.AreEqual(0.5, p.Opacity.InitialValue);
        Assert.AreEqual(2, p.Speed.InitialValue);

        var note = line.Notes.Single();
        Assert.AreEqual(TimeRef.Beat(2), note.HitTime); // 64 T = 2 拍, 落在节拍网格上
        Assert.AreEqual(1000, chart.Time.ToMs(note.HitTime), 1e-9);
        Assert.AreEqual(1.8, note.Properties.Position.InitialValue.X, 1e-12);
        Assert.AreEqual(1, note.Properties.Speed.InitialValue);
        Assert.AreEqual(1, report.FloorPositionChecked);
        Assert.AreEqual(0, report.FloorPositionMismatches);

        // 场景: 线在 (-4, 2.25), 逆时针 30°
        var eval = new SceneEvaluator(chart);
        var w = eval.LineWorldAt(0, 500);
        Assert.AreEqual(-4, w.M31, 1e-9);
        Assert.AreEqual(2.25, w.M32, 1e-9);
        Assert.AreEqual(30, Math.Atan2(w.M12, w.M11) * 180 / Math.PI, 1e-9);
    }

    [TestMethod]
    public void NotesBelow_NegativeSpeed_HoldSpeedIsUnit()
    {
        var json = Chart(0, Line(120,
            speed: "{\"startTime\":0,\"endTime\":1e9,\"value\":1.5}",
            below: NoteJson(1, 32, 0, speed: 2) + "," + NoteJson(3, 64, -1, hold: 32, speed: 1.5),
            above: NoteJson(3, 128, 0, hold: 16, speed: 3)));
        var (project, report) = OfficialChartImporter.Import(json);
        var notes = project.Chart.Lines[0].Notes;
        Assert.HasCount(3, notes);
        Assert.AreEqual(-2, notes[0].Properties.Speed.InitialValue);
        Assert.AreEqual(-1, notes[1].Properties.Speed.InitialValue);
        Assert.AreEqual(NoteKind.Hold, notes[1].Properties.Kind.InitialValue);
        Assert.AreEqual(TimeRef.Beat(3), notes[1].HoldEnd);
        Assert.AreEqual(1, notes[2].Properties.Speed.InitialValue);
        // 第三个 Hold 的 speed 3 ≠ 线速 1.5
        Assert.AreEqual(1, report.HoldSpeedMismatches);

        // 下方 note 在线的下方
        var frame = new SceneEvaluator(project.Chart).Evaluate(0);
        var tap = frame.Notes.Single(n => n.NoteIndex == 0);
        Assert.IsLessThan(0f, frame.NoteWorld(tap).M32);
    }

    [TestMethod]
    public void MultiBpmLines_ConvertedExactlyToChartBpm()
    {
        var json = Chart(0,
            Line(120, above: NoteJson(1, 64, 0)),
            Line(120),
            Line(240, rotate: Ev(-999999, 64, 0, 0) + "," + Ev(64, 128, 0, 90) + "," + Ev(128, 1e9, 90, 90), above: NoteJson(1, 64, 0)));
        var (project, report) = OfficialChartImporter.Import(json);
        var chart = project.Chart;
        Assert.AreEqual(120, report.Bpm);
        Assert.AreEqual(120, chart.Tempo.InitialBpm);
        Assert.AreEqual(1000, chart.Time.ToMs(chart.Lines[0].Notes[0].HitTime), 1e-9);
        // 240 BPM 的 64 T = 0.5 秒
        Assert.AreEqual(500, chart.Time.ToMs(chart.Lines[2].Notes[0].HitTime), 1e-9);
        var rot = chart.Lines[2].Properties.Rotation;
        Assert.AreEqual(0, rot.Evaluate(500, chart.Time), 1e-9);
        Assert.AreEqual(45, rot.Evaluate(750, chart.Time), 1e-9);
        Assert.AreEqual(90, rot.Evaluate(1000, chart.Time), 1e-9);
        Assert.IsNotEmpty(report.Warnings);
    }

    [TestMethod]
    public void FormatVersion1_UnpacksMovePositions()
    {
        Assert.AreEqual((0.5, 0.5), OfficialChartImporter.UnpackV1(440_260));
        var json = "{\"formatVersion\":1,\"offset\":0,\"judgeLineList\":[" +
                   Line(120, move: Ev(-999999, 1e9, 440_260, 440_260)) + "]}";
        var (project, _) = OfficialChartImporter.Import(json);
        Assert.AreEqual(Vec2.Zero, project.Chart.Lines[0].Properties.Position.InitialValue);
    }

    // ================= 拟合 =================

    [TestMethod]
    public void Fitting_BakedCubicOut_TwoKeyframesWithCubicOut()
    {
        var evs = new List<(double, double, double, double)> { (-999999, 64, 0, 0) };
        evs.AddRange(Bake(64, 96, 0, 90, CubicOut));
        evs.Add((96, 1e9, 90, 90));
        var (project, report) = OfficialChartImporter.Import(Chart(0, Line(120, rotate: Scalar(evs))));
        var kfs = project.Chart.Lines[0].Properties.Rotation.Keyframes;
        Assert.HasCount(2, kfs);
        Assert.AreEqual(TimeRef.Beat(2), kfs[0].Time);
        Assert.AreEqual(new PresetEasing(EasingPreset.CubicOut), kfs[0].Easing);
        Assert.AreEqual(0, kfs[0].Value);
        Assert.AreEqual(TimeRef.Beat(3), kfs[1].Time);
        Assert.AreEqual(90, kfs[1].Value);
        Assert.AreEqual(1, report.Rotate.Preset);
        Assert.AreEqual(34, report.Rotate.EventsIn);
    }

    // ================= 父子关系 / 合并斜坡 (导入选项) =================

    /// <summary>
    /// 三条线绕屏幕中心 (半径 3) 公转并自转 (切线方向), 转角 QuadInOut 0 → 720°, 按 1 T 烘焙;
    /// 之后保持。第四条线自己动, 不属于这一组。
    /// </summary>
    private static string OrbitChart()
    {
        static double Quad(double u) => u < 0.5 ? 2 * u * u : 1 - 2 * (1 - u) * (1 - u);
        const double T = 512, R = 3;
        var lines = new List<string>();
        for (int k = 0; k < 3; k++)
        {
            double Angle(double t) => 720 * Quad(Math.Clamp(t / T, 0, 1)) + 120 * k;
            double X(double t) => 0.5 + R * Math.Cos(Angle(t) * Math.PI / 180) / SceneMetrics.Width;
            double Y(double t) => 0.5 + R * Math.Sin(Angle(t) * Math.PI / 180) / SceneMetrics.Height;
            var move = new List<string>();
            var rot = new List<string>();
            for (double t = 0; t < T; t++)
            {
                move.Add(MoveEv(t, t + 1, X(t), X(t + 1), Y(t), Y(t + 1)));
                rot.Add(Ev(t, t + 1, Angle(t) + 90, Angle(t + 1) + 90));
            }
            move.Add(MoveEv(T, 1e9, X(T), X(T), Y(T), Y(T)));
            rot.Add(Ev(T, 1e9, Angle(T) + 90, Angle(T) + 90));
            lines.Add(Line(120, string.Join(",", move), string.Join(",", rot)));
        }
        lines.Add(Line(120, MoveEv(0, 256, 0.2, 0.8, 0.3, 0.3) + "," + MoveEv(256, 1e9, 0.8, 0.8, 0.3, 0.3)));
        return Chart(0, [.. lines]);
    }

    [TestMethod]
    public void Import_AnalyzeParents_RotatingGroupGetsNullLine_WorldUnchanged()
    {
        var json = OrbitChart();
        var plain = OfficialChartImporter.Import(json).Project.Chart;
        var raw = OfficialChartImporter.Import(json, new OfficialImportOptions { FitCurves = false }).Project.Chart;
        var (project, report) = OfficialChartImporter.Import(json, new OfficialImportOptions { AnalyzeParents = true });
        var chart = project.Chart;

        Assert.HasCount(1, report.ParentGroups);
        var group = report.ParentGroups[0];
        Assert.AreEqual(Axphi.Core.Editing.RigidGroupKind.Rotation, group.Kind);
        CollectionAssert.AreEqual(new[] { "1", "2", "3" }, group.LineNames.ToArray());
        Assert.HasCount(5, chart.Lines);
        var nullLine = chart.Lines.Single(l => l.Name == "空对象线 1");
        Assert.AreEqual(0, nullLine.Properties.Opacity.InitialValue);
        Assert.IsEmpty(nullLine.Notes);
        foreach (var name in group.LineNames) Assert.AreEqual(nullLine.Id, chart.Lines.Single(l => l.Name == name).ParentId);
        Assert.IsNull(chart.Lines.Single(l => l.Name == "4").ParentId);

        // 组内各线的位置、旋转 (加上空对象线) 比各自拟合少得多
        static int Keys(Chart c, Func<JudgeLine, bool> which) =>
            c.Lines.Where(which).Sum(l => l.Properties.Position.Keyframes.Count + l.Properties.Rotation.Keyframes.Count);
        int before = Keys(plain, l => l.Name != "4"), after = Keys(chart, l => l.Name != "4");
        Assert.IsLessThan(before / 3, after, $"{before} -> {after}");

        // 画面与原始事件的偏差在导入容差内
        var o = OfficialImportOptions.Default;
        var evRaw = new SceneEvaluator(raw);
        var ev = new SceneEvaluator(chart);
        for (int i = 0; i < raw.Lines.Count; i++)
        {
            int j = chart.Lines.ToList().FindIndex(l => l.Name == raw.Lines[i].Name);
            for (double t = 0; t <= 600; t += 0.5)
            {
                double ms = raw.Rulers.ToMs(TimeRef.Beat(t / 32));
                var a = evRaw.LineWorldAt(i, ms);
                var b = ev.LineWorldAt(j, ms);
                Assert.IsLessThanOrEqualTo(o.PositionTolerance * SceneMetrics.Width + 1e-9, Math.Abs(a.M31 - b.M31), $"line {i} T {t} x");
                Assert.IsLessThanOrEqualTo(o.PositionTolerance * SceneMetrics.Height + 1e-9, Math.Abs(a.M32 - b.M32), $"line {i} T {t} y");
                double ra = Math.Atan2(a.M12, a.M11) * 180 / Math.PI, rb = Math.Atan2(b.M12, b.M11) * 180 / Math.PI;
                Assert.IsLessThanOrEqualTo(o.RotationTolerance + 1e-9, Math.Abs(Math.IEEERemainder(ra - rb, 360)), $"line {i} T {t} rot");
            }
        }
    }

    [TestMethod]
    public void Import_AnalyzeParents_NothingTogether_NoNullLines()
    {
        var json = Chart(0,
            Line(120, MoveEv(0, 64, 0.2, 0.8, 0.5, 0.5) + "," + MoveEv(64, 1e9, 0.8, 0.8, 0.5, 0.5)),
            Line(120, MoveEv(0, 64, 0.5, 0.5, 0.2, 0.8) + "," + MoveEv(64, 1e9, 0.5, 0.5, 0.8, 0.8)));
        var (project, report) = OfficialChartImporter.Import(json, new OfficialImportOptions { AnalyzeParents = true });
        Assert.IsEmpty(report.ParentGroups);
        Assert.HasCount(2, project.Chart.Lines);
    }

    [TestMethod]
    public void Import_MergeUnitRamps_Option()
    {
        // 5 → 0 (线性), 保持 0, 第 100 T 起 1 T 内线性变到 10, 保持
        var json = Chart(0, Line(120, rotate: Ev(0, 50, 5, 0) + "," + Ev(50, 100, 0, 0) + "," + Ev(100, 101, 0, 10) + "," + Ev(101, 1e9, 10, 10)));
        var off = OfficialChartImporter.Import(json);
        Assert.AreEqual(0, off.Report.MergedRamps);
        Assert.HasCount(4, off.Project.Chart.Lines[0].Properties.Rotation.Keyframes);

        var (project, report) = OfficialChartImporter.Import(json, new OfficialImportOptions { MergeUnitRamps = true });
        Assert.AreEqual(1, report.MergedRamps);
        var rot = project.Chart.Lines[0].Properties.Rotation;
        Assert.HasCount(3, rot.Keyframes);
        Assert.AreEqual(Easing.Hold, rot.Keyframes[1].Easing);
        var time = project.Chart.Rulers;
        Assert.AreEqual(0, rot.Evaluate(time.ToMs(TimeRef.Beat(100 / 32.0)), time), 1e-9);
        Assert.AreEqual(10, rot.Evaluate(time.ToMs(TimeRef.Beat(101 / 32.0)), time), 1e-9);
    }

    [TestMethod]
    public void Fitting_OfficialLutBaking_CoarseStep_RecoveredAsOnePreset()
    {
        // 官方工具: 缓动按 100 段查表 (u = 0, 0.01, …, 1 取值再线性插值); 512 T 以上的补间每 16 T 一个事件
        static double QuartInOut(double u) => u < 0.5 ? 8 * Math.Pow(u, 4) : 1 - Math.Pow(-2 * u + 2, 4) / 2;
        static double Lut(double u)
        {
            double x = u * 100;
            int k = Math.Min((int)x, 99);
            return QuartInOut(k / 100.0) + (QuartInOut((k + 1) / 100.0) - QuartInOut(k / 100.0)) * (x - k);
        }
        // 1080°: 查表与精确公式相差约 0.3°, 16 T 内的弦偏差约 0.8°, 都远超角度容差 (0.05°);
        // 仍应认出是一整段 QuartInOut (还原谱师的曲线), 而不是切成几十段去贴合烘焙出的折线
        const double amp = 1080;
        var evs = new List<(double, double, double, double)> { (-999999, 1024, 0, 0) };
        for (double t = 1024; t < 2048; t += 16)
            evs.Add((t, t + 16, (float)(amp * Lut((t - 1024) / 1024)), (float)(amp * Lut((t + 16 - 1024) / 1024))));
        evs.Add((2048, 1e9, amp, amp));
        var (project, report) = OfficialChartImporter.Import(Chart(0, Line(120, rotate: Scalar(evs))));
        var kfs = project.Chart.Lines[0].Properties.Rotation.Keyframes;
        Assert.HasCount(2, kfs, string.Join("; ", kfs.Select(k => $"{k.Time} {k.Easing}")));
        Assert.AreEqual(new PresetEasing(EasingPreset.QuartInOut), kfs[0].Easing);
        Assert.AreEqual(amp, kfs[1].Value, 1e-3);
        Assert.AreEqual(1, report.Rotate.Preset);
    }

    [TestMethod]
    public void Fitting_BakedVec2Move_SharedEasing()
    {
        var x = Bake(0, 32, 0.5, 0.8, CubicOut).ToList();
        var y = Bake(0, 32, 0.5, 0.2, CubicOut).ToList();
        var move = string.Join(",", x.Zip(y, (a, b) => MoveEv(a.T0, a.T1, a.V0, a.V1, b.V0, b.V1)))
                   + "," + MoveEv(32, 1e9, 0.8, 0.8, 0.2, 0.2);
        var (project, _) = OfficialChartImporter.Import(Chart(0, Line(120, move: move)));
        var kfs = project.Chart.Lines[0].Properties.Position.Keyframes;
        Assert.HasCount(2, kfs);
        Assert.AreEqual(new PresetEasing(EasingPreset.CubicOut), kfs[0].Easing);
        AssertVec(new Vec2(0, 0), kfs[0].Value);
        AssertVec(new Vec2(0.3 * 16, -0.3 * 9), kfs[1].Value);
    }

    [TestMethod]
    public void NegativeOpacity_ClampedToZero_ShapeKept_Warned()
    {
        // -1 不变到 32, 跳到 -0.5, 线性到 0.5 (64), 之后不变: 过零点在 48
        var evs = new List<(double, double, double, double)> { (-999999, 32, -1, -1) };
        evs.AddRange(Bake(32, 64, -0.5, 0.5, u => u));
        evs.Add((64, 1e9, 0.5, 0.5));
        var (project, report) = OfficialChartImporter.Import(Chart(0, Line(120, alpha: Scalar(evs))));
        var op = project.Chart.Lines[0].Properties.Opacity;
        Assert.IsTrue(op.Keyframes.All(k => k.Value >= 0), "没有负值");
        var time = project.Chart.Time;
        Assert.AreEqual(0, op.Evaluate(200, time), 1e-9);
        Assert.AreEqual(0, op.Evaluate(700, time), 1e-9);   // 原值 -0.125
        Assert.AreEqual(0.25, op.Evaluate(875, time), 1e-9); // 过零之后不变
        Assert.AreEqual(0.5, op.Evaluate(2000, time), 1e-9);
        Assert.IsTrue(report.Warnings.Any(w => w.Contains("不透明度有负值")));
    }

    [TestMethod]
    public void ClampNegative_SplitsCrossingPieces()
    {
        var pieces = new List<LinearPiece> { new(0, 10, -1, 1), new(10, 20, 1, -1), new(20, 30, -2, -1), new(30, 40, 0, 1) };
        Assert.IsTrue(OfficialChartImporter.ClampNegative(pieces));
        CollectionAssert.AreEqual(new List<LinearPiece>
        {
            new(0, 5, 0, 0), new(5, 10, 0, 1), new(10, 15, 1, 0), new(15, 20, 0, 0), new(20, 30, 0, 0), new(30, 40, 0, 1),
        }, pieces);
        Assert.IsFalse(OfficialChartImporter.ClampNegative(pieces));
    }

    [TestMethod]
    public void Fitting_ConstantThenJump_UsesHold_LinearDetected()
    {
        // 0 不变到 32, 跳到 0.5, 线性到 1 (按 1 T 烘焙), 之后不变
        var evs = new List<(double, double, double, double)> { (-999999, 32, 0, 0) };
        evs.AddRange(Bake(32, 64, 0.5, 1, u => u));
        evs.Add((64, 1e9, 1, 1));
        var (project, report) = OfficialChartImporter.Import(Chart(0, Line(120, alpha: Scalar(evs))));
        var op = project.Chart.Lines[0].Properties.Opacity;
        var kfs = op.Keyframes;
        Assert.HasCount(3, kfs);
        Assert.AreEqual(Easing.Hold, kfs[0].Easing);
        Assert.AreEqual(TimeRef.Beat(0), kfs[0].Time); // -999999 哨兵挪到 0
        Assert.AreEqual(0, kfs[0].Value);
        Assert.AreEqual(TimeRef.Beat(1), kfs[1].Time);
        Assert.AreEqual(Easing.Linear, kfs[1].Easing);
        Assert.AreEqual(0.5, kfs[1].Value);
        Assert.AreEqual(1, kfs[2].Value);
        Assert.AreEqual(1, report.Disappear.Hold);
        Assert.AreEqual(1, report.Disappear.Linear);

        var time = project.Chart.Time;
        Assert.AreEqual(0, op.Evaluate(499, time), 1e-12);
        Assert.AreEqual(0.5, op.Evaluate(500, time), 1e-12);
        Assert.AreEqual(0.75, op.Evaluate(750, time), 1e-12);
    }

    [TestMethod]
    public void Fitting_JumpAfterMotion_BecomesSplitKeyframe()
    {
        // 0 → 1 线性, 第 32 T 瞬间跳回 0, 再 0 → 1: 跳变处是一个双向关键帧 (进入值 1, 离开值 0), 同一时刻没有两个关键帧
        var evs = Bake(0, 32, 0, 1, u => u).Concat(Bake(32, 64, 0, 1, u => u)).ToList();
        var (project, _) = OfficialChartImporter.Import(Chart(0, Line(120, alpha: Scalar(evs))));
        var op = project.Chart.Lines[0].Properties.Opacity;
        Assert.HasCount(3, op.Keyframes);
        var (sorted, times) = op.Resolve(project.Chart.Time);
        Assert.AreEqual(1.0, sorted[1].InValue);
        Assert.AreEqual(0, sorted[1].Value);
        Assert.AreEqual(500, times[1], 1e-9);
        Assert.IsFalse(sorted[0].IsSplit);
        Assert.IsFalse(sorted[2].IsSplit);
        var time = project.Chart.Time;
        Assert.AreEqual(0.999, op.Evaluate(499.5, time), 1e-3);
        Assert.AreEqual(0, op.Evaluate(500, time), 1e-12);
        Assert.AreEqual(0.5, op.Evaluate(750, time), 1e-12);
    }

    [TestMethod]
    public void Fitting_UnknownCurve_FallsBackToBezier_WithinTolerance()
    {
        // 不是任何预设的平滑曲线
        static double F(double u) => 0.3 * u + 0.7 * u * u * (3 - 2 * u) * (1 - 0.2 * Math.Sin(u * Math.PI));
        var evs = Bake(0, 48, 0, 0.6, F).ToList();
        evs.Add((48, 1e9, 0.6, 0.6));
        var (project, report) = OfficialChartImporter.Import(Chart(0, Line(120, alpha: Scalar(evs))));
        var op = project.Chart.Lines[0].Properties.Opacity;
        Assert.IsLessThanOrEqualTo(4, op.Keyframes.Count);
        var time = project.Chart.Time;
        for (double t = 0; t <= 48; t += 0.25)
            Assert.AreEqual(0.6 * F(t / 48), op.Evaluate(t * 1.875 / 120 * 1000, time), 1 / 255.0 + 1e-9, $"t={t}");
        TestContext.WriteLine(report.Disappear.ToString());
    }

    [TestMethod]
    public void RawMode_OneKeyframePerEventBoundary()
    {
        var evs = new List<(double, double, double, double)> { (-999999, 64, 0, 0) };
        evs.AddRange(Bake(64, 96, 0, 90, CubicOut));
        evs.Add((96, 1e9, 90, 90));
        var (project, _) = OfficialChartImporter.Import(Chart(0, Line(120, rotate: Scalar(evs))),
            new OfficialImportOptions { FitCurves = false });
        var kfs = project.Chart.Lines[0].Properties.Rotation.Keyframes;
        Assert.HasCount(33, kfs);
        Assert.IsTrue(kfs.All(k => k.Easing == Easing.Linear));
    }

    [TestMethod]
    public void SpeedEvents_BecomeHoldKeyframes()
    {
        var speed = "{\"startTime\":0,\"endTime\":32,\"value\":1}," +
                    "{\"startTime\":32,\"endTime\":33,\"value\":999}," +
                    "{\"startTime\":33,\"endTime\":64,\"value\":1}," +
                    "{\"startTime\":64,\"endTime\":1e9,\"value\":1}";
        // floorPosition: 32 T 之后 = 0.5 秒 × 1, 加上 1 T × 999 = 999 × 1.875/120 秒
        double fp = 0.5 + 999 * 1.875 / 120 + 31 * 1.875 / 120;
        var json = Chart(0, Line(120, speed: speed, above: NoteJson(1, 64, 0, fp: fp)));
        var (project, report) = OfficialChartImporter.Import(json);
        var kfs = project.Chart.Lines[0].Properties.Speed.Keyframes;
        Assert.HasCount(3, kfs);
        Assert.IsTrue(kfs.All(k => k.Easing == Easing.Hold));
        Assert.AreEqual(4, report.SpeedEventsIn);
        Assert.AreEqual(3, report.SpeedKeyframesOut);
        Assert.AreEqual(1, report.FloorPositionChecked);
        Assert.AreEqual(0, report.FloorPositionMismatches, $"max err {report.MaxFloorPositionError}");
    }

    // ================= 与导出器往返 =================

    [TestMethod]
    public void ExportThenImport_RecoversEasingsAndMotion()
    {
        var chart = new Chart(120) { Duration = TimeRef.Ms(6000) };
        var line = new JudgeLine { Name = "L", SpeedMode = SpeedMode.Integral };
        chart.AddLine(line);
        line.Properties.Position.SetAll([
            new Keyframe<Vec2>(TimeRef.Beat(0), new Vec2(-4, 0), new PresetEasing(EasingPreset.CubicOut)),
            new Keyframe<Vec2>(TimeRef.Beat(4), new Vec2(4, 2), Easing.Hold),
            new Keyframe<Vec2>(TimeRef.Beat(6), new Vec2(0, -3))]);
        line.Properties.Rotation.SetAll([
            new Keyframe<double>(TimeRef.Beat(1), 0, new PresetEasing(EasingPreset.QuadInOut)),
            new Keyframe<double>(TimeRef.Beat(5), 400)]);
        line.Properties.Opacity.SetAll([
            new Keyframe<double>(TimeRef.Beat(0), 0, Easing.Linear),
            new Keyframe<double>(TimeRef.Beat(2), 1)]);
        line.Properties.Speed.SetAll([
            new Keyframe<double>(TimeRef.Beat(0), 1, Easing.Hold),
            new Keyframe<double>(TimeRef.Beat(3), 2.5)]);
        line.AddNote(new Note(NoteKind.Tap, TimeRef.Beat(7)));
        line.Notes[0].Properties.Position.InitialValue = new Vec2(1.8, 0);
        var below = new Note(NoteKind.Hold, TimeRef.Beat(8)) { HoldEnd = TimeRef.Beat(9) };
        below.Properties.Speed.InitialValue = -1;
        line.AddNote(below);

        var exported = OfficialChartExporter.Export(chart, new OfficialExportOptions { BpmMultiplier = 1, AudioOffsetMs = 120 });
        var json = OfficialChartExporter.ToJson(exported.Chart);
        var (project, report) = OfficialChartImporter.Import(json);
        TestContext.WriteLine(report.ToString());
        var imported = project.Chart;
        var p = imported.Lines[0].Properties;

        Assert.AreEqual(120, project.Metadata.AudioOffsetMs, 1e-9);
        // 导出器会把缓动的尾巴和之后的不变段合成一个事件 (原关键帧的时刻不再是断点), 所以不要求还原出同一个预设, 只要求关键帧少、画面一致
        Assert.IsLessThanOrEqualTo(6, p.Position.Keyframes.Count, string.Join("\n", p.Position.Keyframes));
        Assert.IsLessThanOrEqualTo(6, p.Rotation.Keyframes.Count, string.Join("\n", p.Rotation.Keyframes));
        Assert.AreEqual(0, report.FloorPositionMismatches, $"max {report.MaxFloorPositionError}");

        var a = new SceneEvaluator(chart);
        var b = new SceneEvaluator(imported);
        for (double ms = 0; ms < 5000; ms += 9.7)
        {
            var wa = a.LineWorldAt(0, ms);
            var wb = b.LineWorldAt(0, ms);
            Assert.AreEqual(wa.M31, wb.M31, 0.002 * 16 * 2, $"x @ {ms}");
            Assert.AreEqual(wa.M32, wb.M32, 0.002 * 9 * 2, $"y @ {ms}");
            Assert.AreEqual(line.Properties.Rotation.Evaluate(ms, chart.Time), p.Rotation.Evaluate(ms, imported.Time), 0.2, $"rot @ {ms}");
            Assert.AreEqual(line.Properties.Opacity.Evaluate(ms, chart.Time), p.Opacity.Evaluate(ms, imported.Time), 0.01, $"alpha @ {ms}");
        }
        var notes = imported.Lines[0].Notes;
        Assert.HasCount(2, notes);
        Assert.AreEqual(TimeRef.Beat(7), notes[0].HitTime);
        Assert.AreEqual(1.8, notes[0].Properties.Position.InitialValue.X, 1e-6);
        Assert.AreEqual(TimeRef.Beat(9), notes[1].HoldEnd);
        Assert.AreEqual(-1, notes[1].Properties.Speed.InitialValue);
    }

    // ================= 格式识别 / 谱面包 =================

    [TestMethod]
    public void DetectFormat_RpeIsRejected()
    {
        var rpe = "{\"BPMList\":[{\"bpm\":128.0,\"startTime\":[0,0,1]}],\"META\":{\"RPEVersion\":160},\"judgeLineList\":[]}";
        Assert.AreEqual(ChartFileFormat.Rpe, OfficialChartImporter.DetectFormat(Encoding.UTF8.GetBytes(rpe)));
        Assert.AreEqual(ChartFileFormat.Official, OfficialChartImporter.DetectFormat(Encoding.UTF8.GetBytes(Chart(0, Line(120)))));
        Assert.AreEqual(ChartFileFormat.Unknown, OfficialChartImporter.DetectFormat("not json"u8));
        var ex = Assert.ThrowsExactly<NotOfficialChartException>(() => OfficialChartImporter.Import(rpe));
        Assert.AreEqual(ChartFileFormat.Rpe, ex.Format);
    }

    [TestMethod]
    public void Package_ReadsInfoAudioAndIllustration()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(zip, "info.txt", "#\nName: Test Song\nSong: song.ogg\nPicture: bg.png\nChart: chart.json\nLevel: AT Lv.15.8\nComposer: C\nIllustrator: I\nCharter: Ch\n");
            Write(zip, "chart.json", Chart(0, Line(120, above: NoteJson(1, 32, 0))));
            Write(zip, "song.ogg", "OggS");
            Write(zip, "bg.png", "PNG");
        }
        ms.Position = 0;
        var (project, _) = OfficialChartImporter.ImportPackage(ms);
        var info = project.Chart.Info;
        Assert.AreEqual("Test Song", info.SongName);
        Assert.AreEqual(Difficulty.AT, info.Difficulty);
        Assert.AreEqual(15.8, info.Level);
        Assert.AreEqual("C", info.Composer);
        Assert.AreEqual("Ch", info.Charter);
        Assert.AreEqual("I", info.Illustrator);
        Assert.AreEqual("song.ogg", project.Audio?.FileName);
        Assert.AreEqual("bg.png", project.Illustration?.FileName);
        Assert.HasCount(1, project.Chart.Lines[0].Notes);
    }

    [TestMethod]
    public void Package_WithRpeChart_ReportsNotOfficial()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(zip, "info.txt", "#\nName: x\nChart: 1.json\n");
            Write(zip, "1.json", "{\"BPMList\":[],\"META\":{},\"judgeLineList\":[]}");
        }
        ms.Position = 0;
        var ex = Assert.ThrowsExactly<NotOfficialChartException>(() => OfficialChartImporter.ImportPackage(ms));
        Assert.AreEqual(ChartFileFormat.Rpe, ex.Format);
    }

    [TestMethod]
    public void Package_WithSeveralCharts_TakesFirstOfficial_AndWarns_ReportsProgress()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(zip, "rpe.json", "{\"BPMList\":[],\"META\":{},\"judgeLineList\":[]}");
            Write(zip, "IN.json", Chart(0, Line(120), Line(120)));
            Write(zip, "AT.json", Chart(0, Line(120)));
            Write(zip, "song.ogg", "OggS");
        }
        ms.Position = 0;
        var reports = new List<ImportProgress>();
        var options = OfficialImportOptions.Default with { Progress = new SyncProgress(reports.Add) };
        var (project, report) = OfficialChartImporter.ImportPackage(ms, options);
        Assert.HasCount(2, project.Chart.Lines);
        Assert.IsTrue(report.Warnings.Any(w => w.Contains("IN.json") && w.Contains("AT.json")), string.Join("; ", report.Warnings));
        Assert.Contains("song.ogg", report.LoadedFiles);
        Assert.IsTrue(reports.Any(r => r.Stage.Contains("判定线 2 / 2") && Math.Abs(r.Fraction - 0.5) < 1e-9));
    }

    [TestMethod]
    public void Import_Cancelled_Throws()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var options = OfficialImportOptions.Default with { CancellationToken = cts.Token };
        Assert.ThrowsExactly<OperationCanceledException>(() => OfficialChartImporter.Import(Chart(0, Line(120)), options));
    }

    [TestMethod]
    public void JsonFile_LoadsInfoAudioAndIllustrationFromSameFolder()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"axphi-official-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            // 1) info.txt 指定资源
            File.WriteAllText(Path.Combine(dir, "info.txt"), "Name: Song A\nSong: a.ogg\nPicture: a.png\nChart: chart.json\nLevel: IN Lv.13\n");
            File.WriteAllText(Path.Combine(dir, "chart.json"), Chart(0, Line(120)));
            File.WriteAllText(Path.Combine(dir, "a.ogg"), "OggS");
            File.WriteAllText(Path.Combine(dir, "a.png"), "PNG");
            File.WriteAllText(Path.Combine(dir, "other.png"), "PNG");
            var (project, report) = OfficialChartImporter.ImportFile(Path.Combine(dir, "chart.json"));
            Assert.AreEqual("Song A", project.Chart.Info.SongName);
            Assert.AreEqual(Difficulty.IN, project.Chart.Info.Difficulty);
            Assert.AreEqual("a.ogg", project.Audio?.FileName);
            Assert.AreEqual("a.png", project.Illustration?.FileName);
            CollectionAssert.AreEquivalent(new[] { "info.txt", "a.ogg", "a.png" }, report.LoadedFiles);

            // 2) info 描述的是别的谱面: 不用它; 同名的音频 / 图片优先, 否则目录里唯一的那个
            File.WriteAllText(Path.Combine(dir, "b.json"), Chart(0, Line(120)));
            File.WriteAllText(Path.Combine(dir, "b.png"), "PNG");
            (project, _) = OfficialChartImporter.ImportFile(Path.Combine(dir, "b.json"));
            Assert.AreEqual("b", project.Chart.Info.SongName);
            Assert.AreEqual("a.ogg", project.Audio?.FileName); // 唯一的音频
            Assert.AreEqual("b.png", project.Illustration?.FileName); // 同名

            // 3) 多个图片都不同名: 不猜
            File.Delete(Path.Combine(dir, "b.png"));
            (project, _) = OfficialChartImporter.ImportFile(Path.Combine(dir, "b.json"));
            Assert.IsNull(project.Illustration);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [TestMethod]
    public void Package_WithGbkEntryNames_DecodesNames_AndFindsInfoAssets()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var gbk = Encoding.GetEncoding(936);
        using var ms = new MemoryStream();
        // 按 GBK 写条目名且不标 UTF-8 (中文 Windows 上的旧压缩软件就是这样)
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true, gbk))
        {
            Write(zip, "info.txt", "Name: 狂喜蘭舞\nSong: music (狂喜蘭舞).wav\nPicture: 曲绘.png\nChart: 谱面.json\n");
            Write(zip, "谱面.json", Chart(0, Line(120)));
            Write(zip, "music (狂喜蘭舞).wav", "RIFF");
            Write(zip, "其他.wav", "RIFF");
            Write(zip, "曲绘.png", "PNG");
        }
        ms.Position = 0;
        var (project, _) = OfficialChartImporter.ImportPackage(ms);
        Assert.AreEqual("music (狂喜蘭舞).wav", project.Audio?.FileName);
        Assert.AreEqual("曲绘.png", project.Illustration?.FileName);

        Assert.AreEqual("かめりあ", ZipEntryNameEncoding.Decode(Encoding.UTF8.GetBytes("かめりあ")));
        Assert.AreEqual("狂喜蘭舞", ZipEntryNameEncoding.Decode(gbk.GetBytes("狂喜蘭舞")));
        Assert.AreEqual("abc", ZipEntryNameEncoding.Decode("abc"u8));
    }

    /// <summary>同步回报的 IProgress (Progress&lt;T&gt; 会投递到线程池, 测试里不好等)。</summary>
    private sealed class SyncProgress(Action<ImportProgress> report) : IProgress<ImportProgress>
    {
        public void Report(ImportProgress value) => report(value);
    }

    private static void Write(ZipArchive zip, string name, string text)
    {
        using var s = zip.CreateEntry(name).Open();
        s.Write(Encoding.UTF8.GetBytes(text));
    }

    // ================= 真实谱面 =================

    private static string ResourcePath(string name) => Path.Combine(AppContext.BaseDirectory, "IO", "Resources", name);

    [TestMethod]
    public void SampleExcerpt_ReducesKeyframes_AndMatchesOfficialEvaluation()
    {
        var path = ResourcePath("official_dbdoll_excerpt.json");
        var accuracy = CheckChart(File.ReadAllBytes(path), out var report);
        TestContext.WriteLine(report.ToString());
        TestContext.WriteLine(accuracy.ToString());
        var total = report.TotalEvents;
        Assert.IsLessThan(total.EventsIn, total.KeyframesOut * 5, $"{total}");
        accuracy.AssertWithin();
        Assert.AreEqual(0, report.FloorPositionMismatches, $"max {report.MaxFloorPositionError}");
    }

    public static IEnumerable<object[]> FullSamples =>
    [
        [@"E:\project\phi\SATELLITE.かめりあ-AT\SATELLITE.かめりあ.json"],
        [@"E:\project\phi\dB doll\Chart_AT #1571 (dB doll).json"],
    ];

    [TestMethod]
    [DynamicData(nameof(FullSamples))]
    public void FullSample_IfAvailable(string path)
    {
        if (!File.Exists(path)) Assert.Inconclusive($"样例谱面不存在: {path}");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var accuracy = CheckChart(File.ReadAllBytes(path), out var report);
        TestContext.WriteLine($"{Path.GetFileName(path)} ({sw.ElapsedMilliseconds} ms)");
        TestContext.WriteLine(report.ToString());
        TestContext.WriteLine(Presets(report));
        TestContext.WriteLine(accuracy.ToString());
        var total = report.TotalEvents;
        Assert.IsLessThan(total.EventsIn, total.KeyframesOut * 5, $"{total}");
        accuracy.AssertWithin();
    }

    private static string Presets(OfficialImportReport report)
    {
        var all = report.TotalEvents;
        return "预设: " + string.Join(", ", all.Presets.OrderByDescending(p => p.Value).Select(p => $"{p.Key} {p.Value}"));
    }

    /// <summary>
    /// 最大误差。Raw: 原始误差 (官谱单位); Normalized: 误差 / 允许值, 必须 ≤ 1。
    /// 允许值 = 容差; 事件内部再加上弦偏差的允许量 (同拟合器 <c>EventCurveFitter.ChordAllowance</c>: 官谱的折线是原曲线的弦)。
    /// </summary>
    private sealed record Accuracy(double[] Raw, double[] Normalized, string[] Where, int Samples)
    {
        public void AssertWithin()
        {
            for (int i = 0; i < 3; i++)
                Assert.IsLessThanOrEqualTo(1.01, Normalized[i], ToString());
        }

        public override string ToString() =>
            $"最大误差 ({Samples} 个采样, 每半 T): 位置 {Raw[0]:G4} 屏, 角度 {Raw[1]:G4}°, 透明度 {Raw[2]:G4}; " +
            $"相对允许值: {Normalized[0]:F3}, {Normalized[1]:F3}, {Normalized[2]:F3}\n" + string.Join("\n", Where.Where(w => w is not null));
    }

    /// <summary>导入后用 <see cref="SceneEvaluator"/> 求值, 与官谱事件自己的插值逐半 T 比较。</summary>
    private static Accuracy CheckChart(byte[] json, out OfficialImportReport report)
    {
        var o = OfficialImportOptions.Default;
        var (project, rep) = OfficialChartImporter.Import(json);
        report = rep;
        var chart = project.Chart;
        var eval = new SceneEvaluator(chart);
        using var doc = JsonDocument.Parse(json);
        var raw = new double[3];
        var norm = new double[3];
        var where = new string[3];
        int samples = 0;
        int li = 0;

        void Track(int kind, List<E> evs, int comp, double t, double got, double tol, int line)
        {
            var (expected, allowance) = Expected(evs, comp, t, tol);
            // 官谱按 100 段查表烘焙, 导入还原成精确曲线: 允许相差查表误差 × 附近的运动幅度
            allowance += EventCurveFitter.OfficialLutMaxDeviation * 1.05 * LocalRange(evs, comp, t);
            double err = kind == 1 ? Math.Abs(Math.IEEERemainder(got - expected, 360)) : Math.Abs(got - expected);
            raw[kind] = Math.Max(raw[kind], err);
            double n = err / (tol + allowance);
            if (n > norm[kind])
            {
                norm[kind] = n;
                where[kind] = $"[{kind}] line {line} t {t}: 官谱 {expected} 导入 {got} (允许 {tol + allowance:G3})";
            }
        }

        foreach (var l in doc.RootElement.GetProperty("judgeLineList").EnumerateArray())
        {
            double bpm = l.GetProperty("bpm").GetDouble();
            var move = Events(l.GetProperty("judgeLineMoveEvents"), true);
            var rot = Events(l.GetProperty("judgeLineRotateEvents"), false);
            var alpha = Events(l.GetProperty("judgeLineDisappearEvents"), false);
            double end = new[] { move, rot, alpha }.SelectMany(e => e).Select(e => e.T1).Where(t => t < 1e7).DefaultIfEmpty(0).Max();
            var opacity = chart.Lines[li].Properties.Opacity;
            for (double t = 0; t <= end + 1; t += 0.5)
            {
                double ms = chart.Time.ToMs(TimeRef.Beat(t * report.Bpm / (32 * bpm))); // 与导入相同的换算, 跳变时刻精确
                var w = eval.LineWorldAt(li, ms);
                if (move.Count > 0)
                {
                    Track(0, move, 0, t, w.M31 / 16 + 0.5, o.PositionTolerance, li);
                    Track(0, move, 1, t, w.M32 / 9 + 0.5, o.PositionTolerance, li);
                }
                if (rot.Count > 0) Track(1, rot, 0, t, Math.Atan2(w.M12, w.M11) * 180 / Math.PI, o.RotationTolerance, li);
                if (alpha.Count > 0) Track(2, alpha, 0, t, opacity.Evaluate(ms, chart.Time), o.OpacityTolerance, li);
                samples++;
            }
            li++;
        }
        return new Accuracy(raw, norm, where, samples);
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<List<E>, double[][]> RangeCache = new();

    /// <summary>t 附近 (前后各 64 个事件, 覆盖 16 T 步长的最长补间) 的值域, 用来估计补间的变化量。</summary>
    private static double LocalRange(List<E> evs, int comp, double t)
    {
        var ranges = RangeCache.GetValue(evs, list =>
        {
            var r = new double[2][];
            for (int c = 0; c < 2; c++)
            {
                r[c] = new double[list.Count];
                for (int k = 0; k < list.Count; k++)
                {
                    double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
                    for (int m = Math.Max(0, k - 64); m <= Math.Min(list.Count - 1, k + 64); m++)
                    {
                        lo = Math.Min(lo, Math.Min(V0(list[m], c), V1(list[m], c)));
                        hi = Math.Max(hi, Math.Max(V0(list[m], c), V1(list[m], c)));
                    }
                    r[c][k] = hi - lo;
                }
            }
            return r;
        });
        int k = Find(evs, t);
        return k < 0 ? 0 : ranges[comp][k];
    }

    /// <summary>官谱在 t 处的值, 以及该处额外允许的误差 (短事件内部的弦偏差)。</summary>
    private static (double Value, double Allowance) Expected(List<E> evs, int comp, double t, double tol)
    {
        int k = Find(evs, t);
        if (k < 0) return (V0(evs[0], comp), 0);
        var e = evs[k];
        if (t >= e.T1) return (V1(e, comp), 0);
        double dur = e.T1 - e.T0;
        double value = V0(e, comp) + (V1(e, comp) - V0(e, comp)) * (t - e.T0) / dur;
        if (t == e.T0) return (value, 0);
        double Curv(int a, int b)
        {
            if (a < 0 || b >= evs.Count) return 0;
            var p = evs[a];
            var q = evs[b];
            if (p.T1 != q.T0 || Math.Abs(V0(q, comp) - V1(p, comp)) > tol * 0.01) return 0;
            double h1 = p.T1 - p.T0, h2 = q.T1 - q.T0;
            return 2 * ((V1(q, comp) - V0(q, comp)) / h2 - (V1(p, comp) - V0(p, comp)) / h1) / (h1 + h2);
        }
        // 上界: 数据估计的弦偏差, 或拟合曲线自身的弦偏差 (不超过 SelfChordAllowance 倍容差)
        double c0 = Curv(k - 1, k), c1 = Curv(k, k + 1);
        double data = V0(e, comp) == V1(e, comp) ? 0 : EventCurveFitter.ChordAllowance(dur, c0, c1, tol);
        // 官方按粗步长 (4/8/16 T) 烘焙的长补间: 导入用原补间曲线 (精确匹配时不限弦偏差), 与游戏里的折线相差这段弦偏差;
        // 用两端曲率的较大者估计 (拐点处较小者为 0)
        if (dur > 1 && dur <= 16 && V0(e, comp) != V1(e, comp))
            data = Math.Max(data, 2 * dur * dur / 8 * Math.Max(Math.Abs(c0), Math.Abs(c1)));
        return (value, Math.Max(data,
            EventCurveFitter.SelfChordAllowance * tol));
    }

    private static double V0(E e, int comp) => comp == 0 ? e.X0 : e.Y0;
    private static double V1(E e, int comp) => comp == 0 ? e.X1 : e.Y1;

    private readonly record struct E(double T0, double T1, double X0, double X1, double Y0, double Y1);

    private static List<E> Events(JsonElement arr, bool two) =>
        arr.EnumerateArray().Select(e => new E(
            e.GetProperty("startTime").GetDouble(), e.GetProperty("endTime").GetDouble(),
            e.GetProperty("start").GetDouble(), e.GetProperty("end").GetDouble(),
            two ? e.GetProperty("start2").GetDouble() : 0, two ? e.GetProperty("end2").GetDouble() : 0)).ToList();

    /// <summary>最后一个 start ≤ t 的事件 (官谱求值取它), 没有时 -1。</summary>
    private static int Find(List<E> evs, double t)
    {
        int lo = 0, hi = evs.Count - 1, found = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            if (evs[mid].T0 <= t) { found = mid; lo = mid + 1; } else hi = mid - 1;
        }
        return found;
    }

    private static void AssertVec(Vec2 expected, Vec2 actual, double tol = 1e-9)
    {
        Assert.AreEqual(expected.X, actual.X, tol, $"{actual}");
        Assert.AreEqual(expected.Y, actual.Y, tol, $"{actual}");
    }
}
