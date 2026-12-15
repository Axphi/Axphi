using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests.Editing;

[TestClass]
public sealed class LineTimingCommandTests
{
    private static LineTimingCommand Step(JudgeLine line, Note note, ref IKeyframe current, double beat)
    {
        var next = current.WithTime(TimeRef.Beat(beat));
        IAnimatedProperty p = line.Properties.Rotation;
        var kc = new KeyframesCommand("移动图层", [new KeyframeChange(p, current, next)], "line-move");
        current = next;
        var nc = new SetNoteTimesCommand([(note, TimeRef.Beat(beat + 1), (TimeRef?)null)], "移动图层");
        return new LineTimingCommand("移动图层", [(line, TimeRef.Beat(beat), (TimeRef?)TimeRef.Beat(beat + 4))], kc, nc);
    }

    [TestMethod]
    public void DragSteps_MergeIntoOneUndo()
    {
        var line = new JudgeLine { Start = TimeRef.Beat(0), End = TimeRef.Beat(4) };
        var k0 = new Keyframe<double>(TimeRef.Beat(0), 10);
        line.Properties.Rotation.Add(k0);
        var note = new Note(NoteKind.Tap, TimeRef.Beat(1));
        line.AddNote(note);
        var stack = new UndoStack();

        var tx = stack.BeginTransaction("移动图层");
        IKeyframe cur = k0;
        for (int b = 1; b <= 3; b++) stack.Execute(Step(line, note, ref cur, b));
        tx.Commit();

        Assert.AreEqual(TimeRef.Beat(3), line.Start);
        Assert.AreEqual(TimeRef.Beat(7), line.End);
        Assert.AreEqual(TimeRef.Beat(3), line.Properties.Rotation.Keyframes[0].Time);
        Assert.AreEqual(TimeRef.Beat(4), note.HitTime);
        Assert.IsInstanceOfType<LineTimingCommand>(stack.Top);

        stack.Undo();
        Assert.AreEqual(TimeRef.Beat(0), line.Start);
        Assert.AreEqual(TimeRef.Beat(4), line.End);
        Assert.AreSame(k0, line.Properties.Rotation.Keyframes[0]);
        Assert.AreEqual(TimeRef.Beat(1), note.HitTime);

        stack.Redo();
        Assert.AreEqual(TimeRef.Beat(3), line.Start);
        Assert.AreEqual(TimeRef.Beat(3), line.Properties.Rotation.Keyframes[0].Time);
        Assert.AreEqual(TimeRef.Beat(4), note.HitTime);
    }

    [TestMethod]
    public void Rollback_RestoresEverything()
    {
        var line = new JudgeLine();
        var k0 = new Keyframe<double>(TimeRef.Beat(0), 10);
        line.Properties.Rotation.Add(k0);
        var note = new Note(NoteKind.Tap, TimeRef.Beat(1));
        line.AddNote(note);
        var stack = new UndoStack();

        var tx = stack.BeginTransaction("移动图层");
        IKeyframe cur = k0;
        stack.Execute(Step(line, note, ref cur, 2));
        stack.Execute(Step(line, note, ref cur, 5));
        tx.Rollback();

        Assert.IsNull(line.Start);
        Assert.IsNull(line.End);
        Assert.AreSame(k0, line.Properties.Rotation.Keyframes[0]);
        Assert.AreEqual(TimeRef.Beat(1), note.HitTime);
        Assert.IsFalse(stack.CanUndo);
    }
}
