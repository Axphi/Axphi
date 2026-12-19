using Axphi.Presentation.Audio;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Services;
using Axphi.Presentation.Timeline;
using Axphi.Presentation.ViewModels;

namespace Axphi.Presentation.Tests;

[TestClass]
public class AudioCalibrationTests
{
    [TestMethod]
    public void ChangingOutput_RecallsItsOwnLatencyAndStopsCalibration()
    {
        var s = new DocumentSession();
        var t = new FakeAudioEngine { Output = new("one", "耳机") };
        var prefs = new UserPreferences();
        var player = new PlaybackController(s, new Playhead(), new AudioTrack(s, t), t, preferences: prefs);
        var vm = new AudioCalibrationViewModel(player, prefs);
        vm.Latency.Value = 125;
        vm.ToggleCommand.Execute(null);
        t.Output = new("two", "耳机");
        vm.Tick();
        Assert.IsFalse(vm.Running);
        Assert.IsNull(vm.SuggestedMs);
        Assert.AreEqual(0, vm.Latency.Value);
        vm.Latency.Value = -15;
        t.Output = new("one", "耳机");
        vm.Tick();
        Assert.AreEqual(125, vm.Latency.Value);
        Assert.AreEqual(-15, prefs.LatencyFor("two"));
    }

    [TestMethod]
    public void Taps_UseOneSamplePerBeat_ApplyMedianOnlyWhenRequested_RestoreAudio()
    {
        var s = new DocumentSession();
        s.Metadata.MetronomeVolume = 1.3;
        s.Metadata.AudioVolume = 0.45;
        s.Metadata.AudioOffsetMs = -25;
        var t = new FakeAudioEngine();
        var prefs = new UserPreferences();
        var player = new PlaybackController(s, new Playhead(), new AudioTrack(s, t), t, preferences: prefs);
        var vm = new AudioCalibrationViewModel(player, prefs);
        vm.ToggleCommand.Execute(null);
        Assert.IsTrue(vm.Running);
        Assert.AreEqual(0f, t.Volume);
        Assert.AreEqual(1000d, t.Hitsounds[0].ClipMs);
        int[] delays = [108, 115, 120, 112, 119, 125, 422, 117];
        for (int i = 0; i < delays.Length; i++)
        {
            t.PositionMs = 1000 * (i + 1) + delays[i];
            vm.Tap();
            t.PositionMs += 10;
            vm.Tap();
        }
        Assert.IsFalse(vm.Running);
        Assert.IsFalse(t.IsPlaying);
        Assert.AreEqual(0.45f, t.Volume);
        Assert.AreEqual(1.3f, t.MetronomeVolume);
        Assert.AreEqual(118, vm.SuggestedMs);
        Assert.AreEqual(0, prefs.OutputLatencyMs);
        vm.ApplyCommand.Execute(null);
        Assert.AreEqual(118, prefs.OutputLatencyMs);
        Assert.AreEqual(-25, s.Metadata.AudioOffsetMs);
        player.Play();
        Assert.IsEmpty(t.Hitsounds);
    }

    [TestMethod]
    public void ExtraLatency_ScalesWithSpeed_DoesNotMoveBeforeStartOrAffectSilentClock()
    {
        var s = new DocumentSession();
        s.Metadata.AudioOffsetMs = 25;
        s.Metadata.PlaybackSpeed = 0.5;
        var engine = new FakeAudioEngine();
        var clock = new ManualTime();
        var prefs = new UserPreferences { OutputLatencyMs = 160 };
        var player = new PlaybackController(s, new Playhead { Ms = 1000 }, new AudioTrack(s, engine), engine, clock, prefs);
        player.Play();
        Assert.AreEqual(975, engine.LastPlayMs);
        Assert.AreEqual(1000, player.CurrentMs());
        engine.PositionMs += 500;
        Assert.AreEqual(1420, player.CurrentMs());
        player.Stop();
        engine.IsAvailable = false;
        player.Play();
        clock.Ms = 1000;
        Assert.AreEqual(1500, player.CurrentMs());
    }
}
