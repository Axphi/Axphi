using System.Numerics;
using System.Text.Json;
using Axphi.Core.Animation;
using Axphi.Core.IO.Official;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Scene;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests.IO;

[TestClass]
public sealed class OfficialChartExporterTests
{
    public TestContext TestContext { get; set; } = null!;

    private const double MsPerT120 = 1875.0 / 120; // 120 BPM 下 1T 的毫秒数

    private static (Chart Chart, JudgeLine Line) Create(double bpm = 120, SpeedMode mode = SpeedMode.Integral)
    {
        var chart = new Chart(bpm) { Duration = TimeRef.Ms(8000) };
        var line = new JudgeLine { Name = "L", SpeedMode = mode };
        chart.AddLine(line);
        return (chart, line);
    }

    private static Keyframe<T> Kf<T>(double ms, T value, Easing? easing = null) where T : struct =>
        new(TimeRef.Ms(ms), value, easing ?? Easing.Linear);

    private static OfficialExportResult Export(Chart chart, OfficialExportOptions? options = null) =>
        OfficialChartExporter.Export(chart, options ?? new OfficialExportOptions { BpmMultiplier = 1 });

    // ================= 单位换算 =================

    [TestMethod]
    public void StaticLine_UnitsAndInlineNotes()
    {
        var (chart, line) = Create();
        line.Properties.Position.InitialValue = new Vec2(4, -2.25);   // 屏幕 (0.75, 0.25)
        line.Properties.Rotation.InitialValue = 30;
        line.Properties.Speed.InitialValue = 2;
        var tap = new Note(NoteKind.Tap, TimeRef.Beat(4));            // 2000ms = 128T
        tap.Properties.Position.InitialValue = new Vec2(0.9, 0);      // positionX 1
        line.AddNote(tap);
        var below = new Note(NoteKind.Drag, TimeRef.Beat(5));
        below.Properties.Speed.InitialValue = -1.5;
        line.AddNote(below);
        var hold = new Note(NoteKind.Hold, TimeRef.Beat(6)) { HoldEnd = TimeRef.Beat(7) };
        line.AddNote(hold);

        var result = OfficialChartExporter.Export(chart, new OfficialExportOptions { AudioOffsetMs = 120 });
        var c = result.Chart;
        Assert.AreEqual(3, c.FormatVersion);
        Assert.AreEqual(-0.12, c.Offset, 1e-9);
        Assert.HasCount(1, c.JudgeLineList);
        var l = c.JudgeLineList[0];
        Assert.AreEqual(120, l.Bpm);
        Assert.AreEqual(1, result.Stats.BpmMultiplier);

        // 静止的线: 每种事件只有一个常值事件
        Assert.HasCount(1, l.JudgeLineMoveEvents);
        Assert.AreEqual(0.75, l.JudgeLineMoveEvents[0].Start, 1e-9);
        Assert.AreEqual(0.25, l.JudgeLineMoveEvents[0].Start2, 1e-9);
        Assert.AreEqual(OfficialChartExporter.EventStart, l.JudgeLineMoveEvents[0].StartTime);
        Assert.AreEqual(OfficialChartExporter.EventEnd, l.JudgeLineMoveEvents[0].EndTime);
        Assert.HasCount(1, l.JudgeLineRotateEvents);
        Assert.AreEqual(30, l.JudgeLineRotateEvents[0].Start, 1e-9);
        Assert.HasCount(1, l.JudgeLineDisappearEvents);
        Assert.AreEqual(1, l.JudgeLineDisappearEvents[0].Start, 1e-9);
        Assert.HasCount(1, l.SpeedEvents);
        Assert.AreEqual(2, l.SpeedEvents[0].Value, 1e-9);
        Assert.AreEqual(0, l.SpeedEvents[0].StartTime);

        Assert.HasCount(2, l.NotesAbove);
        Assert.HasCount(1, l.NotesBelow);
        var t = l.NotesAbove[0];
        Assert.AreEqual(1, t.Type);
        Assert.AreEqual(128, t.Time);
        Assert.AreEqual(1, t.PositionX, 1e-9);
        Assert.AreEqual(1, t.Speed, 1e-9);
        Assert.AreEqual(2 * 2.0, t.FloorPosition, 1e-9); // 速度 2 × 2 秒

        var b = l.NotesBelow[0];
        Assert.AreEqual(2, b.Type);
        Assert.AreEqual(160, b.Time);
        Assert.AreEqual(1.5, b.Speed, 1e-9);

        var h = l.NotesAbove[1];
        Assert.AreEqual(3, h.Type);
        Assert.AreEqual(192, h.Time);
        Assert.AreEqual(32, h.HoldTime);
        Assert.AreEqual(2, h.Speed, 1e-9); // Hold 的 speed = 身体流速 = 线速
        Assert.AreEqual(0, result.Stats.CarrierLines);
        Assert.IsEmpty(result.Warnings);
    }

    [TestMethod]
    public void Json_UsesOfficialFieldNames_AndRoundTrips()
    {
        var (chart, line) = Create();
        line.AddNote(new Note(NoteKind.Flick, TimeRef.Beat(1)));
        var json = OfficialChartExporter.ToJson(Export(chart).Chart);
        StringAssert.Contains(json, "\"formatVersion\":3");
        StringAssert.Contains(json, "\"judgeLineList\"");
        StringAssert.Contains(json, "\"judgeLineMoveEvents\"");
        StringAssert.Contains(json, "\"start2\"");
        StringAssert.Contains(json, "\"time\":32,"); // note 时间是整数
        var back = JsonSerializer.Deserialize(json, OfficialJsonContext.Default.OfficialChart)!;
        Assert.AreEqual(4, back.JudgeLineList[0].NotesAbove[0].Type);
    }

    [TestMethod]
    public void EmptyChart_ExportsNoLines()
    {
        var r = OfficialChartExporter.Export(new Chart(140));
        Assert.IsEmpty(r.Chart.JudgeLineList);
        Assert.AreEqual(0, r.Stats.EventCount);
    }

    [TestMethod]
    public void BpmChange_ConvertsThroughTempoMap()
    {
        var (chart, line) = Create();
        chart.Tempo.AddKeyframe(new TempoKeyframe(TimeRef.Beat(4), 240)); // 拍 4 (2000ms) 起 240 BPM
        line.AddNote(new Note(NoteKind.Tap, TimeRef.Beat(8)));           // 2000 + 4 × 250 = 3000ms
        var l = Export(chart).Chart.JudgeLineList[0];
        Assert.AreEqual(120, l.Bpm);
        Assert.AreEqual(3000 / MsPerT120, l.NotesAbove[0].Time);
        Assert.AreEqual(4.0, l.NotesAbove[0].FloorPosition, 1e-9, "八拍的距离恒定，后四拍在官谱里按双倍速度走完");
    }

    [TestMethod]
    public void Triplets_PickBpmMultiplier()
    {
        var (chart, line) = Create();
        line.AddNote(new Note(NoteKind.Tap, TimeRef.Beat(1.0 / 3)));
        line.AddNote(new Note(NoteKind.Tap, TimeRef.Beat(2.0 / 3)));
        var r = OfficialChartExporter.Export(chart);
        Assert.AreEqual(3, r.Stats.BpmMultiplier);
        Assert.AreEqual(360, r.Stats.Bpm);
        var l = r.Chart.JudgeLineList[0];
        CollectionAssert.AreEqual(new double[] { 32, 64 }, l.NotesAbove.Select(n => n.Time).ToArray());
    }

    // ================= 判定线运动 =================

    [TestMethod]
    public void MovingRotatingLine_EventsMatchEvaluator()
    {
        var (chart, line) = Create();
        line.Properties.Position.SetAll([Kf(0, new Vec2(-4, 0), new PresetEasing(EasingPreset.CubicOut)), Kf(2000, new Vec2(4, 2)), Kf(3000, new Vec2(4, 2), Easing.Hold), Kf(3500, new Vec2(0, -3))]);
        line.Properties.Rotation.SetAll([Kf(500, 0.0, new BezierEasing(0.3, 0, 0.2, 1)), Kf(2500, 400.0)]);
        line.Properties.Opacity.SetAll([Kf(0, 0.0, new PresetEasing(EasingPreset.SineInOut)), Kf(1000, 1.0)]);
        line.Start = TimeRef.Ms(100);
        line.End = TimeRef.Ms(5000);

        var r = Export(chart);
        var l = r.Chart.JudgeLineList[0];
        var off = new OfficialLineEvaluator(l);
        var ev = new SceneEvaluator(chart);
        int samples = 0;
        for (double ms = 0; ms < 6000; ms += 7.3)
        {
            double t = ms / MsPerT120;
            var frame = ev.Evaluate(ms);
            var w = frame.Lines[0].World;
            var expected = new Vec2(w.M31, w.M32);
            var actual = off.Position(t);
            Assert.AreEqual(0, (expected - actual).Length, 0.02, $"位置 @ {ms}ms");
            double expectedRot = line.Properties.Rotation.Evaluate(ms, chart.Time);
            Assert.AreEqual(expectedRot, off.Rotation(t), 0.1, $"旋转 @ {ms}ms");
            double expectedAlpha = frame.Lines[0].IsActive ? frame.Lines[0].Opacity : 0;
            Assert.AreEqual(expectedAlpha, off.Alpha(t), 0.01, $"不透明度 @ {ms}ms");
            samples++;
        }
        // Hold 缓动的跳变保留为瞬间跳变 (3500ms 处)
        Assert.AreEqual(4, off.Position((3500 - 0.01) / MsPerT120).X, 1e-3);
        Assert.AreEqual(0, off.Position((3500 + 0.01) / MsPerT120).X, 1e-3);
        // 压缩: 事件数远少于逐刻采样数 (6000ms ≈ 384 刻)
        Assert.IsLessThan(200, l.JudgeLineMoveEvents.Count);
        Assert.IsLessThan(150, l.JudgeLineRotateEvents.Count);
        Assert.IsLessThan(60, l.JudgeLineDisappearEvents.Count);
        TestContext.WriteLine($"move {l.JudgeLineMoveEvents.Count}, rotate {l.JudgeLineRotateEvents.Count}, alpha {l.JudgeLineDisappearEvents.Count} events; {samples} checks");
    }

    [TestMethod]
    public void LinearMotion_CollapsesToOneEvent()
    {
        var (chart, line) = Create();
        line.Properties.Position.SetAll([Kf(1000, new Vec2(-8, 0)), Kf(3000, new Vec2(8, 0))]);
        var l = Export(chart).Chart.JudgeLineList[0];
        // 常值 [-999999, 64) + 线性 [64, 192) + 常值 [192, 1e9)
        Assert.HasCount(3, l.JudgeLineMoveEvents);
        Assert.AreEqual(64, l.JudgeLineMoveEvents[1].StartTime, 1e-6);
        Assert.AreEqual(192, l.JudgeLineMoveEvents[1].EndTime, 1e-6);
        Assert.AreEqual(0, l.JudgeLineMoveEvents[1].Start, 1e-9);
        Assert.AreEqual(1, l.JudgeLineMoveEvents[1].End, 1e-9);
    }

    [TestMethod]
    public void ParentComposition_IsBakedIntoWorldTransform()
    {
        var (chart, parent) = Create();
        parent.Properties.Position.SetAll([Kf(0, new Vec2(-2, 0)), Kf(2000, new Vec2(2, 1))]);
        parent.Properties.Rotation.SetAll([Kf(0, 0.0), Kf(2000, 180.0, new PresetEasing(EasingPreset.QuadIn))]);
        var child = new JudgeLine { Name = "child", SpeedMode = SpeedMode.Integral };
        child.Properties.Position.InitialValue = new Vec2(3, 0);
        child.Properties.Rotation.InitialValue = 10;
        chart.AddLine(child);
        chart.SetParent(child, parent.Id);
        child.AddNote(new Note(NoteKind.Tap, TimeRef.Ms(1500)));

        var r = Export(chart);
        Assert.HasCount(2, r.Chart.JudgeLineList);
        Assert.HasCount(1, r.Chart.JudgeLineList[1].NotesAbove); // 父子关系不需要载体
        var off = new OfficialLineEvaluator(r.Chart.JudgeLineList[1]);
        var ev = new SceneEvaluator(chart);
        for (double ms = 0; ms < 2500; ms += 11)
        {
            var w = ev.LineWorldAt(1, ms);
            double t = ms / MsPerT120;
            Assert.AreEqual(0, (new Vec2(w.M31, w.M32) - off.Position(t)).Length, 0.02, $"@ {ms}");
            double rot = Math.Atan2(w.M12, w.M11) * 180 / Math.PI;
            Assert.AreEqual(0, Math.IEEERemainder(rot - off.Rotation(t), 360), 0.1, $"@ {ms}");
        }
        AssertReplayMatches(chart, r.Chart);
    }

    [TestMethod]
    public void Expressions_AreHonouredWhenBaking()
    {
        var (chart, line) = Create();
        line.Properties.Position.ExpressionEnabled = true;
        line.Properties.Position.ExpressionBinding = new FakeBinding((ms, v) => (Vec2)v + new Vec2(Math.Sin(ms / 400) * 3, 0));
        var n = new Note(NoteKind.Tap, TimeRef.Ms(2000));
        n.Properties.Speed.ExpressionEnabled = true;
        n.Properties.Speed.ExpressionBinding = new FakeBinding((ms, _) => 1 + ms / 2000);
        line.AddNote(n);
        line.AddNote(new Note(NoteKind.Tap, TimeRef.Ms(2500)));

        var r = Export(chart);
        Assert.AreEqual(1, r.Stats.InlineNotes);
        Assert.AreEqual(1, r.Stats.CarriedNotes, "速度有表达式的 note 需要载体");
        var off = new OfficialLineEvaluator(r.Chart.JudgeLineList[0]);
        var ev = new SceneEvaluator(chart);
        for (double ms = 0; ms < 4000; ms += 9.1)
            Assert.AreEqual(0, (ev.LineWorldAt(0, ms).Transform(Vec2.Zero) - off.Position(ms / MsPerT120)).Length, 0.02, $"@ {ms}");
        AssertReplayMatches(chart, r.Chart);
    }

    private sealed class FakeBinding(Func<double, object, object> apply) : IExpressionBinding
    {
        public object Apply(double ms, ITimeResolver time, object value) => apply(ms, value);
        public long Generation => 0;
    }

    // ================= 载体 =================

    [TestMethod]
    public void NoteWithOwnMotion_GoesToCarrier()
    {
        var (chart, line) = Create();
        line.Properties.Rotation.InitialValue = 15;
        var plain = new Note(NoteKind.Tap, TimeRef.Ms(1000));
        line.AddNote(plain);
        var moving = new Note(NoteKind.Tap, TimeRef.Ms(2000));
        moving.Properties.Position.SetAll([Kf(500, new Vec2(-3, 1)), Kf(2000, new Vec2(2, 0), new PresetEasing(EasingPreset.QuadOut))]);
        moving.Properties.Rotation.SetAll([Kf(500, 0.0), Kf(2000, 90.0)]);
        line.AddNote(moving);
        var hold = new Note(NoteKind.Hold, TimeRef.Ms(2500)) { HoldEnd = TimeRef.Ms(3200) };
        hold.Properties.Speed.InitialValue = 2; // Hold 速度倍率不为 1: 官谱表达不了 → 载体
        line.AddNote(hold);

        var r = Export(chart);
        Assert.AreEqual(1, r.Stats.InlineNotes);
        Assert.AreEqual(2, r.Stats.CarriedNotes);
        var main = r.Chart.JudgeLineList[0];
        Assert.HasCount(1, main.NotesAbove);
        var carriers = r.Chart.JudgeLineList.Skip(1).ToList();
        Assert.IsNotEmpty(carriers);
        foreach (var c in carriers)
        {
            Assert.IsTrue(c.JudgeLineDisappearEvents.All(e => e.Start == 0 && e.End == 0), "载体线透明");
            Assert.IsTrue(c.NotesAbove.Concat(c.NotesBelow).All(n => n.Type == 3 || n.Speed == 1));
        }
        AssertReplayMatches(chart, r.Chart);
    }

    [TestMethod]
    public void RealtimeMode_WithSpeedChange_SharesCarrierPerChord()
    {
        var (chart, line) = Create(mode: SpeedMode.Realtime);
        line.Properties.Speed.SetAll([Kf(0, 1.0), Kf(1500, 3.0, new PresetEasing(EasingPreset.SineInOut)), Kf(3000, 0.5)]);
        // 两组三押 + 一个单键
        foreach (double x in new[] { -3.0, 0, 3 })
        {
            var a = new Note(NoteKind.Tap, TimeRef.Ms(2000));
            a.Properties.Position.InitialValue = new Vec2(x, 0);
            line.AddNote(a);
            var b = new Note(NoteKind.Drag, TimeRef.Ms(3000));
            b.Properties.Position.InitialValue = new Vec2(x, 0);
            line.AddNote(b);
        }
        line.AddNote(new Note(NoteKind.Flick, TimeRef.Ms(3600)));

        var r = Export(chart);
        Assert.AreEqual(7, r.Stats.CarriersBeforeOptimization);
        Assert.AreEqual(3, r.Stats.CarriersAfterGrouping); // 同一时刻的多押共用一条载体
        Assert.IsLessThanOrEqualTo(3, r.Stats.CarrierLines);
        TestContext.WriteLine($"realtime: carriers {r.Stats.CarriersBeforeOptimization} → groups {r.Stats.CarriersAfterGrouping} → lines {r.Stats.CarrierLines}");
        AssertReplayMatches(chart, r.Chart);
    }

    [TestMethod]
    public void RealtimeMode_ConstantSpeed_StaysInline()
    {
        var (chart, line) = Create(mode: SpeedMode.Realtime);
        line.Properties.Speed.InitialValue = 1.5;
        line.AddNote(new Note(NoteKind.Tap, TimeRef.Ms(1000)));
        line.AddNote(new Note(NoteKind.Hold, TimeRef.Ms(1500)) { HoldEnd = TimeRef.Ms(2000) });
        var r = Export(chart);
        Assert.AreEqual(2, r.Stats.InlineNotes);
        Assert.AreEqual(0, r.Stats.CarrierLines);
        AssertReplayMatches(chart, r.Chart);
    }

    [TestMethod]
    public void LineLifetime_CutsNotes_UsesCarrierOnlyWhenVisible()
    {
        var (chart, line) = Create();
        line.Start = TimeRef.Ms(1000);
        line.Properties.Speed.InitialValue = 0.5;      // 慢: 1000ms 之前 note 已经在画面里
        line.AddNote(new Note(NoteKind.Tap, TimeRef.Ms(1500)));
        line.AddNote(new Note(NoteKind.Tap, TimeRef.Ms(5000))); // 线出现时还在画面外 → 可以直接放在线上
        line.Notes[1].Properties.Position.InitialValue = new Vec2(1, 0);
        var r = Export(chart);
        Assert.AreEqual(1, r.Stats.InlineNotes);
        Assert.AreEqual(1, r.Stats.CarriedNotes);
        var a = r.Chart.JudgeLineList[0].JudgeLineDisappearEvents;
        var off = new OfficialLineEvaluator(r.Chart.JudgeLineList[0]);
        Assert.AreEqual(0, off.Alpha(900 / MsPerT120), 1e-9);
        Assert.AreEqual(1, off.Alpha(1100 / MsPerT120), 1e-9);
        Assert.IsNotEmpty(a);
        AssertReplayMatches(chart, r.Chart);
    }

    [TestMethod]
    public void FakeNotes_OmitOrExportAsReal()
    {
        var (chart, line) = Create();
        line.AddNote(new Note(NoteKind.Tap, TimeRef.Ms(1000)));
        var fake = new Note(NoteKind.Tap, TimeRef.Ms(1200));
        fake.Properties.IsFake.InitialValue = true;
        line.AddNote(fake);

        var asReal = Export(chart);
        Assert.HasCount(2, asReal.Chart.JudgeLineList[0].NotesAbove);
        Assert.IsTrue(asReal.Warnings.Any(w => w.Contains("假 note")));

        var omit = Export(chart, new OfficialExportOptions { BpmMultiplier = 1, FakeNotes = FakeNoteMode.Omit });
        Assert.HasCount(1, omit.Chart.JudgeLineList[0].NotesAbove);
        Assert.AreEqual(1, omit.Stats.OmittedNotes);
    }

    // ================= 载体线优化 =================

    [TestMethod]
    public void CarrierOptimization_ReducesLineCount()
    {
        var chart = BuildDenseMotionChart(out int noteCount);

        var naive = Export(chart, new OfficialExportOptions { BpmMultiplier = 1, OptimizeCarriers = false });
        var optimized = Export(chart);
        TestContext.WriteLine($"{noteCount} 个自带运动的 note: 优化前载体线 {naive.Stats.CarrierLines} 条 (事件 {naive.Stats.EventCount}), " +
            $"合并相同运动后 {optimized.Stats.CarriersAfterGrouping} 组, 轮流复用后 {optimized.Stats.CarrierLines} 条 (事件 {optimized.Stats.EventCount})");

        Assert.AreEqual(noteCount, naive.Stats.CarrierLines);
        Assert.AreEqual(noteCount, optimized.Stats.CarriersBeforeOptimization);
        Assert.AreEqual(noteCount / 2, optimized.Stats.CarriersAfterGrouping, "同一拍的双押运动相同, 应合并");
        Assert.IsLessThanOrEqualTo(6, optimized.Stats.CarrierLines, "不重叠的载体应轮流复用");
        Assert.IsLessThan(naive.Stats.EventCount, optimized.Stats.EventCount);

        AssertReplayMatches(chart, naive.Chart);
        AssertReplayMatches(chart, optimized.Chart);
    }

    /// <summary>40 个从左侧飞入的 note (每拍一组双押), 同组的运动相同。</summary>
    private static Chart BuildDenseMotionChart(out int noteCount)
    {
        var (chart, line) = Create();
        chart.Duration = TimeRef.Ms(12000);
        line.Properties.Position.SetAll([Kf(0, new Vec2(0, -2)), Kf(12000, new Vec2(0, 0))]);
        noteCount = 0;
        for (int k = 0; k < 20; k++)
        {
            double hit = 1000 + k * 500;
            foreach (double side in new[] { -1.0, 1.0 })
            {
                var n = new Note(NoteKind.Tap, TimeRef.Ms(hit)) { AnchorMode = NoteAnchorMode.LandingPoint };
                // 从高处加速落到落点: 偏移只有 Y, 同一拍两侧的 note 运动相同, 用"偏移型"载体共用一条
                n.Properties.Position.SetAll([Kf(hit - 900, new Vec2(side * 2, 6), new PresetEasing(EasingPreset.CubicOut)), Kf(hit, new Vec2(side * 2, 0))]);
                line.AddNote(n);
                noteCount++;
            }
        }
        return chart;
    }

    [TestMethod]
    public void CarrierOptimization_FullCarriers_TakeTurns()
    {
        var (chart, line) = Create();
        chart.Duration = TimeRef.Ms(12000);
        int count = 0;
        for (int k = 0; k < 16; k++)
        {
            double hit = 1000 + k * 600;
            var n = new Note(k % 3 == 0 ? NoteKind.Hold : NoteKind.Tap, TimeRef.Ms(hit));
            if (k % 3 == 0) n.HoldEnd = TimeRef.Ms(hit + 300);
            n.Properties.Rotation.SetAll([Kf(hit - 800, -90.0), Kf(hit, 0.0, new PresetEasing(EasingPreset.QuadOut))]);
            n.Properties.Position.SetAll([Kf(hit - 800, new Vec2(5, 3)), Kf(hit, new Vec2(k - 8, 0))]);
            line.AddNote(n);
            count++;
        }
        var r = Export(chart);
        TestContext.WriteLine($"full carriers: {r.Stats.CarriersBeforeOptimization} → lines {r.Stats.CarrierLines}");
        Assert.AreEqual(count, r.Stats.CarriersAfterGrouping);
        Assert.IsLessThanOrEqualTo(4, r.Stats.CarrierLines);
        AssertReplayMatches(chart, r.Chart);

        // 同一条载体线上后面的 note 在轮到它们之前 floorPosition 远高于当前值
        foreach (var l in r.Chart.JudgeLineList.Skip(1))
        {
            var fps = l.NotesAbove.Concat(l.NotesBelow).OrderBy(n => n.Time).Select(n => n.FloorPosition).ToList();
            for (int i = 1; i < fps.Count; i++)
                Assert.IsGreaterThanOrEqualTo(fps[i - 1] + OfficialChartExporter.LevelGap - 1e-6, fps[i]);
        }
    }

    // ================= floorPosition =================

    [TestMethod]
    public void FloorPosition_MonotonicAndMatchesSpeedIntegral()
    {
        var (chart, line) = Create();
        line.Properties.Speed.SetAll([Kf(0, 1.0, new PresetEasing(EasingPreset.QuadInOut)), Kf(2000, 4.0, Easing.Hold), Kf(3000, 0.5), Kf(5000, 2.0)]);
        for (int k = 0; k < 40; k++) line.AddNote(new Note(NoteKind.Tap, TimeRef.Beat(0.5 + k * 0.25)));
        var r = Export(chart);
        var l = r.Chart.JudgeLineList[0];
        var ev = new SceneEvaluator(chart);
        double f0 = ev.SpeedIntegral(0, 0);
        var notes = l.NotesAbove.OrderBy(n => n.Time).ToList();
        Assert.HasCount(40, notes);
        for (int k = 0; k < notes.Count; k++)
        {
            double ms = notes[k].Time * MsPerT120;
            Assert.AreEqual(ev.SpeedIntegral(0, ms) - f0, notes[k].FloorPosition, 1e-3, $"note {k}");
            if (k > 0) Assert.IsGreaterThanOrEqualTo(notes[k - 1].FloorPosition, notes[k].FloorPosition);
        }
        // 速度事件首尾相接, 记录的 floorPosition 与积分一致
        for (int k = 1; k < l.SpeedEvents.Count; k++)
        {
            var prev = l.SpeedEvents[k - 1];
            Assert.AreEqual(prev.EndTime, l.SpeedEvents[k].StartTime);
            Assert.AreEqual(prev.FloorPosition!.Value + prev.Value * (prev.EndTime - prev.StartTime) * 1.875 / l.Bpm, l.SpeedEvents[k].FloorPosition!.Value, 1e-9);
        }
        TestContext.WriteLine($"speed events: {l.SpeedEvents.Count}");
        AssertReplayMatches(chart, r.Chart);
    }

    // ================= 进度与取消 =================

    [TestMethod]
    public void Progress_ReachesOne_AndCancellationThrows()
    {
        var chart = BuildDenseMotionChart(out _);
        var reports = new List<OfficialExportProgress>();
        OfficialChartExporter.Export(chart, null, new SyncProgress(reports.Add));
        Assert.IsNotEmpty(reports);
        Assert.AreEqual(1, reports[^1].Fraction);
        for (int i = 1; i < reports.Count; i++) Assert.IsGreaterThanOrEqualTo(reports[i - 1].Fraction, reports[i].Fraction);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsExactly<OperationCanceledException>(() => OfficialChartExporter.Export(chart, null, null, cts.Token));
    }

    private sealed class SyncProgress(Action<OfficialExportProgress> report) : IProgress<OfficialExportProgress>
    {
        public void Report(OfficialExportProgress value) => report(value);
    }

    // ================= 综合自检 =================

    [TestMethod]
    public void SelfCheck_MixedChart_ReplayMatchesPreview()
    {
        var chart = new Chart(150) { Duration = TimeRef.Ms(10000) };
        chart.Tempo.AddKeyframe(new TempoKeyframe(TimeRef.Beat(8), 100));
        var a = new JudgeLine { Name = "a", SpeedMode = SpeedMode.Integral };
        a.Properties.Position.SetAll([Kf(0, new Vec2(0, -3)), Kf(4000, new Vec2(2, 1), new PresetEasing(EasingPreset.CubicInOut)), Kf(8000, new Vec2(-2, -1))]);
        a.Properties.Rotation.SetAll([Kf(1000, 0.0, new PresetEasing(EasingPreset.SineInOut)), Kf(6000, -30.0)]);
        a.Properties.Speed.SetAll([Kf(0, 1.0), Kf(3000, 2.0, Easing.Hold), Kf(6000, 1.2)]);
        chart.AddLine(a);
        var b = new JudgeLine { Name = "b", SpeedMode = SpeedMode.Realtime };
        b.Properties.Position.InitialValue = new Vec2(0, 2);
        b.Properties.Rotation.InitialValue = 180;
        b.Properties.Speed.SetAll([Kf(2000, 1.0), Kf(5000, 2.5)]);
        chart.AddLine(b);
        chart.SetParent(b, a.Id);

        var rnd = new Random(7);
        for (int k = 0; k < 30; k++)
        {
            double beat = 2 + k * 0.5;
            var n = new Note((NoteKind)(1 + k % 4), TimeRef.Beat(beat));
            if (n.JudgedKind(chart.Time) == NoteKind.Hold) n.HoldEnd = TimeRef.Beat(beat + 0.75);
            n.Properties.Position.InitialValue = new Vec2(rnd.NextDouble() * 8 - 4, 0);
            if (k % 5 == 0) n.Properties.Speed.InitialValue = -1;
            if (k % 7 == 3) n.Properties.Position.SetAll([Kf(chart.Time.ToMs(TimeRef.Beat(beat - 2)), new Vec2(-4, 2)), Kf(chart.Time.ToMs(TimeRef.Beat(beat)), new Vec2(1, 0))]);
            (k % 2 == 0 ? a : b).AddNote(n);
        }

        // 实时模式线上的 Hold (线速变化 → 载体), 含从下方来的
        foreach (var (beat, ns) in new[] { (4.0, 1.0), (6.0, -1.0), (9.0, 2.0) })
        {
            var h = new Note(NoteKind.Hold, TimeRef.Beat(beat)) { HoldEnd = TimeRef.Beat(beat + 1.5) };
            h.Properties.Speed.InitialValue = ns;
            h.Properties.Position.InitialValue = new Vec2(-1, 0);
            b.AddNote(h);
        }

        var r = Export(chart, new OfficialExportOptions());
        Assert.IsTrue(r.Chart.JudgeLineList.Skip(2).Any(l => l.NotesBelow.Any(n => n.Type == 3)), "从下方来的 Hold 放在载体线的 notesBelow");
        TestContext.WriteLine($"lines {r.Stats.TotalLines}, inline {r.Stats.InlineNotes}, carried {r.Stats.CarriedNotes}, carrier lines {r.Stats.CarrierLines}, events {r.Stats.EventCount}");
        AssertReplayMatches(chart, r.Chart);
    }

    // ================= 翻转 (合法模式下的缩放 ±1) =================

    [TestMethod]
    public void LegalFlipX_MirrorsPositionX_KeepsRotation()
    {
        var (chart, line) = Create();
        line.Properties.Rotation.InitialValue = 30;
        line.Properties.Scale.InitialValue = new Vec2(-1, 1);
        var tap = new Note(NoteKind.Tap, TimeRef.Beat(4));
        tap.Properties.Position.InitialValue = new Vec2(0.9, 0); // positionX 1 → -1
        line.AddNote(tap);
        line.AddNote(new Note(NoteKind.Hold, TimeRef.Beat(6)) { HoldEnd = TimeRef.Beat(7) });

        var r = Export(chart);
        Assert.IsFalse(chart.IsIllegalMode);
        var l = r.Chart.JudgeLineList.Single();
        Assert.AreEqual(30, l.JudgeLineRotateEvents.Single().Start, 1e-9, "X 翻转不改角度");
        Assert.HasCount(2, l.NotesAbove);
        Assert.IsEmpty(l.NotesBelow);
        Assert.AreEqual(-1, l.NotesAbove[0].PositionX, 1e-9);
        Assert.AreEqual(0, r.Stats.CarrierLines);
        Assert.IsEmpty(r.Warnings);
        AssertReplayMatches(chart, r.Chart, holdTails: true);
    }

    [TestMethod]
    public void LegalFlipY_SwapsAboveAndBelow()
    {
        var (chart, line) = Create();
        line.Properties.Position.InitialValue = new Vec2(0, 1);
        line.Properties.Scale.InitialValue = new Vec2(1, -1);
        var tap = new Note(NoteKind.Tap, TimeRef.Beat(4));
        tap.Properties.Position.InitialValue = new Vec2(0.9, 0);
        line.AddNote(tap);
        var fromBelow = new Note(NoteKind.Drag, TimeRef.Beat(5));
        fromBelow.Properties.Speed.InitialValue = -1;
        line.AddNote(fromBelow);
        line.AddNote(new Note(NoteKind.Hold, TimeRef.Beat(6)) { HoldEnd = TimeRef.Beat(7) });

        var r = Export(chart);
        var l = r.Chart.JudgeLineList.Single();
        Assert.AreEqual(0, l.JudgeLineRotateEvents.Single().Start, 1e-9);
        CollectionAssert.AreEqual(new[] { 1, 3 }, l.NotesBelow.Select(n => n.Type).ToArray(), "原来在上方的 note 换到下方");
        CollectionAssert.AreEqual(new[] { 2 }, l.NotesAbove.Select(n => n.Type).ToArray(), "原来从下方来的换到上方");
        Assert.AreEqual(1, l.NotesBelow[0].PositionX, 1e-9, "Y 翻转不改横向位置");
        Assert.AreEqual(0, r.Stats.CarrierLines);
        AssertReplayMatches(chart, r.Chart, holdTails: true);
    }

    [TestMethod]
    public void LegalFlipBoth_MirrorsAndSwaps_SameAsRotating180()
    {
        var (chart, line) = Create();
        line.Properties.Rotation.InitialValue = 15;
        line.Properties.Scale.InitialValue = new Vec2(-1, -1);
        var tap = new Note(NoteKind.Tap, TimeRef.Beat(4));
        tap.Properties.Position.InitialValue = new Vec2(1.8, 0);
        line.AddNote(tap);
        line.AddNote(new Note(NoteKind.Hold, TimeRef.Beat(6)) { HoldEnd = TimeRef.Beat(7) });

        var r = Export(chart);
        var l = r.Chart.JudgeLineList.Single();
        Assert.IsEmpty(l.NotesAbove);
        Assert.AreEqual(-2, l.NotesBelow[0].PositionX, 1e-9);
        AssertReplayMatches(chart, r.Chart, holdTails: true);

        // 与角度 +180° 的线看起来一样
        var (rotChart, rotLine) = Create();
        rotLine.Properties.Rotation.InitialValue = 195;
        var t2 = new Note(NoteKind.Tap, TimeRef.Beat(4));
        t2.Properties.Position.InitialValue = new Vec2(1.8, 0);
        rotLine.AddNote(t2);
        var a = new SceneEvaluator(chart).Evaluate(1000);
        var b = new SceneEvaluator(rotChart).Evaluate(1000);
        var pa = Vector2.Transform(Vector2.Zero, a.NoteWorld(a.Notes.First(n => n.Kind == NoteKind.Tap)));
        var pb = Vector2.Transform(Vector2.Zero, b.NoteWorld(b.Notes[0]));
        Assert.AreEqual(0, (pa - pb).Length(), 1e-4);
    }

    [TestMethod]
    public void ParentFlip_MirrorsChildAndReversesItsRotation()
    {
        var (chart, parent) = Create();
        parent.Properties.Position.InitialValue = new Vec2(-1, 0.5);
        parent.Properties.Rotation.InitialValue = 20;
        parent.Properties.Scale.InitialValue = new Vec2(-1, 1);
        var child = new JudgeLine { Name = "child", SpeedMode = SpeedMode.Integral };
        child.Properties.Position.InitialValue = new Vec2(3, 1);
        child.Properties.Rotation.SetAll([Kf(0, 10.0), Kf(3000, 40.0)]);
        chart.AddLine(child);
        chart.SetParent(child, parent.Id);
        var tap = new Note(NoteKind.Tap, TimeRef.Beat(5));
        tap.Properties.Position.InitialValue = new Vec2(0.9, 0);
        child.AddNote(tap);
        var hold = new Note(NoteKind.Hold, TimeRef.Beat(8)) { HoldEnd = TimeRef.Beat(9) };
        hold.Properties.Position.InitialValue = new Vec2(-1.8, 0);
        child.AddNote(hold);

        var r = Export(chart);
        Assert.AreEqual(0, r.Stats.CarrierLines, "静态的翻转不需要载体");
        var l = r.Chart.JudgeLineList[1];
        Assert.AreEqual(-1, l.NotesAbove.Single(n => n.Type == 1).PositionX, 1e-9, "父线 X 翻转 → 子线上的 note 镜像");
        // 角度: 父线 20° + (父线镜像 → 子线角度取反) -10° = 10°
        var off = new OfficialLineEvaluator(l);
        Assert.AreEqual(10, off.Rotation(0), 1e-6);
        var ev = new SceneEvaluator(chart);
        for (double ms = 0; ms < 4000; ms += 37)
        {
            var w = ev.LineWorldAt(1, ms);
            Assert.AreEqual(0, (new Vec2(w.M31, w.M32) - off.Position(ms / MsPerT120)).Length, 0.02, $"@ {ms}");
        }
        AssertReplayMatches(chart, r.Chart, holdTails: true);
    }

    [TestMethod]
    public void TimeVaryingFlip_NotesOnScreenUseCarriers_OthersInlineAtHitTimeState()
    {
        var (chart, line) = Create();
        // 2 秒时 X 翻转, 4 秒时 Y 翻转 (定格关键帧)
        line.Properties.Scale.SetAll([Kf(2000, new Vec2(-1, 1), Easing.Hold), Kf(4000, new Vec2(-1, -1), Easing.Hold)]);
        line.Properties.Scale.Insert(0, Kf(0, new Vec2(1, 1), Easing.Hold));
        var early = new Note(NoteKind.Tap, TimeRef.Ms(1000)); // 翻转前打击
        early.Properties.Position.InitialValue = new Vec2(0.9, 0);
        line.AddNote(early);
        var crossing = new Note(NoteKind.Tap, TimeRef.Ms(2343.75)); // 翻转时已在画面上
        crossing.Properties.Position.InitialValue = new Vec2(2.7, 0);
        line.AddNote(crossing);
        var holdAcross = new Note(NoteKind.Hold, TimeRef.Ms(3500)) { HoldEnd = TimeRef.Ms(4593.75) }; // 按住期间 Y 翻转
        holdAcross.Properties.Position.InitialValue = new Vec2(-1.8, 0);
        line.AddNote(holdAcross);
        var late = new Note(NoteKind.Tap, TimeRef.Ms(7500)); // 4 秒时还远在画面外
        late.Properties.Position.InitialValue = new Vec2(0.9, 0);
        line.AddNote(late);

        var r = Export(chart);
        var main = r.Chart.JudgeLineList[0];
        Assert.AreEqual(1, main.NotesAbove.Single(n => n.Time == Math.Round(1000 / MsPerT120)).PositionX, 1e-9, "翻转前打击: 不镜像");
        var lateOfficial = main.NotesBelow.Single(n => n.Time == Math.Round(7500 / MsPerT120));
        Assert.AreEqual(-1, lateOfficial.PositionX, 1e-9, "打击时 X、Y 都翻转了: 镜像且在下方");
        Assert.IsGreaterThanOrEqualTo(1, r.Stats.CarrierLines, "翻转时在画面上的 note 用载体线");
        AssertReplayMatches(chart, r.Chart, holdTails: true);
    }

    [TestMethod]
    public void IllegalMode_FlipOnlyScale_IsStillRigid()
    {
        var (chart, line) = Create();
        chart.IsIllegalMode = true;
        line.Properties.Scale.InitialValue = new Vec2(1, -1);
        line.AddNote(new Note(NoteKind.Tap, TimeRef.Beat(4)));
        var r = Export(chart);
        Assert.IsEmpty(r.Warnings, "只有翻转的缩放能精确导出");
        Assert.HasCount(1, r.Chart.JudgeLineList[0].NotesBelow);
        AssertReplayMatches(chart, r.Chart);
    }

    [TestMethod]
    public void LegalMode_NonSignScaleData_ExportsAsSign()
    {
        var (chart, line) = Create();
        line.Properties.Scale.InitialValue = new Vec2(0.5, -2); // 从非法模式切回来的数据: 按正负号当作 (1, -1)
        var tap = new Note(NoteKind.Tap, TimeRef.Beat(4));
        tap.Properties.Position.InitialValue = new Vec2(0.9, 0);
        line.AddNote(tap);
        var r = Export(chart);
        var l = r.Chart.JudgeLineList.Single();
        Assert.AreEqual(1, l.NotesBelow.Single().PositionX, 1e-9);
        Assert.IsEmpty(r.Warnings);
        AssertReplayMatches(chart, r.Chart);
    }

    // ================= 实时模式的 Hold 尾部 =================

    /// <summary>实时线, 线速在 Hold 可见时变化 (含 Hold 按住期间), 有从下方来的 Hold 和速度倍率不为 1 的 Hold。</summary>
    private static Chart RealtimeHoldChart(HoldTailMode tail, bool illegal = false)
    {
        var (chart, line) = Create(mode: SpeedMode.Realtime);
        chart.IsIllegalMode = illegal;
        line.HoldTail = tail;
        line.Properties.Speed.SetAll([Kf(0, 1.0), Kf(1000, 1.0), Kf(2500, 3.0, new PresetEasing(EasingPreset.SineInOut)), Kf(4000, 0.8), Kf(6000, 1.6)]);
        foreach (var (hit, end, x, ns) in new[] { (2000.0, 3000.0, -3.0, 1.0), (2375, 2875, 2, -1), (3500, 4500, 0, 1.5), (5000, 6500, -1, 1) })
        {
            var h = new Note(NoteKind.Hold, TimeRef.Ms(hit)) { HoldEnd = TimeRef.Ms(end) };
            h.Properties.Position.InitialValue = new Vec2(x, 0);
            h.Properties.Speed.InitialValue = ns;
            line.AddNote(h);
        }
        line.AddNote(new Note(NoteKind.Tap, TimeRef.Ms(3000)));
        return chart;
    }

    [TestMethod]
    public void RealtimeFixedHoldTails_CarrierExportMatchesPreview_IncludingTails()
    {
        var chart = RealtimeHoldChart(HoldTailMode.Fixed);
        var r = Export(chart);
        Assert.AreEqual(0, r.Stats.BakedHoldTails);
        Assert.IsFalse(r.Warnings.Any(w => w.Contains("Hold 尾部")), string.Join("\n", r.Warnings));
        // 预览 (不变) 的 Hold 头和尾都与官谱回放一致: 打击前长度固定, 按住期间剩下的部分按线的当前速度消耗
        AssertReplayMatches(chart, r.Chart, holdTails: true);
        AssertHoldLengthsMatch(chart, r.Chart);
        AssertHoldsMatchThroughout(chart, r.Chart);
    }

    /// <summary>
    /// 实时线 (不变) 上官谱常用的两种 Hold: 打击后线速爆掉的长 Hold (按住时看起来几乎不变, 然后一下子消失),
    /// 和打击时刻线速极大的 1 刻 Hold (下落时很长, 碰到线就消失)。导出后打击前、按住期间都与预览一致。
    /// note 速度 1 可以直接放在线上, 1.5 要用载体线, -1 从下方来。
    /// </summary>
    [TestMethod]
    [DataRow(1.0)]
    [DataRow(1.5)]
    [DataRow(-1.0)]
    public void RealtimeFixedHoldTails_SpeedSpikes_ExportMatchesPreview(double noteSpeed)
    {
        var (chart, line) = Create(mode: SpeedMode.Realtime);
        line.Properties.Position.InitialValue = new Vec2(0, noteSpeed < 0 ? 3 : -3);
        // 打击前线速有变化 (实时模式: 头按当前线速走); 2000ms 爆到 300 只维持 1 刻; 2900ms 起爆到 200
        line.Properties.Speed.SetAll([Kf(0, 1.5), Kf(600, 1.0, Easing.Hold), Kf(2000, 300.0, Easing.Hold),
            Kf(2000 + MsPerT120, 1.0, Easing.Hold), Kf(2900, 200.0, Easing.Hold)]);
        foreach (var (hit, end, x) in new[] { (1000.0, 3000.0, -3.0), (2000, 2000 + MsPerT120, 2) })
        {
            var h = new Note(NoteKind.Hold, TimeRef.Ms(hit)) { HoldEnd = TimeRef.Ms(end) };
            h.Properties.Position.InitialValue = new Vec2(x, 0);
            h.Properties.Speed.InitialValue = noteSpeed;
            line.AddNote(h);
        }
        var ev = new SceneEvaluator(chart);
        // 预览本身: 1 刻 Hold 下落时长度 = |note 速度| × 300 × 1 刻; 长 Hold 在 2900ms 时还剩 |note 速度| × 200 × 0.1
        Assert.IsTrue(ev.TryEvaluateNote(0, 1, 1900, out var tick));
        Assert.AreEqual(Math.Abs(noteSpeed) * SceneMetrics.FlowPerSecond * 300 * MsPerT120 / 1000, tick.HoldLength, 1e-6);
        Assert.IsTrue(ev.TryEvaluateNote(0, 0, 2900, out var held));
        Assert.AreEqual(Math.Abs(noteSpeed) * SceneMetrics.FlowPerSecond * 20, held.HoldLength, 1e-6);

        var r = Export(chart);
        TestContext.WriteLine($"inline {r.Stats.InlineNotes}, carried {r.Stats.CarriedNotes}");
        if (noteSpeed == 1.5) Assert.AreEqual(2, r.Stats.CarriedNotes);
        var holds = r.Chart.JudgeLineList.SelectMany(l => l.NotesAbove.Concat(l.NotesBelow)).Where(n => n.Type == 3).ToList();
        Assert.HasCount(2, holds);
        AssertHoldsMatchThroughout(chart, r.Chart);
    }

    /// <summary>积分线, 线速在 Hold 按住期间变化: 官谱回放的 Hold 尾 (结束时刻的 floorPosition) 与预览一致。</summary>
    [TestMethod]
    public void IntegralLine_SpeedChangesWhileHeld_EvaluatorMatchesPreview()
    {
        var (chart, line) = Create(mode: SpeedMode.Integral);
        line.Properties.Speed.SetAll([Kf(0, 1.0), Kf(2000, 1.0), Kf(3000, 3.0)]);
        line.AddNote(new Note(NoteKind.Hold, TimeRef.Ms(1500)) { HoldEnd = TimeRef.Ms(3000) });
        var r = Export(chart);
        Assert.AreEqual(1, r.Stats.InlineNotes);
        var n = r.Chart.JudgeLineList[0].NotesAbove.Single();
        Assert.AreEqual(1, n.Speed, 1e-6, "Hold 的 speed 写打击时刻的线速 (不起作用)");
        var off = new OfficialLineEvaluator(r.Chart.JudgeLineList[0]);
        var ev = new SceneEvaluator(chart);
        foreach (double ms in new[] { 500.0, 1200, 1700, 2200, 2600, 2950 })
        {
            Assert.IsTrue(ev.TryEvaluateNote(0, 0, ms, out var st));
            Assert.IsTrue(off.TryEvaluateNote(n, true, ms / MsPerT120, out var h, out var tl));
            Assert.AreEqual(st.HoldLength, (tl - h).Length, 0.01, $"{ms}ms");
            Assert.AreEqual(st.LineWorld.Transform(st.Natural).Y, h.Y, 0.01, $"{ms}ms 头");
        }
        // 2200ms: 剩下 = ∫[2200, 3000] 线速 = (1.4 + 3) / 2 × 0.8 = 1.76 (按整段的平均速度 2.5 / 1.5 匀速缩短会是 1.33)
        Assert.IsTrue(ev.TryEvaluateNote(0, 0, 2200, out var at));
        Assert.AreEqual(SceneMetrics.FlowPerSecond * 1.76, at.HoldLength, 1e-9);
        Assert.IsFalse(off.TryEvaluateNote(n, true, 3000 / MsPerT120, out _, out _), "结束时刻消失");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void RealtimeVaryingHoldTails_WarnsAndExportsAsFixed(bool illegal)
    {
        var varying = RealtimeHoldChart(HoldTailMode.Varying, illegal);
        var r = Export(varying);
        Assert.AreEqual(4, r.Stats.BakedHoldTails, "4 个 Hold 的长度在画面上都会变");
        Assert.AreEqual(4, r.Stats.VisiblyDifferentHoldTails);
        var warning = r.Warnings.Single(w => w.Contains("Hold 尾部"));
        StringAssert.Contains(warning, "画面上看得出来");
        StringAssert.Contains(warning, "判定线 L ");
        StringAssert.Contains(warning, "4 个 Hold");
        TestContext.WriteLine(warning);

        // 导出结果与"不变"完全相同
        var fixedChart = RealtimeHoldChart(HoldTailMode.Fixed, illegal);
        Assert.AreEqual(OfficialChartExporter.ToJson(Export(fixedChart).Chart), OfficialChartExporter.ToJson(r.Chart));
        AssertReplayMatches(fixedChart, r.Chart, holdTails: true);
    }

    [TestMethod]
    public void VaryingHoldTails_NoVisibleDifference_NoWarning()
    {
        // 实时、线速恒定: 两种设置一样
        var (chart, line) = Create(mode: SpeedMode.Realtime);
        line.HoldTail = HoldTailMode.Varying;
        line.Properties.Speed.InitialValue = 1.5;
        line.AddNote(new Note(NoteKind.Hold, TimeRef.Ms(1500)) { HoldEnd = TimeRef.Ms(2000) });
        var r = Export(chart);
        Assert.AreEqual(0, r.Stats.BakedHoldTails);
        Assert.IsEmpty(r.Warnings);

        // 线速只在 Hold 出现之前变 (那时 Hold 远在画面外)
        line.Properties.Speed.SetAll([Kf(0, 1.0), Kf(200, 2.0)]);
        line.RemoveNote(line.Notes[0]);
        line.AddNote(new Note(NoteKind.Hold, TimeRef.Ms(5000)) { HoldEnd = TimeRef.Ms(5500) });
        r = Export(chart);
        Assert.AreEqual(0, r.Stats.BakedHoldTails);
        Assert.IsEmpty(r.Warnings);
        Assert.AreEqual(1, r.Stats.InlineNotes, "直接放在线上");
        Assert.AreEqual(2, r.Chart.JudgeLineList[0].NotesAbove.Single().Speed, 1e-9, "Hold 的 speed = 打击时刻的线速");
        AssertReplayMatches(chart, r.Chart, holdTails: true);

        // 积分模式: 设置不起作用
        var (ic, il) = Create(mode: SpeedMode.Integral);
        il.HoldTail = HoldTailMode.Varying;
        il.Properties.Speed.SetAll([Kf(0, 1.0), Kf(3000, 3.0)]);
        il.AddNote(new Note(NoteKind.Hold, TimeRef.Ms(1500)) { HoldEnd = TimeRef.Ms(2000) });
        r = Export(ic);
        Assert.AreEqual(0, r.Stats.BakedHoldTails);
        Assert.IsEmpty(r.Warnings);
    }

    [TestMethod]
    public void VaryingHoldTails_WarningListsOnlyAffectedLines()
    {
        var chart = RealtimeHoldChart(HoldTailMode.Varying);
        chart.Lines[0].Name = "甲";
        var still = new JudgeLine { Name = "乙", SpeedMode = SpeedMode.Realtime, HoldTail = HoldTailMode.Varying }; // 线速恒定: 不受影响
        still.AddNote(new Note(NoteKind.Hold, TimeRef.Ms(1000)) { HoldEnd = TimeRef.Ms(1500) });
        chart.AddLine(still);
        var unnamed = new JudgeLine { SpeedMode = SpeedMode.Realtime, HoldTail = HoldTailMode.Varying };
        unnamed.Properties.Speed.SetAll([Kf(0, 1.0), Kf(2000, 2.0)]);
        unnamed.AddNote(new Note(NoteKind.Hold, TimeRef.Ms(1500)) { HoldEnd = TimeRef.Ms(2500) });
        chart.AddLine(unnamed);
        var r = Export(chart);
        foreach (var w in r.Warnings) TestContext.WriteLine(w);
        // 两级分开提示, 各自列出判定线:
        // 甲的 Hold 露在画面里的部分就不同; #3 的 Hold 打击前和按住的前一半, 尾巴在两种设置下都伸出画面上沿,
        // 露出来的部分一样, 只有整条长度 (贴图拉伸) 不同
        var visible = r.Warnings.Single(w => w.Contains("画面上看得出来"));
        StringAssert.Contains(visible, "判定线 甲 ");
        StringAssert.Contains(visible, "4 个 Hold");
        var stretch = r.Warnings.Single(w => w.Contains("只有贴图拉伸不同"));
        StringAssert.Contains(stretch, "判定线 #3 ");
        StringAssert.Contains(stretch, "1 个 Hold");
        Assert.HasCount(2, r.Warnings.Where(w => w.Contains("Hold 尾部")));
        Assert.IsFalse(r.Warnings.Any(w => w.Contains("乙")));
        Assert.AreEqual(4, r.Stats.VisiblyDifferentHoldTails);
        Assert.AreEqual(1, r.Stats.StretchOnlyHoldTails);
        Assert.AreEqual(5, r.Stats.BakedHoldTails);
    }

    [TestMethod]
    public void VaryingHoldTails_StretchOnly_WhenTheVisiblePartIsTheSame()
    {
        // 线在画面下沿, 线速 1 → 2 (2000~2600ms); 很长的 Hold 3000~8000ms: 线速变化的这段时间里头在画面上,
        // 两种设置下尾巴都远在画面上沿之外, 露出来的部分一样; 之后线速恒定, 两种设置一样
        var (chart, line) = Create(mode: SpeedMode.Realtime);
        line.HoldTail = HoldTailMode.Varying;
        line.Properties.Position.InitialValue = new Vec2(0, -4.4);
        line.Properties.Speed.SetAll([Kf(2000, 1.0), Kf(2600, 2.0)]);
        line.AddNote(new Note(NoteKind.Hold, TimeRef.Ms(3000)) { HoldEnd = TimeRef.Ms(8000) });
        var ev = new SceneEvaluator(chart);
        Assert.IsTrue(ev.TryEvaluateNote(0, 0, 2300, out var st));
        Assert.IsLessThan(4.5, st.LineWorld.Transform(st.Natural).Y, "头在画面里");
        var r = Export(chart);
        Assert.AreEqual(0, r.Stats.VisiblyDifferentHoldTails);
        Assert.AreEqual(1, r.Stats.StretchOnlyHoldTails);
        var warning = r.Warnings.Single(w => w.Contains("Hold 尾部"));
        StringAssert.Contains(warning, "只有贴图拉伸不同");
        TestContext.WriteLine(warning);

        // 头不在画面里的时候才不同: 不算
        line.Properties.Speed.SetAll([Kf(0, 1.0), Kf(300, 2.0)]);
        r = Export(chart);
        Assert.AreEqual(0, r.Stats.BakedHoldTails);
        Assert.IsEmpty(r.Warnings);
    }

    /// <summary>
    /// 第一条线上每个 Hold, 逐 1/3 刻比较: 头在画面里时官谱回放里头的位置、身体长度 (整条, 伸出画面的部分也算; 按相对误差比较)
    /// 都与预览一致; 结束后官谱里也消失。Hold 的打击和结束时刻要在官谱刻度上。
    /// </summary>
    private static void AssertHoldsMatchThroughout(Chart chart, OfficialChart official)
    {
        var ev = new SceneEvaluator(chart);
        var evals = official.JudgeLineList.Select(l => new OfficialLineEvaluator(l)).ToList();
        double msPerT = 1875.0 / official.JudgeLineList[0].Bpm;
        int compared = 0;
        for (int j = 0; j < chart.Lines[0].Notes.Count; j++)
        {
            var (hit, end, hold, _) = ev.NoteTiming(0, j);
            if (!hold) continue;
            var found = evals.Zip(official.JudgeLineList)
                .SelectMany(p => p.Second.NotesAbove.Select(n => (p.First, n, true)).Concat(p.Second.NotesBelow.Select(n => (p.First, n, false))))
                .Where(m => m.n.Type == 3 && Math.Abs(m.n.Time * msPerT - hit) < 1e-6 && Math.Abs((m.n.Time + m.n.HoldTime) * msPerT - end) < 1e-6)
                .ToList();
            Assert.IsNotEmpty(found, $"Hold {j} 没有导出");
            for (double ms = Math.Max(0, hit - 1500); ms < end + 50; ms += msPerT / 3)
            {
                if (Math.Abs(ms - hit) < 0.01 || Math.Abs(ms - end) < 0.01) continue;
                bool shown = ev.TryEvaluateNote(0, j, ms, out var st);
                var replay = found.Select(m => (Ok: m.First.TryEvaluateNote(m.n, m.Item3, ms / msPerT, out var h, out var tl), H: h, Tl: tl)).Where(x => x.Ok).ToList();
                if (!shown)
                {
                    Assert.IsEmpty(replay, $"Hold {j} @ {ms:0.###}ms: 预览已消失, 官谱里还在");
                    continue;
                }
                var head = st.LineWorld.Transform(st.Natural);
                if (!OnScreen(head)) continue; // 载体线不在画面上时停在画面外
                // 载体线上同组的 Hold 可能有好几个, 找头的位置对得上的那个
                Assert.IsTrue(replay.Any(x => (x.H - head).Length < 0.02 && Math.Abs((x.Tl - x.H).Length - st.HoldLength) <= 0.02 + 1e-4 * st.HoldLength),
                    $"Hold {j} @ {ms:0.###}ms: 预览 头 {head} 长 {st.HoldLength:0.####}; 官谱 {string.Join(", ", replay.Select(x => $"头 {x.H} 长 {(x.Tl - x.H).Length:0.####}"))}");
                compared++;
            }
        }
        Assert.IsGreaterThan(20, compared);
    }

    /// <summary>第一条线上每个 Hold 在画面上时, 预览的身体长度与官谱回放一致 (打击/结束附近不比较)。</summary>
    private static void AssertHoldLengthsMatch(Chart chart, OfficialChart official)
    {
        var ev = new SceneEvaluator(chart);
        var evals = official.JudgeLineList.Select(l => new OfficialLineEvaluator(l)).ToList();
        double secPerT = 1.875 / official.JudgeLineList[0].Bpm;
        int compared = 0;
        for (int j = 0; j < chart.Lines[0].Notes.Count; j++)
        {
            var (hit, end, hold, _) = ev.NoteTiming(0, j);
            if (!hold) continue;
            var matches = new List<(OfficialLineEvaluator E, OfficialNote N, bool Above)>();
            for (int li = 0; li < evals.Count; li++)
            {
                var l = official.JudgeLineList[li];
                foreach (var (n, above) in l.NotesAbove.Select(n => (n, true)).Concat(l.NotesBelow.Select(n => (n, false))))
                    if (n.Type == 3 && Math.Abs(n.Time * secPerT * 1000 - hit) <= secPerT * 1000) matches.Add((evals[li], n, above));
            }
            for (double ms = 0; ms < end; ms += 23.1)
            {
                if (Math.Abs(ms - hit) < 50 || end - ms < 50) continue;
                Assert.IsTrue(ev.TryEvaluateNote(0, j, ms, out var st));
                if (!OnScreen(st.World.Transform(Vec2.Zero))) continue;
                double t = ms / 1000 / secPerT;
                var lengths = new List<double>();
                foreach (var m in matches)
                    if (m.E.TryEvaluateNote(m.N, m.Above, t, out var h, out var tl)) lengths.Add((tl - h).Length);
                Assert.IsTrue(lengths.Any(len => Math.Abs(len - st.HoldLength) < 0.05),
                    $"Hold {j} @ {ms:0.#}ms: 预览长度 {st.HoldLength:0.###}, 官谱 {string.Join(", ", lengths.Select(len => len.ToString("0.###")))}");
                compared++;
            }
        }
        Assert.IsGreaterThan(20, compared);
    }

    /// <summary>
    /// 自检: 在许多时刻, 预览里画面内的每个 note 都能在官谱回放里找到位置相同的 note, 反之亦然。
    /// 打击时刻附近 (官谱时间取整) 不比较。
    /// </summary>
    /// <param name="holdTails">同时比较 Hold 尾巴的位置 (身体朝向)。</param>
    private void AssertReplayMatches(Chart chart, OfficialChart official, double tolerance = 0.08, bool holdTails = false)
    {
        var ev = new SceneEvaluator(chart);
        var evals = official.JudgeLineList.Select(l => new OfficialLineEvaluator(l)).ToList();
        double secPerT = 1.875 / official.JudgeLineList[0].Bpm;
        var hitTimes = new List<double>();
        for (int i = 0; i < chart.Lines.Count; i++)
            for (int j = 0; j < chart.Lines[i].Notes.Count; j++)
            {
                var (hit, end, hold, _) = ev.NoteTiming(i, j);
                hitTimes.Add(hit);
                if (hold) hitTimes.Add(end);
            }
        double endMs = Math.Max(chart.Time.ToMs(chart.Duration), hitTimes.DefaultIfEmpty(0).Max());
        int compared = 0;
        for (double ms = 3; ms < endMs; ms += 13.7)
        {
            if (hitTimes.Any(h => Math.Abs(h - ms) < secPerT * 1000 * 1.5)) continue;
            double t = ms / 1000 / secPerT;
            var frame = ev.Evaluate(ms);
            var expected = frame.Notes.Select(n => ToVec(Vector2.Transform(Vector2.Zero, frame.NoteWorld(n)))).ToList();
            var actual = new List<Vec2>();
            for (int li = 0; li < evals.Count; li++)
            {
                var l = official.JudgeLineList[li];
                foreach (var n in l.NotesAbove)
                    if (evals[li].TryEvaluateNote(n, true, t, out var h, out _)) actual.Add(h);
                foreach (var n in l.NotesBelow)
                    if (evals[li].TryEvaluateNote(n, false, t, out var h, out _)) actual.Add(h);
            }
            foreach (var p in expected.Where(p => OnScreen(p)))
                Assert.IsTrue(actual.Any(q => (q - p).Length < tolerance), $"{ms:0.#}ms: 预览中 {p} 处的 note 在官谱里没有对应 (最近 {Nearest(actual, p):0.###})");
            if (holdTails)
            {
                var expectedTails = frame.Notes.Where(n => (n.Flags & NoteVisualFlags.Hold) != 0 && n.HoldLength > 0.05f)
                    .Select(n => ToVec(Vector2.Transform(new Vector2(0, n.HoldLength), frame.NoteWorld(n)))).ToList();
                var actualTails = new List<Vec2>();
                for (int li = 0; li < evals.Count; li++)
                {
                    var l = official.JudgeLineList[li];
                    foreach (var (n, above) in l.NotesAbove.Select(n => (n, true)).Concat(l.NotesBelow.Select(n => (n, false))))
                        if (n.Type == 3 && evals[li].TryEvaluateNote(n, above, t, out _, out var tl)) actualTails.Add(tl);
                }
                foreach (var p in expectedTails.Where(p => OnScreen(p)))
                    Assert.IsTrue(actualTails.Any(q => (q - p).Length < tolerance * 2), $"{ms:0.#}ms: 预览中 Hold 尾巴 {p} 在官谱里没有对应 (最近 {Nearest(actualTails, p):0.###})");
            }
            foreach (var p in actual.Where(p => OnScreen(p)))
                Assert.IsTrue(expected.Any(q => (q - p).Length < tolerance), $"{ms:0.#}ms: 官谱 {p} 处多出一个 note (最近 {Nearest(expected, p):0.###})");
            compared += expected.Count(p => OnScreen(p));
        }
        Assert.IsGreaterThan(0, compared, "自检没有比较到任何 note");
    }

    private static double Nearest(List<Vec2> list, Vec2 p) => list.Count == 0 ? double.NaN : list.Min(q => (q - p).Length);

    private static bool OnScreen(Vec2 p) => Math.Abs(p.X) < 7.9 && Math.Abs(p.Y) < 4.4;

    private static Vec2 ToVec(Vector2 v) => new(v.X, v.Y);
}
