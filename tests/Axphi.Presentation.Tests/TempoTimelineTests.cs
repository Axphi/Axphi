using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Input;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>时间线上的 BPM 图层 (视口 1000 宽, 0.1 px/ms, 从 0 开始: x = ms / 10)。</summary>
[TestClass]
public sealed class TempoTimelineTests
{
    private static (DocumentSession S, TimelineViewModel T, PropertyRow Bpm) Create()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        t.SetViewport(1000, 400);
        t.PxPerMs = 0.1;
        t.ScrollTo(ms: 0, y: 0);
        t.ExpandAudio(); // BPM 在音频行里
        var bpm = t.Rows.OfType<PropertyRow>().Single(r => r.Id == TimelineViewModel.BpmRowId);
        return (s, t, bpm);
    }

    private static double CenterY(TimelineViewModel t, TimelineRow row) => row.Top + row.Height / 2 - t.ScrollY;

    [TestMethod]
    public void SetValue_WithoutKeyframes_ChangesInitialBpm_Undoable()
    {
        var (s, t, bpm) = Create();
        Assert.AreEqual(120.0, t.CurrentValue(bpm));
        Assert.IsTrue(t.TrySetValueFromText(bpm, "150"));
        Assert.AreEqual(150, s.Chart.Tempo.InitialBpm);
        Assert.AreEqual(400, s.Chart.Rulers.ToMs(TimeRef.Beat(1)), 1e-9);

        s.History.Undo();
        Assert.AreEqual(120, s.Chart.Tempo.InitialBpm);
    }

    [TestMethod]
    public void NegativeBpm_IsClampedToZero()
    {
        var (s, t, bpm) = Create();
        Assert.IsTrue(t.TrySetValueFromText(bpm, "-30"));
        Assert.AreEqual(0, s.Chart.Tempo.InitialBpm);
    }

    [TestMethod]
    public void KeyframeAtPlayhead_ThenSetValue_ChangesTempoFromThere()
    {
        var (s, t, bpm) = Create();
        t.Playhead.Ms = 2000; // 第 4 拍
        t.ToggleKeyframeAtPlayhead(bpm);
        var k = (TempoKeyframe)s.Chart.Tempo.Keyframes.Single();
        Assert.AreEqual(TimeRef.Beat(4), k.Time);

        Assert.IsTrue(t.TrySetValueFromText(bpm, "60"));
        Assert.AreEqual(60, s.Chart.Tempo.BpmAtMs(3000));
        Assert.AreEqual(5, s.Chart.Rulers.ToBeat(TimeRef.Ms(3000)), 1e-9);
        Assert.AreEqual(120, s.Chart.Tempo.InitialBpm);
    }

    [TestMethod]
    public void DragTempoKeyframe_LandsWhereDropped_NotShiftedByItself()
    {
        var (s, t, bpm) = Create();
        var k = new TempoKeyframe(TimeRef.Beat(4), 60);
        s.Chart.Tempo.AddKeyframe(k);
        double y = CenterY(t, bpm);

        t.GraphPointerPressed(200, y, InputModifiers.None, PointerButton.Left, 1);
        for (double x = 205; x <= 300; x += 5) t.GraphPointerMoved(x, y, InputModifiers.None);
        t.GraphPointerReleased(300, y, InputModifiers.None);

        // 3000ms 在原来的 120 BPM 下是第 6 拍 (若按包含自身的速度换算会落到第 5 拍)
        var moved = s.Chart.Tempo.Keyframes.Single();
        Assert.AreEqual(TimeRef.Beat(6), moved.Time);
        Assert.AreEqual(3000, s.Chart.Rulers.ToMs(moved.Time), 1e-9);

        s.History.Undo();
        Assert.AreSame(k, s.Chart.Tempo.Keyframes.Single());
    }

    [TestMethod]
    public void DeleteSelectedTempoKeyframe()
    {
        var (s, t, bpm) = Create();
        s.Chart.Tempo.AddKeyframe(new TempoKeyframe(TimeRef.Beat(4), 60));
        double y = CenterY(t, bpm);
        t.GraphPointerPressed(200, y, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerReleased(200, y, InputModifiers.None);
        t.DeleteSelectionCommand.Execute(null);
        Assert.IsEmpty(s.Chart.Tempo.Keyframes);
        s.History.Undo();
        Assert.HasCount(1, s.Chart.Tempo.Keyframes);
    }

    [TestMethod]
    public void AudioCollapsed_HidesBpmAndMeterRows_ButTheyStillSnap()
    {
        var (s, t, _) = Create();
        s.Chart.Tempo.AddKeyframe(new TempoKeyframe(TimeRef.Beat(4.25), 60));
        Assert.IsTrue(t.SetMeterAtBar(2, new TimeSignature(3, 4)));
        t.ToggleExpand(t.Rows.OfType<AudioRow>().Single());
        Assert.IsFalse(t.IsAudioExpanded);
        Assert.IsFalse(t.Rows.OfType<PropertyRow>().Any(r => r.Id == TimelineViewModel.BpmRowId));
        Assert.IsFalse(t.Rows.OfType<MeterRow>().Any());

        // BPM 关键帧和拍号点是谱面级的节奏点: 折叠时照样是吸附目标
        var targets = t.CollectSnapTargets();
        CollectionAssert.Contains(targets, TimeRef.Beat(4.25));
        CollectionAssert.Contains(targets, TimeRef.Beat(8));
        Assert.HasCount(1, targets.Where(x => x == TimeRef.Beat(4.25)).ToList(), "BPM 关键帧不重复");

        // 要输入拍号时自动展开
        TimelinePrompt? prompt = null;
        Fakes.HostOf(t).OnShowPrompt += p => prompt = p;
        t.RequestMeterEdit();
        Assert.IsTrue(t.IsAudioExpanded);
        Assert.AreSame(t.Rows.OfType<MeterRow>().Single(), prompt?.Row);
    }

    [TestMethod]
    public void AltWheel_ZoomsTimeline()
    {
        var (_, t, _) = Create();
        double z = t.PxPerMs;
        t.Wheel(500, 0, 1, InputModifiers.Alt, overRuler: false);
        Assert.IsGreaterThan(z, t.PxPerMs);
        Assert.AreEqual(0, t.ScrollY);
    }
}
