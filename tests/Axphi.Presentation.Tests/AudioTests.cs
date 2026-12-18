using Axphi.Core.Audio;
using Axphi.Core.History;
using Axphi.Core.Model;
using Axphi.Presentation.Audio;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Input;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

[TestClass]
public sealed class AudioTests
{
    private static void ImportAudio(DocumentSession s, int lengthMs)
    {
        var project = s.Project;
        var data = new byte[lengthMs];
        Array.Fill(data, (byte)128);
        var asset = new ProjectAsset("song.ogg", data);
        s.Execute(new SetValueCommand<ProjectAsset?>("导入音频", project, "audio", a => project.Audio = a, project.Audio, asset));
    }

    private static (DocumentSession S, TimelineViewModel T, FakeAudioEngine E, ManualTime Time) Create(bool withAudio)
    {
        var s = new DocumentSession();
        var e = new FakeAudioEngine();
        var time = new ManualTime();
        var t = Fakes.CreateTimeline(s, e, time);
        t.SetViewport(1000, 400);
        t.ScrollTo(ms: 0, y: 0);
        if (withAudio)
        {
            ImportAudio(s, 10_000);
            t.Audio.LoadTask.GetAwaiter().GetResult();
        }
        return (s, t, e, time);
    }

    // ================= 波形 =================

    [TestMethod]
    public void WaveformPeaks_SampleFindsExtremesAtAnyZoom()
    {
        // 1000 Hz 立体声, 2 秒; 第 500 帧左声道 0.9, 第 1500 帧右声道 -0.7
        var samples = new float[2000 * 2];
        samples[500 * 2] = 0.9f;
        samples[1500 * 2 + 1] = -0.7f;
        var peaks = WaveformPeaks.Build(new AudioClip(samples, 1000, 2));

        // 粗: 每像素 1000ms
        var min = new float[3];
        var max = new float[3];
        peaks.Sample(0, 1000, min, max);
        Assert.AreEqual(0.9f, max[0]);
        Assert.AreEqual(-0.7f, min[1]);
        Assert.AreEqual(0f, max[2]); // 超出音频
        Assert.AreEqual(0f, min[2]);

        // 细: 每像素 10ms, 从 480ms 开始
        var fmin = new float[5];
        var fmax = new float[5];
        peaks.Sample(480, 10, fmin, fmax);
        Assert.AreEqual(0.9f, fmax.Max());

        // 负的起点 (音频之前) 全是 0
        peaks.Sample(-500, 100, min, max);
        Assert.AreEqual(0f, max.Max());
    }

    // ================= 音轨加载 =================

    [TestMethod]
    public async Task AudioTrack_LoadsOnImport_UnloadsOnUndo()
    {
        var (s, t, e, _) = Create(withAudio: false);
        Assert.AreEqual(AudioTrackState.None, t.Audio.State);

        ImportAudio(s, 3000);
        Assert.AreEqual(AudioTrackState.Loading, t.Audio.State);
        await t.Audio.LoadTask;
        Assert.AreEqual(AudioTrackState.Ready, t.Audio.State);
        Assert.IsNotNull(t.Audio.Peaks);
        Assert.AreSame(t.Audio.Clip, e.Clip);
        Assert.AreEqual(3000, t.Audio.Clip!.DurationMs, 1e-9);

        s.History.Undo();
        Assert.AreEqual(AudioTrackState.None, t.Audio.State);
        Assert.IsNull(e.Clip);
        Assert.IsNull(t.AudioBarSpan());
    }

    [TestMethod]
    public async Task AudioTrack_DecodeFailure_ReportsError()
    {
        var s = new DocumentSession();
        var e = new FakeAudioEngine { FailDecode = true };
        var t = Fakes.CreateTimeline(s, e);
        ImportAudio(s, 100);
        await t.Audio.LoadTask;
        Assert.AreEqual(AudioTrackState.Failed, t.Audio.State);
        Assert.AreEqual("坏文件", t.Audio.Error);
    }

    // ================= 播放 (无音频: 系统时钟) =================

    [TestMethod]
    public void Playback_WithoutDevice_UsesClockAndSpeed()
    {
        var (_, t, e, time) = Create(withAudio: false);
        e.IsAvailable = false;
        var p = t.Playback;
        t.Playhead.Ms = 1000;
        p.Play();
        Assert.IsTrue(p.IsPlaying);
        Assert.IsFalse(e.IsPlaying);

        time.Ms += 500;
        p.Tick();
        Assert.AreEqual(1500, t.Playhead.Ms, 1e-9);

        p.SetSpeedCommand.Execute(0.5);
        time.Ms += 500;
        p.Tick();
        Assert.AreEqual(1750, t.Playhead.Ms, 1e-9);

        p.Pause();
        Assert.IsFalse(p.IsPlaying);
        Assert.AreEqual(1750, t.Playhead.Ms, 1e-9);
    }

    [TestMethod]
    public void Playback_StopsAtEnd_AndRestartsFromZero()
    {
        var (s, t, e, time) = Create(withAudio: false);
        e.IsAvailable = false;
        t.Playback.LoopWorkArea = false;
        double end = s.Chart.Rulers.ToMs(s.Chart.Duration);
        t.Playhead.Ms = end - 100;
        t.Playback.Play();
        time.Ms += 1000;
        t.Playback.Tick();
        Assert.IsFalse(t.Playback.IsPlaying);
        Assert.AreEqual(end, t.Playhead.Ms, 1e-9);

        t.Playback.Play();
        Assert.AreEqual(0, t.Playhead.Ms, 1e-9);
        Assert.IsTrue(t.Playback.IsPlaying);
    }

    [TestMethod]
    public void Playback_LoopsInsideWorkArea()
    {
        var (_, t, e, time) = Create(withAudio: false);
        e.IsAvailable = false;
        Assert.IsTrue(t.Playback.LoopWorkArea); // 默认开启
        t.Playhead.Ms = 1000;
        t.SetWorkAreaStartCommand.Execute(null);
        t.Playhead.Ms = 2000;
        t.SetWorkAreaEndCommand.Execute(null);
        Assert.AreEqual((1000.0, 2000.0), t.WorkAreaMs);

        // 游标在终点: 从起点开始
        t.Playback.Play();
        Assert.AreEqual(1000, t.Playhead.Ms, 1e-9);
        time.Ms += 600;
        t.Playback.Tick();
        Assert.AreEqual(1600, t.Playhead.Ms, 1e-9);
        time.Ms += 600;   // 越过终点 => 跳回起点继续播
        t.Playback.Tick();
        Assert.AreEqual(1000, t.Playhead.Ms, 1e-9);
        Assert.IsTrue(t.Playback.IsPlaying);
        time.Ms += 100;
        t.Playback.Tick();
        Assert.AreEqual(1100, t.Playhead.Ms, 1e-9);

        // 关闭循环后越过终点照常播放
        t.Playback.LoopWorkArea = false;
        time.Ms += 1000;
        t.Playback.Tick();
        Assert.AreEqual(2100, t.Playhead.Ms, 1e-9);
    }

    // ================= 播放 (有音频: 音频时钟) =================

    [TestMethod]
    public void Playback_WithAudio_FollowsEngineAndOffset()
    {
        var (_, t, e, _) = Create(withAudio: true);
        t.Audio.SetOffset(200);
        t.Playhead.Ms = 1000;
        t.Playback.Play();
        Assert.AreEqual(800, e.LastPlayMs); // 音频时间 = 谱面时间 - 偏移

        e.PositionMs = 900;
        t.Playback.Tick();
        Assert.AreEqual(1100, t.Playhead.Ms, 1e-9);

        // 播放中拖动游标: 从新位置继续
        t.Playhead.Ms = 3000;
        Assert.AreEqual(2800, e.LastPlayMs);

        // 播放中改偏移: 当前位置不变, 音频重新对齐
        e.PositionMs = 2900;
        t.Audio.SetOffset(500);
        Assert.AreEqual(2600, e.LastPlayMs);

        t.Playback.TogglePlayCommand.Execute(null);
        Assert.IsFalse(e.IsPlaying);
        Assert.AreEqual(3093.75, t.Playhead.Ms, 1e-9); // 暂停时落到最近的 1/32 拍 (3100 → 3093.75)
    }

    [TestMethod]
    public void Playback_SendsHitsounds_InAudioTime_SkipsFakes()
    {
        var (s, t, e, _) = Create(withAudio: true);
        var line = s.Chart.Lines[0];
        line.AddNote(new Note(NoteKind.Flick, Core.Timing.TimeRef.Ms(2000)));
        line.AddNote(new Note(NoteKind.Hold, Core.Timing.TimeRef.Ms(1000)) { HoldEnd = Core.Timing.TimeRef.Ms(1500) });
        var fake = new Note(NoteKind.Tap, Core.Timing.TimeRef.Ms(1200));
        fake.Properties.IsFake.InitialValue = true;
        line.AddNote(fake);
        s.MarkDirty();
        t.Audio.SetOffset(100);

        t.Playback.Play();
        CollectionAssert.AreEqual(
            new[] { new HitsoundEvent(900, HitsoundKind.Tap), new HitsoundEvent(1900, HitsoundKind.Flick) },
            e.Hitsounds.ToArray());

        t.Playback.HitsoundsEnabled = false;
        Assert.IsEmpty(e.Hitsounds);
    }

    [TestMethod]
    public void Playback_FollowsPlayheadOffScreen()
    {
        var (_, t, e, _) = Create(withAudio: true);
        t.Playback.Play();
        e.PositionMs = 15_000; // 视口 1000px / 0.1 = 10 秒
        t.Playback.Tick();
        Assert.IsGreaterThan(10_000, t.ScrollMs);
        double x = t.MsToX(t.Playhead.Ms);
        Assert.IsTrue(x >= 0 && x < t.ViewportWidth);
    }

    [TestMethod]
    public void Playback_FollowModes_Smooth_Off_AndPauseQuantizes()
    {
        var (_, t, e, _) = Create(withAudio: true);
        Assert.AreEqual(PlaybackFollowMode.Page, t.FollowMode);

        // 平滑: 游标固定在视图左侧三分之一处
        t.SelectedFollowMode = TimelineViewModel.FollowModes.Single(o => o.Value == PlaybackFollowMode.Smooth);
        Assert.AreEqual(PlaybackFollowMode.Smooth, t.FollowMode);
        t.Playback.Play();
        e.PositionMs = 4_000.3;
        t.Playback.Tick();
        Assert.AreEqual(t.ViewportWidth / 3, t.MsToX(t.Playhead.Ms), 1e-6);
        Assert.AreEqual(4_000.3, t.Playhead.Ms, 1e-6, "播放时游标连续走");

        // 关闭: 不滚动
        t.FollowMode = PlaybackFollowMode.Off;
        double scroll = t.ScrollMs;
        e.PositionMs = 15_000;
        t.Playback.Tick();
        Assert.AreEqual(scroll, t.ScrollMs);

        // 暂停: 游标落到最近的 1/32 拍 (15.625ms) 上
        e.PositionMs = 15_007;
        t.Playback.Tick();
        t.Playback.Pause();
        Assert.AreEqual(15_000, t.Playhead.Ms, 1e-9);
    }

    [TestMethod]
    public void Playback_SmoothFollow_ContinuesDuringNoteRowResize_ButNotDuringTimeDrags()
    {
        var (_, t, e, _) = Create(withAudio: true);
        t.FollowMode = PlaybackFollowMode.Smooth;
        t.ExpandLine(t.Session.Chart.Lines[0]);
        var row = t.Rows.OfType<NoteRow>().First();
        double edge = row.Bottom - t.ScrollY - 1;
        Assert.IsNotNull(t.HitTestNoteRowEdge(edge), "note 行的下边缘在视图里");
        t.Playback.Play();

        // 播放中拖 note 行的下边缘: 纵向拖动与时间无关, 时间轴照常跟着游标滚
        t.HeaderPointerPressed(50, edge, InputModifiers.None, PointerButton.Left, 1);
        t.HeaderPointerMoved(50, edge + 15, InputModifiers.None);
        e.PositionMs = 4_000;
        t.Playback.Tick();
        Assert.IsTrue(t.Playback.IsPlaying, "改行高不暂停播放");
        Assert.AreEqual(t.ViewportWidth / 3, t.MsToX(t.Playhead.Ms), 1e-6, "拖动中继续平滑跟随");
        t.HeaderPointerReleased(50, edge + 15, InputModifiers.None);

        // 框选 (与时间有关) 期间不滚, 免得框下的内容跑掉
        double scroll = t.ScrollMs;
        t.GraphPointerPressed(300, 390, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(340, 395, InputModifiers.None);
        Assert.IsTrue(t.IsInteracting);
        e.PositionMs = 6_000;
        t.Playback.Tick();
        Assert.AreEqual(scroll, t.ScrollMs, 1e-9);
        t.GraphPointerReleased(340, 395, InputModifiers.None);
    }

    // ================= 时间线上的音频行 =================

    [TestMethod]
    public void AudioOffset_TextInput_LockAndUndo()
    {
        var (s, t, _, _) = Create(withAudio: true);
        Assert.IsTrue(t.TrySetAudioValueFromText(HeaderZone.AudioOffset, "120 ms"));
        Assert.AreEqual(120, t.Audio.OffsetMs);
        Assert.IsTrue(t.TrySetAudioValueFromText(HeaderZone.AudioOffset, "+=30"));
        Assert.AreEqual(150, t.Audio.OffsetMs);
        Assert.IsFalse(t.TrySetAudioValueFromText(HeaderZone.AudioOffset, "abc"));

        s.History.Undo();
        Assert.AreEqual(120, t.Audio.OffsetMs);

        t.Audio.ToggleLock();
        t.Audio.SetOffset(999);
        Assert.AreEqual(120, t.Audio.OffsetMs);
        Assert.AreEqual(HeaderZone.None, t.HitTestHeader(t.Layout.ValueX + 5, TimelineViewModel.RowHeight / 2).Zone);

        Assert.IsTrue(t.TrySetAudioValueFromText(HeaderZone.AudioVolume, "50%"));
        Assert.AreEqual(0.5, t.Audio.Volume, 1e-9);
    }

    [TestMethod]
    public void DragAudioBar_ChangesOffset_OneUndoStep_EscRollsBack()
    {
        var (s, t, _, _) = Create(withAudio: true);
        double y = TimelineViewModel.RowHeight / 2;
        int undoBefore = s.History.UndoCount;

        t.GraphPointerPressed(100, y, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(120, y, InputModifiers.None);
        t.GraphPointerMoved(150, y, InputModifiers.None);
        t.GraphPointerReleased(150, y, InputModifiers.None);
        Assert.AreEqual(500, t.Audio.OffsetMs, 1e-9); // 50px / 0.1
        Assert.AreEqual(undoBefore + 1, s.History.UndoCount);

        t.GraphPointerPressed(150, y, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(300, y, InputModifiers.None);
        t.CancelInteraction();
        Assert.AreEqual(500, t.Audio.OffsetMs, 1e-9);

        // 锁定后拖不动
        t.Audio.ToggleLock();
        t.GraphPointerPressed(150, y, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(300, y, InputModifiers.None);
        t.GraphPointerReleased(300, y, InputModifiers.None);
        Assert.AreEqual(500, t.Audio.OffsetMs, 1e-9);
    }
}
