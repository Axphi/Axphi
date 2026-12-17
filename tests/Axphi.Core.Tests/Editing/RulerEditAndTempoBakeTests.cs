using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests.Editing;

/// <summary>修改派生尺子 (<see cref="EditRulerCommand"/>) 和 BPM 曲线烘焙 (<see cref="TempoBake"/>)。120 BPM: 1 拍 = 500ms。</summary>
[TestClass]
public sealed class RulerEditAndTempoBakeTests
{
    private static readonly RulerId R1 = new("R1");

    /// <summary>第 4~8 拍 (第 2 小节) 每拍 3 等分: 12 格。</summary>
    private static Chart NewChart()
    {
        var chart = new Chart(120);
        chart.AddLine(new JudgeLine());
        return chart;
    }

    private static (Chart Chart, UndoStack Undo, Ruler Ruler) Triplets()
    {
        var chart = NewChart();
        var undo = new UndoStack();
        var r = new Ruler { Id = R1, Start = TimeRef.Beat(4), End = TimeRef.Beat(8), DivisionsPerBeat = 3, Beats = 4 };
        undo.Execute(new AddRulersCommand(chart.Rulers, [r], "变成三连音"));
        return (chart, undo, r);
    }

    // ================= 修改尺子 =================

    [TestMethod]
    public void ChangeDivision_ReferencesKeepTheirPosition_OneUndoStep()
    {
        var (chart, undo, r) = Triplets();
        var line = chart.Lines[0];
        var onShared = new Note(NoteKind.Tap, new TimeRef(R1, 6));   // 第 6 拍: 改成 6 等分后是第 12 格
        var onTriplet = new Note(NoteKind.Tap, new TimeRef(R1, 1));  // 第 4⅓ 拍: 6 等分里是第 2 格
        var key = new Keyframe<double>(new TimeRef(R1, 2), 10);      // 第 4⅔ 拍
        line.AddNote(onShared);
        line.AddNote(onTriplet);
        line.Properties.Rotation.Add(key);
        double ms1 = chart.Rulers.ToMs(onTriplet.HitTime), msKey = chart.Rulers.ToMs(key.Time);

        // 3 → 6: 所有原来的刻度在新尺子上都有
        undo.Execute(new EditRulerCommand(chart, r with { DivisionsPerBeat = 6 }, "改等分"));
        Assert.AreEqual(24, chart.Rulers.Find(R1)!.Segments);
        Assert.AreEqual(new TimeRef(R1, 12), onShared.HitTime);
        Assert.AreEqual(new TimeRef(R1, 2), onTriplet.HitTime);
        Assert.AreEqual(ms1, chart.Rulers.ToMs(onTriplet.HitTime), 1e-9);
        var newKey = line.Properties.Rotation.Keyframes.Single();
        Assert.AreEqual(new TimeRef(R1, 4), newKey.Time);
        Assert.AreEqual(msKey, chart.Rulers.ToMs(newKey.Time), 1e-9);

        undo.Undo();
        Assert.AreEqual(12, chart.Rulers.Find(R1)!.Segments);
        Assert.AreEqual(new TimeRef(R1, 1), onTriplet.HitTime);
        Assert.AreSame(key, line.Properties.Rotation.Keyframes.Single());
    }

    [TestMethod]
    public void ChangeDivision_NoMatchingTick_MovesToBeatAtSamePosition()
    {
        var (chart, undo, r) = Triplets();
        var line = chart.Lines[0];
        var note = new Note(NoteKind.Hold, new TimeRef(R1, 1)) { HoldEnd = new TimeRef(R1, 3) }; // 4⅓ .. 5 拍
        line.AddNote(note);
        double hit = chart.Rulers.ToMs(note.HitTime);

        var cmd = new EditRulerCommand(chart, r with { DivisionsPerBeat = 4 }, "改等分");
        undo.Execute(cmd);
        Assert.AreEqual(RulerId.Beat, note.HitTime.Ruler, "4 等分里没有 ⅓ 拍: 改挂在拍子上");
        Assert.AreEqual(hit, chart.Rulers.ToMs(note.HitTime), 1e-6);
        Assert.AreEqual(new TimeRef(R1, 4), note.HoldEnd, "第 5 拍在 4 等分里也有刻度");
        Assert.AreEqual(1, cmd.MovedReferences);
    }

    [TestMethod]
    public void MoveStart_ShiftsTicks_OutsideGoesToBeat_DependentsAndLinesFollow()
    {
        var (chart, undo, r) = Triplets();
        var line = chart.Lines[0];
        var inside = new Note(NoteKind.Tap, new TimeRef(R1, 9));     // 第 7 拍
        var cut = new Note(NoteKind.Tap, new TimeRef(R1, 1));        // 第 4⅓ 拍: 起点移到第 6 拍后在尺子外面
        line.AddNote(inside);
        line.AddNote(cut);
        line.Start = new TimeRef(R1, 9);
        var nested = new Ruler { Id = new RulerId("R2"), Start = new TimeRef(R1, 6), End = new TimeRef(R1, 9), DivisionsPerBeat = 5, Beats = 1 };
        undo.Execute(new AddRulersCommand(chart.Rulers, [nested], "嵌套"));
        double nestedStart = chart.Rulers.ToMs(nested.Start), cutMs = chart.Rulers.ToMs(cut.HitTime);

        // 起点 4 → 6 (第 6~8 拍, 每拍 3 等分 = 6 格)
        undo.Execute(new EditRulerCommand(chart, r with { Start = TimeRef.Beat(6), Beats = 2 }, "改范围"));
        Assert.AreEqual(new TimeRef(R1, 3), inside.HitTime);
        Assert.AreEqual(7, chart.Rulers.ToBeat(inside.HitTime), 1e-9);
        Assert.AreEqual(RulerId.Beat, cut.HitTime.Ruler);
        Assert.AreEqual(cutMs, chart.Rulers.ToMs(cut.HitTime), 1e-6);
        Assert.AreEqual(new TimeRef(R1, 3), line.Start);
        var n2 = chart.Rulers.Find(nested.Id)!;
        Assert.AreEqual(new TimeRef(R1, 0), n2.Start);
        Assert.AreEqual(nestedStart, chart.Rulers.ToMs(n2.Start), 1e-9);

        undo.Undo();
        Assert.AreEqual(new TimeRef(R1, 9), inside.HitTime);
        Assert.AreEqual(new TimeRef(R1, 1), cut.HitTime);
        Assert.AreEqual(new TimeRef(R1, 9), line.Start);
        Assert.AreEqual(nested.Start, chart.Rulers.Find(nested.Id)!.Start);
        Assert.AreEqual(TimeRef.Beat(4), chart.Rulers.Find(R1)!.Start);
    }

    [TestMethod]
    public void ExtendEnd_ExistingTicksStay()
    {
        var (chart, undo, r) = Triplets();
        var note = new Note(NoteKind.Tap, new TimeRef(R1, 5));
        chart.Lines[0].AddNote(note);
        double ms = chart.Rulers.ToMs(note.HitTime);
        undo.Execute(new EditRulerCommand(chart, r with { End = TimeRef.Beat(12), Beats = 8 }, "改范围"));
        Assert.AreEqual(new TimeRef(R1, 5), note.HitTime);
        Assert.AreEqual(ms, chart.Rulers.ToMs(note.HitTime), 1e-9);
        Assert.AreEqual(24, chart.Rulers.Find(R1)!.Segments);
    }

    // ================= BPM 烘焙 =================

    [TestMethod]
    public void Sample_StepStartValues()
    {
        CollectionAssert.AreEqual(new[] { 120.0, 135, 150, 165 }, TempoBake.Sample(120, 180, Easing.Linear, 4));
        var quad = TempoBake.Sample(100, 200, new PresetEasing(EasingPreset.QuadIn), 4);
        Assert.AreEqual(100, quad[0], 1e-9);
        Assert.AreEqual(100 + 100 * 0.0625, quad[1], 1e-9);
        Assert.AreEqual(100 + 100 * 0.5625, quad[3], 1e-9);
        // 不会是负数 (回拉曲线会过冲)
        Assert.IsTrue(TempoBake.Sample(10, 0, new PresetEasing(EasingPreset.BackIn), 8).All(v => v >= 0));
        Assert.HasCount(TempoBake.MaxSteps, TempoBake.Sample(1, 2, Easing.Linear, 10_000), "等分数有上限");
    }

    /// <summary>第 4 拍 120 BPM → 第 8 拍 180 BPM, 第 12 拍有一个 note。</summary>
    private static (Chart Chart, UndoStack Undo, TempoKeyframe A, TempoKeyframe B, Note Note) BpmPair()
    {
        var chart = NewChart();
        var a = new TempoKeyframe(TimeRef.Beat(4), 120);
        var b = new TempoKeyframe(TimeRef.Beat(8), 180);
        chart.Tempo.SetKeyframes([a, b]);
        var note = new Note(NoteKind.Tap, TimeRef.Beat(12));
        chart.Lines[0].AddNote(note);
        return (chart, new UndoStack(), a, b, note);
    }

    [TestMethod]
    public void Bake_CreatesStepsOnRulerTicks_LaterBeatsFollow_OneUndo()
    {
        var (chart, undo, a, b, note) = BpmPair();
        double noteMsBefore = chart.Rulers.ToMs(note.HitTime);
        var result = TempoBake.Create(chart, a, b, 180, Easing.Linear, 4, R1, "BPM 烘焙")!;
        undo.Execute(result.Command);

        // 第 4、5、6、7 拍: 120、135、150、165; 第 8 拍仍是 180
        var keys = chart.Tempo.Keyframes.OrderBy(k => k.Time.Local).ToList();
        CollectionAssert.AreEqual(new[] { 4.0, 5, 6, 7, 8 }, keys.Select(k => k.Time.Local).ToArray());
        CollectionAssert.AreEqual(new[] { 120.0, 135, 150, 165, 180 }, keys.Select(k => k.Bpm).ToArray());
        Assert.IsTrue(keys.All(k => k.Time.Ruler == RulerId.Beat));
        Assert.HasCount(3, result.Created);
        Assert.AreSame(a, keys[0], "起点关键帧不变");
        Assert.AreSame(b, keys[^1]);

        // 4 等分的尺子, 新关键帧都在刻度上
        var ruler = chart.Rulers.Find(R1)!;
        Assert.AreEqual(4, ruler.Segments);
        Assert.AreEqual((TimeRef.Beat(4), TimeRef.Beat(8)), (ruler.Start, ruler.End));
        for (int i = 1; i < 4; i++)
            Assert.AreEqual(chart.Rulers.ToMs(result.Created[i - 1].Time), chart.Rulers.ToMs(new TimeRef(R1, i)), 1e-9);

        // 拍子不动, 毫秒按新的 BPM: 第 4 拍 2000ms, 之后每拍 60000/BPM
        double expected8 = 2000 + 60000.0 / 120 + 60000.0 / 135 + 60000.0 / 150 + 60000.0 / 165;
        Assert.AreEqual(expected8, chart.Rulers.ToMs(TimeRef.Beat(8)), 1e-6);
        Assert.AreEqual(expected8 + 4 * 60000.0 / 180, chart.Rulers.ToMs(note.HitTime), 1e-6, "后面的 note 跟着拍子走");
        Assert.AreEqual(TimeRef.Beat(12), note.HitTime);

        undo.Undo();
        Assert.HasCount(2, chart.Tempo.Keyframes);
        Assert.IsFalse(chart.Rulers.Contains(R1));
        Assert.AreEqual(noteMsBefore, chart.Rulers.ToMs(note.HitTime), 1e-9);
        undo.Redo();
        Assert.HasCount(5, chart.Tempo.Keyframes);
        Assert.IsTrue(chart.Rulers.Contains(R1));
    }

    [TestMethod]
    public void Bake_NonDividingSteps_RulerMatches_TargetDiffersFromNext()
    {
        var (chart, undo, a, b, _) = BpmPair();
        var result = TempoBake.Create(chart, a, b, 240, Easing.Linear, 17, R1, "BPM 烘焙")!;
        undo.Execute(result.Command);
        Assert.HasCount(16, result.Created);
        Assert.AreEqual(17, chart.Rulers.Find(R1)!.Segments);
        for (int i = 1; i < 17; i++)
        {
            var k = result.Created[i - 1];
            Assert.AreEqual(4 + 4.0 * i / 17, k.Time.Local, 1e-12);
            Assert.AreEqual(chart.Rulers.ToMs(new TimeRef(R1, i)), chart.Rulers.ToMs(k.Time), 1e-9);
            Assert.AreEqual(120 + 120.0 * i / 17, k.Bpm, 1e-9);
        }
        Assert.AreEqual(180, b.Bpm, "终点关键帧的值不变 (终点 BPM 只是曲线的终点)");
    }

    [TestMethod]
    public void Bake_ReplacesKeyframesBetween_EndOnMsBecomesBeat_RulerNotDuplicated()
    {
        var chart = new Chart(120);
        var a = new TempoKeyframe(TimeRef.Beat(0), 100);
        var mid = new TempoKeyframe(TimeRef.Beat(2), 300);
        var b = new TempoKeyframe(TimeRef.Ms(3000), 200);
        chart.Tempo.SetKeyframes([a, mid, b]);
        double beatB = chart.Rulers.ToBeat(b.Time);
        var undo = new UndoStack();

        var result = TempoBake.Create(chart, a, b, 200, Easing.Linear, 2, R1, "BPM 烘焙")!;
        undo.Execute(result.Command);
        Assert.IsFalse(chart.Tempo.Keyframes.Contains(mid), "中间原有的关键帧被替换");
        Assert.AreEqual(TimeRef.Beat(beatB), result.End.Time, "终点换成拍上的同一位置");
        Assert.AreEqual(200, result.End.Bpm);
        Assert.HasCount(3, chart.Tempo.Keyframes);

        // 再烘焙一次同样的范围和等分: 不重复加尺子
        var again = TempoBake.Create(chart, a, result.End, 200, Easing.Linear, 2, new RulerId("R2"), "BPM 烘焙")!;
        Assert.IsNull(again.Ruler);

        undo.Undo();
        CollectionAssert.AreEquivalent(new[] { a, mid, b }, chart.Tempo.Keyframes.ToArray());
    }

    [TestMethod]
    public void Bake_RejectsReversedOrUnknownKeyframes()
    {
        var (chart, _, a, b, _) = BpmPair();
        Assert.IsNull(TempoBake.Create(chart, b, a, 100, Easing.Linear, 4, R1, "x"));
        Assert.IsNull(TempoBake.Create(chart, a, new TempoKeyframe(TimeRef.Beat(20), 1), 100, Easing.Linear, 4, R1, "x"));
    }
}
