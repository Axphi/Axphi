using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.IO;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests.Editing;

/// <summary>
/// 连同挂在上面的尺子一起删除 (<see cref="RemoveRulersCommand"/>): 保持原时刻，撤销后恢复原来的尺子和引用。
/// 120 BPM: 1 拍 = 500ms。
/// </summary>
[TestClass]
public sealed class RulerCascadeDeleteTests
{
    private static readonly RulerId R1 = new("R1"), R2 = new("R2"), R3 = new("R3"), R4 = new("R4");

    /// <summary>
    /// R1: 第 4~8 拍每拍 3 等分; R2 挂在 R1 上 (第 3~9 格), 2 等分; R3 挂在 R2 上, 3 等分; R4 和它们无关 (第 12~16 拍)。
    /// 添加顺序 R1, R4, R2, R3 (撤销时要放回原处)。
    /// </summary>
    private static (Chart Chart, UndoStack Undo) Build()
    {
        var chart = new Chart(120) { Duration = TimeRef.Beat(64) };
        chart.AddLine(new JudgeLine());
        var undo = new UndoStack();
        undo.Execute(new AddRulersCommand(chart.Rulers, [
            new Ruler { Id = R1, Start = TimeRef.Beat(4), End = TimeRef.Beat(8), DivisionsPerBeat = 3, Beats = 4 },
            new Ruler { Id = R4, Start = TimeRef.Beat(12), End = TimeRef.Beat(16), DivisionsPerBeat = 5, Beats = 4 },
            new Ruler { Id = R2, Start = new TimeRef(R1, 3), End = new TimeRef(R1, 9), DivisionsPerBeat = 2, Beats = 1 },
            new Ruler { Id = R3, Start = new TimeRef(R2, 0), End = new TimeRef(R2, 1), DivisionsPerBeat = 3, Beats = 1 },
        ], "加尺子"));
        return (chart, undo);
    }

    [TestMethod]
    public void Cascade_RemovesDependents_RebindsEverything_TimesUnchanged_UndoRestoresExactly()
    {
        var (chart, undo) = Build();
        var g = chart.Rulers;
        var line = chart.Lines[0];
        var hold = new Note(NoteKind.Hold, new TimeRef(R1, 1)) { HoldEnd = new TimeRef(R3, 2) };
        var onR2 = new Note(NoteKind.Tap, new TimeRef(R2, 1));
        var onR4 = new Note(NoteKind.Tap, new TimeRef(R4, 1));
        line.AddNote(hold);
        line.AddNote(onR2);
        line.AddNote(onR4);
        var key = new Keyframe<double>(new TimeRef(R1, 2), 10);
        line.Properties.Rotation.Add(key);
        line.Start = new TimeRef(R1, 3);
        chart.Meters.SetPoints([new MeterPoint(0, TimeSignature.Common), new MeterPoint(new TimeRef(R1, 6), new TimeSignature(3, 4))]);
        var meta = new ProjectMetadata { WorkAreaEnd = new TimeRef(R3, 1), DisplayRulers = ["R2", "R4"] };
        var before = ProjectTimeRefs.InChart(chart).Concat(ProjectTimeRefs.InMetadata(meta)).ToList();
        var beforeMs = before.Select(g.ToMs).ToList();
        var order = g.Rulers.Select(r => r.Id).ToList();
        var defs = g.Rulers.ToList();

        var cmd = new RemoveRulersCommand(chart, R1, "删除尺子", meta);
        CollectionAssert.AreEqual(new[] { R1, R2, R3 }, cmd.Removed.ToArray());
        // hold (时刻和尾部算一个)、onR2、关键帧、入点、拍号点、工作区结尾
        Assert.AreEqual(6, cmd.Rebound);
        // 第 4⅓ 拍 (hold)、第 4⅔ 拍 (关键帧) 不在母尺的刻度上; R2 的第 1 格 = 第 6 拍, 入点第 5 拍, 拍号点第 6 拍; R3 第 2 格 = 第 5⅔ 拍
        Assert.AreEqual(3, cmd.OffTick, "hold、关键帧、工作区结尾 (第 5⅓ 拍)");
        undo.Execute(cmd);

        Assert.IsFalse(g.Contains(R1) || g.Contains(R2) || g.Contains(R3));
        Assert.IsTrue(g.Contains(R4));
        var after = ProjectTimeRefs.InChart(chart).Concat(ProjectTimeRefs.InMetadata(meta)).ToList();
        Assert.IsTrue(after.All(t => t.Ruler.IsRoot || t.Ruler == R4));
        CollectionAssert.AreEqual(beforeMs, after.Select(g.ToMs).ToList(), "时间都不变");
        Assert.AreEqual(TimeRef.Beat(4 + 1.0 / 3), hold.HitTime);
        Assert.AreEqual(new TimeRef(R4, 1), onR4.HitTime, "无关的尺子上的不动");
        CollectionAssert.AreEqual(new[] { "R4" }, meta.DisplayRulers, "删掉的不再是显示尺");

        undo.Undo();
        CollectionAssert.AreEqual(order, g.Rulers.Select(r => r.Id).ToList(), "放回原来的位置");
        CollectionAssert.AreEqual(defs, g.Rulers.ToList());
        CollectionAssert.AreEqual(before, ProjectTimeRefs.InChart(chart).Concat(ProjectTimeRefs.InMetadata(meta)).ToList(), "原来的写法");
        Assert.AreSame(key, line.Properties.Rotation.Keyframes.Single());
        CollectionAssert.AreEqual(new[] { "R2", "R4" }, meta.DisplayRulers);

        undo.Redo();
        Assert.IsFalse(g.Contains(R2));
        CollectionAssert.AreEqual(beforeMs, ProjectTimeRefs.InChart(chart).Concat(ProjectTimeRefs.InMetadata(meta)).Select(g.ToMs).ToList());
    }

    [TestMethod]
    public void DeleteChild_OnlyMatchingNoteFollowsParent_AfterSaveUndoAndRedo()
    {
        var (chart, undo) = Build();
        var g = chart.Rulers;
        var parent = g.Find(R1)!;
        var child = new RulerId("R5");
        g.Add(new Ruler { Id = child, Start = new(R1, 0), End = new(R1, 12), DivisionsPerBeat = 24 });
        // 还有一把完全重合的独立尺，但原上级优先。第 6 格也对齐母尺，仍应和第 2 格一起移动。
        g.Add(parent with { Id = new("R6"), DivisionsPerBeat = 9 });
        var notes = new[] { 1, 2, 6 }.Select(i => new Note(NoteKind.Tap, new TimeRef(child, i))).ToArray();
        foreach (var note in notes) chart.Lines[0].AddNote(note);
        var original = notes.Select(n => n.HitTime).ToArray();
        var before = original.Select(g.ToMs).ToArray();
        var command = new RemoveRulersCommand(chart, child);
        undo.Execute(command);
        Assert.AreEqual(3, command.Rebound);
        Assert.AreEqual(1, command.OffTick);
        TimeRef[] expected = [TimeRef.Beat(4 + 1.0 / 6), new(R1, 1), new(R1, 3)];
        CollectionAssert.AreEqual(expected, notes.Select(n => n.HitTime).ToArray());
        CollectionAssert.AreEqual(before, notes.Select(n => g.ToMs(n.HitTime)).ToArray());
        undo.Undo();
        CollectionAssert.AreEqual(original, notes.Select(n => n.HitTime).ToArray());
        undo.Redo();
        using var stream = new MemoryStream();
        AxpFile.Save(new Project { Chart = chart }, stream);
        stream.Position = 0;
        var saved = AxpFile.Load(stream).Chart;
        CollectionAssert.AreEqual(expected, saved.Lines[0].Notes.Select(n => n.HitTime).ToArray());
        var moved = parent with { Start = TimeRef.Beat(5), End = TimeRef.Beat(9) };
        undo.Execute(new MoveRulerCommand(g, [(parent, moved)], "移动父尺"));
        Assert.AreEqual(before[0], g.ToMs(notes[0].HitTime), 1e-9);
        Assert.AreEqual(before[1] + 500, g.ToMs(notes[1].HitTime), 1e-9);
        Assert.AreEqual(before[2] + 500, g.ToMs(notes[2].HitTime), 1e-9);
    }

    [TestMethod]
    public void DeleteMiddle_RetainsAncestorForChart_ButWorkAreaUsesRoot()
    {
        var (chart, undo) = Build();
        var line = chart.Lines[0];
        var time = new TimeRef(R3, 1);
        var expected = new TimeRef(R1, 4);
        var hold = new Note(NoteKind.Hold, time) { HoldEnd = new TimeRef(R3, 2) };
        line.AddNote(hold);
        line.AddNote(new Note(NoteKind.Tap, time));
        line.Start = time;
        line.End = hold.HoldEnd;
        chart.Duration = hold.HoldEnd.Value;
        chart.Meters.SetPoints([new MeterPoint(time, new TimeSignature(3, 4))]);
        chart.Tempo.AddKeyframe(new TempoKeyframe(TimeRef.Beat(5), 180));
        var meta = new ProjectMetadata { WorkAreaStart = time, DisplayRulers = ["R3", "R4"] };
        var cmd = new RemoveRulersCommand(chart, R2, metadata: meta, mode: RulerRebindMode.Ancestors);
        undo.Execute(cmd);
        Assert.AreEqual(6, cmd.Rebound);
        Assert.AreEqual(1, cmd.OffTick);
        Assert.AreEqual(new ReboundPositions(7, 1, 0), cmd.Positions);
        Assert.AreEqual(expected, hold.HitTime);
        Assert.AreEqual(expected, line.Notes[1].HitTime);
        Assert.AreEqual(expected, line.Start);
        Assert.AreEqual(expected, chart.Meters.Points[1].Time);
        Assert.AreEqual(new TimeRef(R1, 5), hold.HoldEnd);
        Assert.AreEqual(hold.HoldEnd, line.End);
        Assert.AreEqual(hold.HoldEnd.Value, chart.Duration);
        Assert.AreEqual(TimeRef.Beat(5), chart.Tempo.Keyframes.Single().Time);
        Assert.AreEqual(RulerId.Beat, meta.WorkAreaStart!.Value.Ruler);
        Assert.AreEqual(chart.Rulers.ToMs(expected), chart.Rulers.ToMs(meta.WorkAreaStart.Value), 1e-9);
        undo.Undo();
        Assert.AreEqual(time, meta.WorkAreaStart);
        Assert.AreEqual(time, hold.HitTime);
        CollectionAssert.AreEqual(new[] { "R3", "R4" }, meta.DisplayRulers);
    }

    [TestMethod]
    public void IndependentRulers_RequireOneUsableTickInsideTheSpan()
    {
        var chart = new Chart(120);
        var g = chart.Rulers;
        var line = new JudgeLine();
        chart.AddLine(line);
        var a = new Ruler { Id = R1, Start = TimeRef.Beat(0), End = TimeRef.Beat(1), DivisionsPerBeat = 3 };
        g.Add(a);
        g.Add(a with { Id = R2, Start = new(R1, 0), End = new(R1, 2), DivisionsPerBeat = 2 }); // 一起删除
        g.Add(a with { Id = R3, End = TimeRef.Beat(0.5), DivisionsPerBeat = 4 });
        var d = a with { Id = R4, DivisionsPerBeat = 6 };
        g.Add(d);
        var e = a with { Id = new("R5"), Start = new(R3, 2), End = new(R3, 4) };
        g.Add(e);
        g.Add(a with { Id = new("R6"), End = TimeRef.Beat(0.25) }); // 反算第 4 格，只有 3 格
        g.Add(a with { Id = new("R7"), End = a.Start });
        var note = new Note(NoteKind.Tap, new TimeRef(R1, 1));
        line.AddNote(note);

        void Check(TimeRef expected, int ambiguous = 0, RulerRebindMode mode = RulerRebindMode.AnyDivided)
        {
            double ms = g.ToMs(note.HitTime);
            var cmd = new RemoveRulersCommand(chart, R1, mode: mode);
            cmd.Execute();
            Assert.AreEqual(expected, note.HitTime);
            Assert.AreEqual(ms, g.ToMs(note.HitTime), 1e-9);
            Assert.AreEqual(ambiguous, cmd.Positions.Ambiguous);
            cmd.Undo();
        }

        var root = TimeRef.Beat(1.0 / 3);
        Check(root, 1);
        g.Replace(e with { Visible = false });
        Check(new TimeRef(R4, 2));
        Check(root, mode: RulerRebindMode.Ancestors);
        g.Replace(d with { SnapEnabled = false });
        Check(root);
        g.Replace(e);
        Check(new TimeRef(e.Id, 1)); // 反算 0.9999999999999998
    }

    [TestMethod]
    public void FreezeBoundary_EqualBeatsWithDifferentTimesDoNotMatch()
    {
        var (chart, undo) = Build();
        var g = chart.Rulers;
        var beat = TimeRef.Beat(4 + 1.0 / 3);
        chart.Tempo.SetKeyframes([new TempoKeyframe(beat, 0), new TempoKeyframe(TimeRef.Ms(4000), 120)]);
        var candidate = new Ruler { Id = new("R5"), Start = TimeRef.Ms(4000), End = TimeRef.Beat(8), DivisionsPerBeat = 3 };
        g.Add(candidate);
        var note = new Note(NoteKind.Tap, new TimeRef(R1, 1));
        chart.Lines[0].AddNote(note);
        double ms = g.ToMs(note.HitTime);
        Assert.AreEqual(0, g.ToLocal(candidate.Id, ms), 1e-9);
        undo.Execute(new RemoveRulersCommand(chart, R1));
        Assert.AreEqual(beat, note.HitTime);
        Assert.AreEqual(ms, g.ToMs(note.HitTime), 1e-9);
    }

    [TestMethod]
    public void Leaf_RemovesOnlyItself_NewIdsDoNotReuseIt()
    {
        var (chart, undo) = Build();
        var cmd = new RemoveRulersCommand(chart, R3);
        CollectionAssert.AreEqual(new[] { R3 }, cmd.Removed.ToArray());
        Assert.AreEqual(0, cmd.Rebound);
        undo.Execute(cmd);
        Assert.AreNotEqual(R3, chart.Rulers.NextFreeId());
        Assert.ThrowsExactly<InvalidOperationException>(() => new RemoveRulersCommand(chart, RulerId.Beat));
    }

    [TestMethod]
    public void BeyondEndlessFreeze_StoresBeatAndReopensAtOriginalPosition()
    {
        var (chart, undo) = Build();
        var original = new TimeRef(R1, 1);
        double beat = chart.Rulers.ToBeat(original);
        var note = new Note(NoteKind.Tap, original);
        chart.Lines[0].AddNote(note);
        chart.Tempo.AddKeyframe(new TempoKeyframe(TimeRef.Beat(3), 0));
        Assert.IsTrue(double.IsPositiveInfinity(chart.Rulers.ToMs(original)));
        undo.Execute(new RemoveRulersCommand(chart, R1));
        Assert.AreEqual(TimeRef.Beat(beat), note.HitTime);
        using var stream = new MemoryStream();
        AxpFile.Save(new Project { Chart = chart }, stream);
        stream.Position = 0;
        var saved = AxpFile.Load(stream).Chart;
        saved.Tempo.SetKeyframes([]);
        Assert.AreEqual(beat * 500, saved.Rulers.ToMs(saved.Lines[0].Notes[0].HitTime), 1e-9);
    }

    [TestMethod]
    public void InsideAFreeze_RebindsToMilliseconds()
    {
        var chart = new Chart(120);
        chart.AddLine(new JudgeLine());
        // 第 4 拍 (2000ms) 起 BPM 为 0, 4000ms 恢复; 毫秒等分的尺子跨过冻结
        chart.Tempo.SetKeyframes([new TempoKeyframe(TimeRef.Beat(4), 0), new TempoKeyframe(TimeRef.Ms(4000), 120)]);
        chart.Rulers.Add(new Ruler { Id = R1, Domain = RulerDomain.Time, Start = TimeRef.Ms(1000), End = TimeRef.Ms(5000), DivisionsPerBeat = 4 });
        var note = new Note(NoteKind.Tap, new TimeRef(R1, 2)); // 3000ms, 冻结里
        chart.Lines[0].AddNote(note);
        new RemoveRulersCommand(chart, R1).Execute();
        Assert.AreEqual(TimeRef.Ms(3000), note.HitTime);
    }
}
