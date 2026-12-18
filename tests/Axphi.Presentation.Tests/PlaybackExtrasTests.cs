using Axphi.Core.Audio;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Audio;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>节拍器、停止、变速档位, 以及预览显示选项的保存。</summary>
[TestClass]
public sealed class PlaybackExtrasTests
{
    private static (DocumentSession S, TimelineViewModel T, FakeAudioEngine E, ManualTime Time) Create()
    {
        var s = new DocumentSession();
        var e = new FakeAudioEngine();
        var time = new ManualTime();
        var t = Fakes.CreateTimeline(s, e, time);
        return (s, t, e, time);
    }

    private static HitsoundEvent Click(double ms, bool accent) =>
        new(ms, accent ? HitsoundKind.MetronomeAccent : HitsoundKind.Metronome);

    // ================= 节拍器 =================

    [TestMethod]
    public void Metronome_EveryBeatUntilEnd_AccentOnBarStart()
    {
        var chart = new Chart(120) { Duration = TimeRef.Ms(2600) };
        CollectionAssert.AreEqual(
            new[] { Click(-100, true), Click(400, false), Click(900, false), Click(1400, false), Click(1900, true), Click(2400, false) },
            PlaybackController.BuildMetronome(chart, 100).ToArray());
    }

    [TestMethod]
    public void Metronome_FollowsBpmChanges_AndFreezes()
    {
        var chart = new Chart(120) { Duration = TimeRef.Ms(4100) };
        // 第 2 拍 (1000ms) 起冻结, 2000ms 起 60 BPM
        chart.Tempo.AddKeyframe(new TempoKeyframe(TimeRef.Beat(2), 0));
        chart.Tempo.AddKeyframe(new TempoKeyframe(TimeRef.Ms(2000), 60));

        var ms = PlaybackController.BuildMetronome(chart, 0).Select(e => e.ClipMs).ToArray();
        CollectionAssert.AreEqual(new double[] { 0, 500, 1000, 3000, 4000 }, ms);
    }

    [TestMethod]
    public void Metronome_InfiniteFreeze_StopsClicking()
    {
        var chart = new Chart(120) { Duration = TimeRef.Ms(5000) };
        chart.Tempo.AddKeyframe(new TempoKeyframe(TimeRef.Beat(1), 0));
        var ms = PlaybackController.BuildMetronome(chart, 0).Select(e => e.ClipMs).ToArray();
        CollectionAssert.AreEqual(new double[] { 0, 500 }, ms);
    }

    [TestMethod]
    public void MetronomeVolume_SeparateFromHitsounds_ClampedAndPushedToEngine()
    {
        var (s, t, e, _) = Create();
        var p = t.Playback;
        Assert.AreEqual(1, p.MetronomeVolume, "默认 100%");
        Assert.AreEqual(1f, e.MetronomeVolume);
        p.MetronomeVolume = 1.5;
        Assert.AreEqual(1.5, s.Metadata.MetronomeVolume);
        Assert.AreEqual(1.5f, e.MetronomeVolume);
        Assert.AreEqual((float)s.Metadata.HitsoundVolume, e.HitsoundVolume, "打击音音量不受影响");
        p.MetronomeVolume = 9;
        Assert.AreEqual(2, p.MetronomeVolume, "最多 200%");
        p.MetronomeVolume = -1;
        Assert.AreEqual(0, p.MetronomeVolume);

        // 显示面板里的数值框按百分比
        var preview = new Axphi.Presentation.Preview.PreviewViewModel(s, t.Playhead, t.Cache, t.Selection, t, t.Notes);
        var display = new Axphi.Presentation.ViewModels.DisplayOptionsViewModel(preview, p);
        display.MetronomeVolume.Value = 80;
        Assert.AreEqual(0.8, p.MetronomeVolume, 1e-9);
        Assert.AreEqual("80", display.MetronomeVolume.DisplayText);
        Assert.AreEqual("%", display.MetronomeVolume.DisplayUnit);
    }

    [TestMethod]
    public void Metronome_Toggle_MergesWithHitsounds_AndRebuildsOnModelChange()
    {
        var (s, t, e, _) = Create();
        s.Chart.Duration = TimeRef.Ms(1200);
        s.Chart.Lines[0].AddNote(new Note(NoteKind.Drag, TimeRef.Ms(700)));
        s.MarkDirty();
        var p = t.Playback;
        Assert.IsFalse(p.MetronomeEnabled); // 默认关闭

        p.Play();
        CollectionAssert.AreEqual(new[] { new HitsoundEvent(700, HitsoundKind.Drag) }, e.Hitsounds.ToArray());

        p.ToggleMetronomeCommand.Execute(null);
        Assert.IsTrue(s.Metadata.MetronomeEnabled);
        CollectionAssert.AreEqual(
            new[] { Click(0, true), Click(500, false), new HitsoundEvent(700, HitsoundKind.Drag), Click(1000, false) },
            e.Hitsounds.ToArray());

        // 改 BPM: 重建
        s.Chart.Tempo.InitialBpm = 60;
        s.MarkDirty();
        CollectionAssert.AreEqual(
            new[] { Click(0, true), new HitsoundEvent(700, HitsoundKind.Drag), Click(1000, false) },
            e.Hitsounds.ToArray());

        // 只要节拍器
        p.HitsoundsEnabled = false;
        CollectionAssert.AreEqual(new[] { Click(0, true), Click(1000, false) }, e.Hitsounds.ToArray());

        p.MetronomeEnabled = false;
        Assert.IsEmpty(e.Hitsounds);
    }

    // ================= 停止 =================

    [TestMethod]
    public void Stop_PausesAndReturnsToWherePlaybackStarted()
    {
        var (_, t, e, time) = Create();
        e.IsAvailable = false;
        var p = t.Playback;
        t.Playhead.Ms = 1000;
        p.Play();
        time.Ms += 500;
        p.Tick();
        Assert.AreEqual(1500, t.Playhead.Ms, 1e-9);

        p.StopCommand.Execute(null);
        Assert.IsFalse(p.IsPlaying);
        Assert.AreEqual(1000, t.Playhead.Ms, 1e-9);

        // 没在播放: 什么也不做
        t.Playhead.Ms = 2000;
        p.Stop();
        Assert.AreEqual(2000, t.Playhead.Ms, 1e-9);
    }

    [TestMethod]
    public void Stop_WithAudio_PausesEngine()
    {
        var (_, t, e, _) = Create();
        t.Playhead.Ms = 300;
        t.Playback.Play();
        e.PositionMs = 900;
        t.Playback.Tick();
        t.Playback.Stop();
        Assert.IsFalse(e.IsPlaying);
        Assert.AreEqual(300, t.Playhead.Ms, 1e-9);
    }

    [TestMethod]
    public void Speed_AllowsFasterThanRealtime()
    {
        var (s, t, e, time) = Create();
        e.IsAvailable = false;
        var p = t.Playback;
        CollectionAssert.Contains(PlaybackController.SpeedPresets.ToArray(), 2.0);
        CollectionAssert.Contains(PlaybackController.SpeedPresets.ToArray(), 0.1);

        p.SetSpeedCommand.Execute(2.0);
        Assert.AreEqual(2, s.Metadata.PlaybackSpeed);
        Assert.AreEqual("播放速度 (2x)", p.SpeedHeader);
        p.Play();
        time.Ms += 500;
        p.Tick();
        Assert.AreEqual(1000, t.Playhead.Ms, 1e-9);
    }

    // ================= 预览显示选项 =================

    [TestMethod]
    public void DisplayOptions_StoredInProject_SurviveSaveAndOpen()
    {
        var dir = Path.Combine(Path.GetTempPath(), "axphi-pt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var s = new DocumentSession();
            var preview = Fakes.CreatePreview(s);
            Assert.IsTrue(preview.ShowAuxiliaryUi);
            Assert.IsFalse(preview.ShowNoteAnchors);
            Assert.IsFalse(preview.ShowLineNames);

            int redraws = 0;
            preview.Invalidated += (_, _) => redraws++;
            preview.ToggleAuxiliaryUiCommand.Execute(null);
            preview.ShowNoteAnchors = true;
            preview.ShowLineNames = true;
            preview.ShowGameHud = false;
            Assert.IsGreaterThan(0, redraws);
            Assert.IsFalse(s.Metadata.ShowAuxiliaryUi);
            Assert.IsTrue(s.Metadata.ShowNoteAnchors);
            Assert.IsFalse(s.History.CanUndo); // 不进撤销栈

            string path = Path.Combine(dir, "d.axp");
            s.Save(path);
            var changed = new List<string?>();
            preview.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
            s.New();
            Assert.IsTrue(preview.ShowAuxiliaryUi);
            Assert.IsTrue(preview.ShowGameHud);
            CollectionAssert.Contains(changed, nameof(preview.ShowNoteAnchors));

            s.Open(path);
            Assert.IsFalse(preview.ShowAuxiliaryUi);
            Assert.IsTrue(preview.ShowNoteAnchors);
            Assert.IsTrue(preview.ShowLineNames);
            Assert.IsFalse(preview.ShowGameHud);
            CollectionAssert.AreEqual(s.Chart.Lines.Select(l => l.Name).ToArray(), preview.LineNames.ToArray());
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
