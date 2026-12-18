using Axphi.Core.Animation;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Input;
using Axphi.Presentation.Services;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>
/// 指针手势的基础 (<see cref="PointerGesture"/>、<see cref="GestureSlot{TGesture}"/>) 和时间线的手势槽:
/// 松开、取消 (Esc、失去指针捕获)、换了工程、被新的按下顶掉, 都只收尾一次。
/// </summary>
[TestClass]
public sealed class GestureTests
{
    private sealed class Recorder : PointerGesture
    {
        public List<string> Log { get; } = [];
        public Action? DuringRelease { get; init; }
        public Action? DuringCancel { get; init; }
        public Action? DuringStart { get; init; }

        public override void Move(double x, double y, InputModifiers mods) => Log.Add($"move {x}");

        public override void Release(double x, double y, InputModifiers mods)
        {
            Log.Add("release");
            DuringRelease?.Invoke();
        }

        public override void Cancel()
        {
            Log.Add("cancel");
            DuringCancel?.Invoke();
        }

        protected internal override void OnStarted()
        {
            Log.Add("start");
            DuringStart?.Invoke();
        }

        protected override void OnFinished() => Log.Add("finish");
    }

    [TestMethod]
    public void Release_RunsReleaseThenCleanupOnce_AndNotifies()
    {
        int ended = 0;
        var slot = new GestureSlot<Recorder>(() => ended++);
        var g = new Recorder();
        slot.Start(g);
        slot.Move(3, 0, InputModifiers.None);
        slot.Release(4, 0, InputModifiers.None);
        slot.Release(4, 0, InputModifiers.None); // 已经结束: 什么都不做

        CollectionAssert.AreEqual(new[] { "start", "move 3", "release", "finish" }, g.Log);
        Assert.IsNull(slot.Current);
        Assert.IsTrue(g.IsFinished);
        Assert.AreEqual(1, ended);
    }

    [TestMethod]
    public void Cancel_RollsBackAndCleansUp_ReturnsWhetherThereWasOne()
    {
        int ended = 0;
        var slot = new GestureSlot<Recorder>(() => ended++);
        Assert.IsFalse(slot.Cancel(), "没有手势");
        var g = new Recorder();
        slot.Start(g);
        Assert.IsTrue(slot.Cancel());
        Assert.IsFalse(slot.Cancel());

        CollectionAssert.AreEqual(new[] { "start", "cancel", "finish" }, g.Log);
        Assert.IsNull(slot.Current);
        Assert.AreEqual(1, ended);
    }

    [TestMethod]
    public void Start_CancelsTheUnfinishedGesture_BeforeTheNewOneStarts()
    {
        var slot = new GestureSlot<Recorder>();
        var old = new Recorder();
        slot.Start(old);
        Recorder? current = null;
        bool oldFinishedWhenNewStarted = false;
        var g = new Recorder { DuringStart = () => { current = slot.Current; oldFinishedWhenNewStarted = old.IsFinished; } };
        slot.Start(g);

        CollectionAssert.AreEqual(new[] { "start", "cancel", "finish" }, old.Log);
        Assert.IsTrue(oldFinishedWhenNewStarted, "旧的先收尾 (它的事务先关掉)");
        Assert.AreSame(g, current, "新的开始时已经是当前手势");
        Assert.AreSame(g, slot.Current);
    }

    [TestMethod]
    public void End_CleansUpWithoutReleaseOrCancel()
    {
        int ended = 0;
        var slot = new GestureSlot<Recorder>(() => ended++);
        var g = new Recorder();
        slot.Start(g);
        slot.End();

        CollectionAssert.AreEqual(new[] { "start", "finish" }, g.Log);
        Assert.IsNull(slot.Current);
        Assert.AreEqual(1, ended);
    }

    [TestMethod]
    public void CancelDuringRelease_IsIgnored()
    {
        var slot = new GestureSlot<Recorder>();
        bool? cancelled = null;
        var g = new Recorder { DuringRelease = () => cancelled = slot.Cancel() };
        slot.Start(g);
        slot.Release(0, 0, InputModifiers.None);

        Assert.IsFalse(cancelled);
        CollectionAssert.AreEqual(new[] { "start", "release", "finish" }, g.Log);
    }

    [TestMethod]
    public void ReentrantCancel_RunsOnce()
    {
        int ended = 0;
        var slot = new GestureSlot<Recorder>(() => ended++);
        var g = new Recorder { DuringCancel = () => slot.Cancel() };
        slot.Start(g);
        slot.Cancel();

        CollectionAssert.AreEqual(new[] { "start", "cancel", "finish" }, g.Log);
        Assert.AreEqual(1, ended);
    }

    // ================= 时间线 =================

    // 120 BPM: 1 拍 = 500ms; 放大 16 倍 (0.1 px/ms × 16) => 1 拍 = 800px
    private static (DocumentSession S, TimelineViewModel T, AnimatedProperty<double> Rot, double Y) RotationKeys()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        t.SetViewport(1000, 400);
        t.ScrollTo(ms: 0, y: 0);
        var rot = s.Chart.Lines[0].Properties.Rotation;
        rot.Add(new Keyframe<double>(TimeRef.Beat(0), 0));
        rot.Add(new Keyframe<double>(TimeRef.Beat(1), 10));
        s.MarkDirty();
        var lineRow = t.Rows.OfType<LineRow>().First();
        if (!lineRow.IsExpanded) t.ToggleExpand(lineRow);
        var row = t.Rows.OfType<PropertyRow>().First(r => r.Id == "rotation");
        t.ZoomAt(16, 0);
        return (s, t, rot, row.Top + row.Height / 2 - t.ScrollY);
    }

    private static void StartKeyframeDrag(TimelineViewModel t, double fromX, double toX, double y)
    {
        t.GraphPointerPressed(fromX, y, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved((fromX + toX) / 2, y, InputModifiers.None);
        t.GraphPointerMoved(toX, y, InputModifiers.None);
    }

    [TestMethod]
    public void Escape_DuringKeyframeDrag_RollsBackAndEnds()
    {
        var (s, t, rot, y) = RotationKeys();
        StartKeyframeDrag(t, t.MsToX(500), t.MsToX(750), y);
        Assert.IsTrue(t.IsInteracting);
        Assert.AreNotEqual(TimeRef.Beat(1), rot.Keyframes[1].Time, "拖动中谱面实时修改");

        t.CancelInteraction();

        Assert.IsFalse(t.IsInteracting);
        Assert.AreEqual(TimeRef.Beat(1), rot.Keyframes[1].Time);
        Assert.IsFalse(s.History.CanUndo, "取消不留撤销记录");
        // 之后的移动、松开不再拖动
        t.GraphPointerMoved(t.MsToX(900), y, InputModifiers.None);
        t.GraphPointerReleased(t.MsToX(900), y, InputModifiers.None);
        Assert.AreEqual(TimeRef.Beat(1), rot.Keyframes[1].Time);
    }

    [TestMethod]
    public void NewPress_WhileDragging_CancelsTheOldDrag()
    {
        var (s, t, rot, y) = RotationKeys();
        StartKeyframeDrag(t, t.MsToX(500), t.MsToX(750), y);

        // 没收到松开就又按下 (空白处: 框选)
        t.GraphPointerPressed(t.MsToX(250), y + 200, InputModifiers.None, PointerButton.Left, 1);

        Assert.AreEqual(TimeRef.Beat(1), rot.Keyframes[1].Time, "旧的拖动回滚");
        Assert.IsFalse(s.History.CanUndo);
        Assert.IsNotNull(t.Marquee, "新的手势照常开始");
        t.GraphPointerReleased(t.MsToX(250), y + 200, InputModifiers.None);
        Assert.IsFalse(t.IsInteracting);
    }

    [TestMethod]
    public void DocumentReplaced_DuringFrozenTempoDrag_EndsTheGestureAndUnfreezes()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        t.Preferences.TempoDragMode = TempoDragMode.FrozenGrid;
        t.SetViewport(1000, 400);
        t.PxPerMs = 0.1;
        t.ScrollTo(ms: 0, y: 0);
        t.ExpandAudio(); // BPM 在音频行里
        var b = new TempoKeyframe(TimeRef.Beat(8), 180);
        s.Execute(new Core.Editing.KeyframesCommand("加 BPM", [new(s.Chart.TempoProperty, null, b)]));
        var bpm = t.Rows.OfType<PropertyRow>().Single(r => r.Id == TimelineViewModel.BpmRowId);
        double y = bpm.Top + bpm.Height / 2 - t.ScrollY;
        double x = t.MsToX(t.Rulers.ToMs(TimeRef.Beat(8)));
        StartKeyframeDrag(t, x, x + 100, y);
        Assert.IsTrue(t.IsTempoFrozen);
        int invalidated = 0;
        t.Invalidated += (_, _) => invalidated++;

        s.New();

        Assert.IsFalse(t.IsInteracting);
        Assert.IsFalse(t.IsTempoFrozen, "网格解冻");
        Assert.IsTrue(ReferenceEquals(t.Rulers, s.Chart.Rulers), "时间线用新工程的网格");
        Assert.IsFalse(s.IsDirty, "不往新工程里写东西");
        Assert.IsGreaterThan(0, invalidated);
        // 之后的移动、松开不再拖动
        t.GraphPointerMoved(x + 200, y, InputModifiers.None);
        t.GraphPointerReleased(x + 200, y, InputModifiers.None);
        Assert.IsFalse(s.History.CanUndo);
    }

    [TestMethod]
    public void ParentMenuPress_IsNotAnInteraction()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        t.SetViewport(1000, 400);
        var row = t.Rows.OfType<LineRow>().First();
        double y = row.Top + row.Height / 2 - t.ScrollY;
        t.HeaderPointerPressed(t.Layout.ValueX + 5, y, InputModifiers.None, PointerButton.Left, 1);
        Assert.IsFalse(t.IsInteracting, "只是一次单击: Esc 不管它, 播放照常跟随");
    }

    [TestMethod]
    public void RulerLaneDrag_And_BpmBlendDrag_GoThroughTheSameCancelPath()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        t.SetViewport(1000, 400);
        var a = new TempoKeyframe(TimeRef.Beat(4), 120) { Easing = Easing.Linear };
        var b = new TempoKeyframe(TimeRef.Beat(8), 180);
        s.Execute(new Core.Editing.KeyframesCommand("加 BPM", [new(s.Chart.TempoProperty, null, a), new(s.Chart.TempoProperty, null, b)]));

        t.BeginBpmBlendDrag(a);
        Assert.IsTrue(t.IsDraggingBpmBlend);
        Assert.IsTrue(t.IsInteracting);
        t.UpdateBpmBlendDrag(0.5);
        Assert.AreEqual(0.5, s.Chart.Tempo.Keyframes[0].Blend);

        t.CancelInteraction();

        Assert.IsFalse(t.IsDraggingBpmBlend);
        Assert.IsNull(s.Chart.Tempo.Keyframes[0].Blend, "回到拖动前");
        Assert.AreEqual(1, s.History.UndoCount, "只有加 BPM 那一步");
    }
}
