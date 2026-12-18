using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Editing;
using Axphi.Presentation.Inspector;
using Axphi.Presentation.Timeline;
using Axphi.Presentation.ViewModels;

namespace Axphi.Presentation.Tests;

[TestClass]
public sealed class NoteInspectorTests
{
    private static (DocumentSession S, TimelineViewModel T, NoteSelection Sel, NoteInspectorViewModel I, Note A, Note B) Create(
        NoteKind kindA = NoteKind.Tap, NoteKind kindB = NoteKind.Tap)
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        var sel = new NoteSelection(s);
        var i = new NoteInspectorViewModel(s, t.Grid, t, sel);
        var line = s.Chart.Lines[0];
        var a = new Note(kindA, TimeRef.Beat(1));
        var b = new Note(kindB, TimeRef.Beat(2));
        a.Properties.Position.InitialValue = new Vec2(1, 0);
        b.Properties.Position.InitialValue = new Vec2(3, 0);
        s.Execute(new AddNotesCommand([(line, a), (line, b)]));
        return (s, t, sel, i, a, b);
    }

    [TestMethod]
    public void NoSelection_ShowsPlaceholder()
    {
        var (_, _, _, i, _, _) = Create();
        Assert.IsFalse(i.HasSelection);
        Assert.AreEqual("-", i.Position.X.DisplayText);
    }

    [TestMethod]
    public void SingleNote_EditsValue_InitialThenKeyframe()
    {
        var (s, t, sel, i, a, _) = Create();
        sel.Set([a]);
        Assert.IsFalse(i.IsDeltaMode);
        Assert.AreEqual("1", i.Position.X.DisplayText);

        Assert.IsTrue(i.Position.Y.TryCommitText("2.5"));
        Assert.AreEqual(new Vec2(1, 2.5), a.Properties.Position.InitialValue);
        Assert.IsFalse(a.Properties.Position.IsAnimated);

        // 有关键帧后, 修改落在游标处 (没有就新建)
        i.Position.ToggleKeyframeCommand.Execute(null);
        Assert.AreEqual(KeyframeState.All, i.Position.KeyframeState);
        t.Playhead.Ms = 1000;
        Assert.AreEqual(KeyframeState.None, i.Position.KeyframeState);
        Assert.IsTrue(i.Position.X.TryCommitText("5"));
        Assert.HasCount(2, a.Properties.Position.Keyframes);
        Assert.AreEqual(KeyframeState.All, i.Position.KeyframeState);
        Assert.AreEqual(new Vec2(5, 2.5), a.Properties.Position.Evaluate(1000, s.Chart.Rulers));
        Assert.AreEqual("5", i.Position.X.DisplayText);

        Assert.IsFalse(i.Position.X.TryCommitText("abc"));
    }

    [TestMethod]
    public void MultiSelection_TypedValueIsDelta_OneUndoStep()
    {
        var (s, _, sel, i, a, b) = Create();
        sel.Set([a, b]);
        Assert.IsTrue(i.IsDeltaMode);
        Assert.AreEqual("2 个 note", i.Title);
        Assert.AreEqual("0", i.Position.X.DisplayText);

        int before = s.History.UndoCount;
        Assert.IsTrue(i.Position.X.TryCommitText("2"));
        Assert.AreEqual(3, a.Properties.Position.InitialValue.X, 1e-9);
        Assert.AreEqual(5, b.Properties.Position.InitialValue.X, 1e-9);
        Assert.AreEqual(before + 1, s.History.UndoCount);
        Assert.AreEqual("0", i.Position.X.DisplayText);

        s.History.Undo();
        Assert.AreEqual(1, a.Properties.Position.InitialValue.X, 1e-9);
        Assert.AreEqual(3, b.Properties.Position.InitialValue.X, 1e-9);
    }

    [TestMethod]
    public void MultiSelection_ScrubAddsDelta_OneUndoStep_CancelRollsBack()
    {
        var (s, _, sel, i, a, b) = Create();
        sel.Set([a, b]);
        int before = s.History.UndoCount;

        i.Rotation.X.BeginScrub();
        i.Rotation.X.ScrubTo(5);
        Assert.AreEqual("+5", i.Rotation.X.DisplayText);
        i.Rotation.X.ScrubTo(10);
        i.Rotation.X.EndScrub();
        Assert.AreEqual(10, a.Properties.Rotation.InitialValue, 1e-9);
        Assert.AreEqual(10, b.Properties.Rotation.InitialValue, 1e-9);
        Assert.AreEqual(before + 1, s.History.UndoCount);
        Assert.AreEqual("0", i.Rotation.X.DisplayText);

        i.Rotation.X.BeginScrub();
        i.Rotation.X.ScrubTo(-30);
        i.Rotation.X.CancelScrub();
        Assert.AreEqual(10, a.Properties.Rotation.InitialValue, 1e-9);
        Assert.AreEqual(before + 1, s.History.UndoCount);
    }

    [TestMethod]
    public void Kind_MixedThenSetAll_AddsHoldEnd()
    {
        var (s, _, sel, i, a, b) = Create(NoteKind.Tap, NoteKind.Drag);
        sel.Set([a, b]);
        Assert.IsNull(i.Kind.Selected);
        Assert.IsTrue(i.Kind.IsMixed);
        Assert.IsFalse(i.ShowHoldEnd);

        int before = s.History.UndoCount;
        i.Kind.Selected = KindProperty.Options.First(o => o.Value == NoteKind.Hold);
        Assert.AreEqual(NoteKind.Hold, a.Properties.Kind.InitialValue);
        Assert.AreEqual(NoteKind.Hold, b.Properties.Kind.InitialValue);
        Assert.AreEqual(TimeRef.Beat(2), a.HoldEnd);
        Assert.AreEqual(TimeRef.Beat(3), b.HoldEnd);
        Assert.AreEqual(NoteKind.Hold, i.Kind.Selected?.Value);
        Assert.IsTrue(i.ShowHoldEnd);
        Assert.AreEqual(before + 1, s.History.UndoCount);

        s.History.Undo();
        Assert.AreEqual(NoteKind.Tap, a.Properties.Kind.InitialValue);
        Assert.AreEqual(NoteKind.Drag, b.Properties.Kind.InitialValue);
        Assert.IsNull(a.HoldEnd);
        Assert.IsNull(b.HoldEnd);
    }

    [TestMethod]
    public void KeyframeToggle_PartialAddsMissing_ThenRemovesAll()
    {
        var (s, t, sel, i, a, b) = Create();
        var time = t.Grid.PlayheadTimeRef();
        s.Execute(new KeyframesCommand("k", [new KeyframeChange(a.Properties.Speed, null, new Keyframe<double>(time, 2))]));
        sel.Set([a, b]);
        Assert.AreEqual(KeyframeState.Partial, i.Speed.KeyframeState);

        int before = s.History.UndoCount;
        i.Speed.ToggleKeyframeCommand.Execute(null);
        Assert.AreEqual(KeyframeState.All, i.Speed.KeyframeState);
        Assert.HasCount(1, a.Properties.Speed.Keyframes);
        Assert.HasCount(1, b.Properties.Speed.Keyframes);
        Assert.AreEqual(1, b.Properties.Speed.Keyframes[0].Value); // 取当前值
        Assert.AreEqual(before + 1, s.History.UndoCount);

        i.Speed.ToggleKeyframeCommand.Execute(null);
        Assert.AreEqual(KeyframeState.None, i.Speed.KeyframeState);
        Assert.IsEmpty(a.Properties.Speed.Keyframes);
        Assert.IsEmpty(b.Properties.Speed.Keyframes);
    }

    [TestMethod]
    public void BoolAndAnchorMode_TriStateWhenMixed()
    {
        var (s, _, sel, i, a, b) = Create();
        a.Properties.IsFake.InitialValue = true;
        a.AnchorMode = NoteAnchorMode.LineCenter;
        sel.Set([a, b]);
        Assert.IsNull(i.IsFake.Value);
        Assert.IsNull(i.AnchorMode);
        Assert.IsTrue(i.IsAnchorModeMixed);

        i.IsFake.Value = true;
        Assert.IsTrue(b.Properties.IsFake.InitialValue);
        Assert.IsTrue(i.IsFake.Value);

        i.AnchorMode = NoteInspectorViewModel.AnchorModes.First(m => m.Value == NoteAnchorMode.LandingPoint);
        Assert.AreEqual(NoteAnchorMode.LandingPoint, a.AnchorMode);
        Assert.AreEqual(NoteAnchorMode.LandingPoint, b.AnchorMode);
        s.History.Undo();
        Assert.AreEqual(NoteAnchorMode.LineCenter, a.AnchorMode);
        Assert.AreEqual(NoteAnchorMode.Self, b.AnchorMode);
    }

    [TestMethod]
    public void HitTime_SingleAbsolute_HoldKeepsLength_MultiDelta()
    {
        var (s, _, sel, i, a, b) = Create(NoteKind.Hold);
        a.HoldEnd = TimeRef.Beat(1.5);
        sel.Set([a]);
        Assert.AreEqual("1", i.HitTime.DisplayText);
        Assert.AreEqual("1+1/2", i.HoldEnd.DisplayText);

        Assert.IsTrue(i.HitTime.TryCommitText("4+1/4"));
        Assert.AreEqual(TimeRef.Beat(4.25), a.HitTime);
        Assert.AreEqual(TimeRef.Beat(4.75), a.HoldEnd);

        Assert.IsFalse(i.HoldEnd.TryCommitText("4")); // 不能早于打击时间
        Assert.IsTrue(i.HoldEnd.TryCommitText("6"));
        Assert.AreEqual(TimeRef.Beat(6), a.HoldEnd);

        sel.Set([a, b]);
        int before = s.History.UndoCount;
        Assert.IsTrue(i.HitTime.TryCommitText("-1/4"));
        Assert.AreEqual(TimeRef.Beat(4), a.HitTime);
        Assert.AreEqual(TimeRef.Beat(5.75), a.HoldEnd);
        Assert.AreEqual(TimeRef.Beat(1.75), b.HitTime);
        Assert.AreEqual(before + 1, s.History.UndoCount);
    }

    [TestMethod]
    public void IllegalProperties_VisibleOnlyInIllegalMode()
    {
        var (s, _, sel, i, a, _) = Create();
        sel.Set([a]);
        Assert.IsFalse(i.Scale.IsVisible);
        Assert.IsFalse(i.Opacity.IsVisible);
        Assert.IsTrue(i.Position.IsVisible);
        s.Chart.IsIllegalMode = true;
        s.MarkDirty();
        Assert.IsTrue(i.Scale.IsVisible);
        Assert.IsTrue(i.Opacity.IsVisible);
    }

    [TestMethod]
    public void RemovedNote_LeavesSelection()
    {
        var (s, _, sel, i, a, b) = Create();
        sel.Set([a, b]);
        s.Execute(new RemoveNotesCommand([(s.Chart.Lines[0], b)]));
        Assert.HasCount(1, i.Notes);
        Assert.IsFalse(i.IsDeltaMode);
    }

    [TestMethod]
    public void ProjectDuration_ParsesClock_Undoable()
    {
        var s = new DocumentSession();
        var p = new ProjectInfoViewModel(s);
        Assert.AreEqual("02:00.000", p.DurationText);
        p.DurationText = "1:30.5";
        Assert.AreEqual(90_500, s.Chart.Rulers.ToMs(s.Chart.Duration), 1e-6);
        p.DurationText = "45";
        Assert.AreEqual(45_000, s.Chart.Rulers.ToMs(s.Chart.Duration), 1e-6);
        p.DurationText = "abc";
        Assert.AreEqual(45_000, s.Chart.Rulers.ToMs(s.Chart.Duration), 1e-6);
        s.History.Undo();
        Assert.AreEqual(90_500, s.Chart.Rulers.ToMs(s.Chart.Duration), 1e-6);
    }

    [TestMethod]
    public void TimeFormat_ParsesBeatsAndClock()
    {
        Assert.IsTrue(TimeFormat.TryParseBeat("12+1/4", out double b));
        Assert.AreEqual(12.25, b, 1e-12);
        Assert.IsTrue(TimeFormat.TryParseBeat("-1/2", out b));
        Assert.AreEqual(-0.5, b, 1e-12);
        Assert.IsTrue(TimeFormat.TryParseBeat("3.5", out b));
        Assert.AreEqual(3.5, b, 1e-12);
        Assert.IsFalse(TimeFormat.TryParseBeat("1/0", out _));
        Assert.IsFalse(TimeFormat.TryParseBeat("x", out _));
        Assert.IsTrue(TimeFormat.TryParseClock("01:02.5", out double ms));
        Assert.AreEqual(62_500, ms, 1e-9);
        Assert.IsTrue(TimeFormat.TryParseClock("1:00:00", out ms));
        Assert.AreEqual(3_600_000, ms, 1e-9);
        Assert.IsFalse(TimeFormat.TryParseClock("1:-2", out _));
    }
}
