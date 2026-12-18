using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests.Editing;

/// <summary>修改派生尺子 (<see cref="EditRulerCommand"/>)。120 BPM: 1 拍 = 500ms。</summary>
[TestClass]
public sealed class RulerEditTests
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
    // ================= 工程元数据里的时刻 (工作区) =================

    [TestMethod]
    public void Remove_WorkAreaOnTheRuler_RebindsToBeats_UndoRestores()
    {
        // 以前: 工作区不算 "用到", 尺子能删, 删完工作区指向不存在的尺子, 每次重绘都抛 KeyNotFoundException
        var (chart, undo, r) = Triplets();
        var meta = new ProjectMetadata { WorkAreaStart = new TimeRef(R1, 1), WorkAreaEnd = new TimeRef(R1, 6), DisplayRulers = ["R1", "B0"] };
        double start = chart.Rulers.ToMs(meta.WorkAreaStart.Value);
        Assert.IsNull(chart.RulerInUse(R1));
        CollectionAssert.AreEqual(new[] { new TimeRef(R1, 1), new TimeRef(R1, 6) }, ProjectTimeRefs.InMetadata(meta).ToList());

        undo.Execute(new RemoveRulerCommand(chart.Rulers, r, "删除", meta));
        Assert.IsFalse(chart.Rulers.Contains(R1));
        Assert.AreEqual(RulerId.Beat, meta.WorkAreaStart!.Value.Ruler);
        Assert.AreEqual(start, chart.Rulers.ToMs(meta.WorkAreaStart.Value), 1e-9);
        Assert.AreEqual(TimeRef.Beat(6), meta.WorkAreaEnd);
        CollectionAssert.AreEqual(new[] { "B0" }, meta.DisplayRulers);

        undo.Undo();
        Assert.AreEqual(new TimeRef(R1, 1), meta.WorkAreaStart);
        Assert.AreEqual(new TimeRef(R1, 6), meta.WorkAreaEnd);
        CollectionAssert.AreEqual(new[] { "R1", "B0" }, meta.DisplayRulers);
        undo.Redo();
        Assert.IsTrue(ProjectTimeRefs.InMetadata(meta).All(t => chart.Rulers.Contains(t.Ruler)));
    }

    [TestMethod]
    public void Edit_WorkAreaOnTheRuler_KeepsItsPosition()
    {
        var (chart, undo, r) = Triplets();
        var meta = new ProjectMetadata { WorkAreaStart = new TimeRef(R1, 2) };
        double ms = chart.Rulers.ToMs(meta.WorkAreaStart.Value);
        undo.Execute(new EditRulerCommand(chart, r with { DivisionsPerBeat = 6 }, "改等分", meta));
        Assert.AreEqual(new TimeRef(R1, 4), meta.WorkAreaStart);
        Assert.AreEqual(ms, chart.Rulers.ToMs(meta.WorkAreaStart!.Value), 1e-9);
        undo.Undo();
        Assert.AreEqual(new TimeRef(R1, 2), meta.WorkAreaStart);
    }

    [TestMethod]
    public void RulerInUse_ReportsUsesAndDependents()
    {
        var (chart, undo, r) = Triplets();
        StringAssert.Contains(chart.RulerInUse(RulerId.Beat), "根尺子");
        var child = new Ruler { Id = new RulerId("R2"), Start = new TimeRef(R1, 1), End = TimeRef.Beat(10), DivisionsPerBeat = 2, Beats = 1 };
        undo.Execute(new AddRulersCommand(chart.Rulers, [child], "加"));
        StringAssert.Contains(chart.RulerInUse(R1), "R2");
        Assert.IsFalse(chart.TryRemoveRuler(R1, out var reason));
        StringAssert.Contains(reason, "R1");
        Assert.IsNull(chart.RulerInUse(child.Id));
        chart.Lines[0].AddNote(new Note(NoteKind.Tap, new TimeRef(child.Id, 1)));
        StringAssert.Contains(chart.RulerInUse(child.Id), "note");
    }
}
