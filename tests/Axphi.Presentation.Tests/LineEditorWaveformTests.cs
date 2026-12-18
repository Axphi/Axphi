using Axphi.Core.Audio;
using Axphi.Core.History;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Audio;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Editing;
using Axphi.Presentation.Input;
using Axphi.Presentation.LineEditor;
using Axphi.Presentation.Services;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>
/// 判定线编辑区的音频波形, 以及滚轮方向设置。
/// 视口 1700×1000: 每单位 100 像素, x=0 在 850; 判定线 y=820; 0.25 px/ms; 游标在 0。
/// 假音频引擎每毫秒一帧; 音频 10 秒, 2000~2100ms 是满幅, 其余静音; 音频偏移 300ms (音频开头在 y=745)。
/// </summary>
[TestClass]
public sealed class LineEditorWaveformTests
{
    private const double Cx = 850, Ppu = 100, AudioStartY = 745;

    private static void ImportAudio(DocumentSession s)
    {
        var project = s.Project;
        var data = new byte[10_000];
        Array.Fill(data, (byte)128);
        for (int i = 2000; i < 2100; i++) data[i] = 255;
        var asset = new ProjectAsset("song.ogg", data);
        s.Execute(new SetValueCommand<ProjectAsset?>("导入音频", project, "audio", a => project.Audio = a, project.Audio, asset));
    }

    private static (DocumentSession S, LineEditorViewModel E) Create(bool audio = true, bool visible = true, UserPreferences? prefs = null)
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        var e = new LineEditorViewModel(s, t.Playhead, t.Grid, t.Selection, t, new NoteSelection(s), preferences: prefs);
        e.SetViewport(1700, 1000);
        if (audio)
        {
            ImportAudio(s);
            t.Audio.LoadTask.GetAwaiter().GetResult();
            t.Audio.SetOffset(300);
        }
        e.WaveformVisible = visible;
        return (s, e);
    }

    private static void Drag(LineEditorViewModel e, double x0, double y0, double x1, double y1)
    {
        e.PointerPressed(x0, y0, InputModifiers.None);
        e.PointerMoved((x0 + x1) / 2, (y0 + y1) / 2, InputModifiers.None);
        e.PointerMoved(x1, y1, InputModifiers.None);
        e.PointerReleased(InputModifiers.None);
    }

    // ================= 开关与保存 =================

    [TestMethod]
    public void Toggle_OffByDefault_StoredInProject_NotUndoable_SurvivesSaveAndOpen()
    {
        var (s, e) = Create(visible: false);
        Assert.IsFalse(e.WaveformVisible);
        Assert.IsNull(e.WaveformSampling());
        Assert.AreEqual(0, e.WaveformX);
        Assert.AreEqual(LineEditorViewModel.DefaultWaveformHalfWidth, e.WaveformHalfWidth);

        int redraws = 0;
        e.Invalidated += (_, _) => redraws++;
        string? undo = s.History.UndoDescription;
        e.ToggleWaveformCommand.Execute(null);
        Assert.IsTrue(e.WaveformVisible);
        Assert.IsTrue(s.Metadata.LineEditorWaveform);
        Assert.IsGreaterThan(0, redraws);
        e.WaveformX = -5;
        e.WaveformHalfWidth = 2.5;
        Assert.AreEqual(undo, s.History.UndoDescription); // 不进撤销栈

        var dir = Path.Combine(Path.GetTempPath(), "axphi-wave-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "w.axp");
            s.Save(path);
            var changed = new List<string?>();
            e.PropertyChanged += (_, a) => changed.Add(a.PropertyName);
            s.New();
            Assert.IsFalse(e.WaveformVisible);
            CollectionAssert.Contains(changed, nameof(LineEditorViewModel.WaveformVisible));
            CollectionAssert.Contains(changed, nameof(LineEditorViewModel.WaveformX));

            s.Open(path);
            Assert.IsTrue(e.WaveformVisible);
            Assert.AreEqual(-5, e.WaveformX);
            Assert.AreEqual(2.5, e.WaveformHalfWidth);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [TestMethod]
    public void PositionAndWidth_AreClamped()
    {
        var (_, e) = Create();
        e.WaveformHalfWidth = 100;
        Assert.AreEqual(LineEditorViewModel.MaxWaveformHalfWidth, e.WaveformHalfWidth);
        e.WaveformHalfWidth = 0;
        Assert.AreEqual(LineEditorViewModel.MinWaveformHalfWidth, e.WaveformHalfWidth);
        e.WaveformX = 50;
        Assert.AreEqual(LineEditorViewModel.HalfRange + LineEditorViewModel.WaveformXMargin, e.WaveformX);
        e.WaveformX = double.NaN;
        Assert.AreEqual(LineEditorViewModel.HalfRange + LineEditorViewModel.WaveformXMargin, e.WaveformX);
    }

    // ================= 采样范围 =================

    [TestMethod]
    public void Sampling_AlignedToAudioOffset_OneRowPerPixel()
    {
        var (_, e) = Create();
        var r = e.WaveformSampling()!.Value;
        // 音频开头 (谱面 300ms) 在 y=745; 视口顶端是谱面 3280ms = 音频 2980ms
        Assert.AreEqual(AudioStartY, r.BottomY, 1e-9);
        Assert.AreEqual(1, r.RowPx);
        Assert.AreEqual(4, r.MsPerRow, 1e-9);
        Assert.AreEqual(0, r.StartMs, 1e-9);
        Assert.AreEqual(745, r.Rows);
        Assert.AreEqual((0.0, AudioStartY), e.WaveformSpan());

        var min = new float[r.Rows];
        var max = new float[r.Rows];
        e.WaveformPeaks!.Sample(r.StartMs, r.MsPerRow, min, max);
        // 音频 2050ms 在第 512 行; 它在屏幕上的位置正是谱面 2350ms 的 y
        Assert.IsGreaterThan(0.9, LineEditorViewModel.Amplitude(min[512], max[512]));
        Assert.AreEqual(e.MsToY(2050 + 300), r.BottomY - 512 * r.RowPx - r.RowPx / 2, 1);
        Assert.AreEqual(0, LineEditorViewModel.Amplitude(min[100], max[100]), 1e-6);
    }

    [TestMethod]
    public void Sampling_FollowsZoom_AndStaysOnTheSameRowGridWhileScrolling()
    {
        var (_, e) = Create();
        e.PxPerMs = 0.5;
        var r = e.WaveformSampling()!.Value;
        Assert.AreEqual(2, r.MsPerRow, 1e-9);

        // 游标挪动不到一行: 行仍落在整行的音频时间上 (滚动时波形不闪), 屏幕位置跟着内容走
        e.Playhead.Ms = 1000.7;
        r = e.WaveformSampling()!.Value;
        Assert.AreEqual(0, r.StartMs % r.MsPerRow, 1e-9);
        Assert.AreEqual(e.MsToY(r.StartMs + 300), r.BottomY, 1e-9);
        // 音频开头在视口下面: 从视口底边 (向外取整到整行) 开始画
        Assert.IsGreaterThanOrEqualTo(1000, r.BottomY);
        Assert.IsLessThan(1000 + r.RowPx, r.BottomY);
    }

    [TestMethod]
    public void Sampling_NullWhenHidden_NoAudio_OrOutOfView()
    {
        Assert.IsNull(Create(audio: false).E.WaveformSampling());
        Assert.IsNull(Create(visible: false).E.WaveformSampling());

        var (_, e) = Create();
        e.Playhead.Ms = 30_000; // 音频早已结束
        Assert.IsNull(e.WaveformSampling());
        Assert.AreEqual(WaveformHandle.None, e.WaveformHitTest(Cx, 500));
    }

    // ================= 手柄 =================

    [TestMethod]
    public void HitTest_ThinZonesAtAxisAndEdge_OnlyWhereAudioIs()
    {
        var (_, e) = Create();
        Assert.AreEqual(Cx, e.WaveformAxisScreenX);
        Assert.AreEqual(400, e.WaveformHalfWidthPx);
        Assert.AreEqual(WaveformHandle.Axis, e.WaveformHitTest(Cx + 3, 500));
        Assert.AreEqual(WaveformHandle.None, e.WaveformHitTest(Cx + 6, 500));
        Assert.AreEqual(WaveformHandle.Edge, e.WaveformHitTest(Cx + 403, 500));
        Assert.AreEqual(WaveformHandle.Edge, e.WaveformHitTest(Cx - 398, 500));
        Assert.AreEqual(WaveformHandle.None, e.WaveformHitTest(Cx + 200, 500));
        Assert.AreEqual(WaveformHandle.None, e.WaveformHitTest(Cx, AudioStartY + 20)); // 音频开头之前

        // 位置、宽度是编辑区单位: 整体缩放后手柄跟着内容走
        e.WaveformX = 2;
        e.ZoomView(2, Cx);
        Assert.AreEqual(e.XToScreen(2), e.WaveformAxisScreenX, 1e-9);
        Assert.AreEqual(4 * e.PxPerUnit, e.WaveformHalfWidthPx, 1e-9);
    }

    [TestMethod]
    public void Hover_ShowsHandle_ButNotesWin()
    {
        var (s, e) = Create();
        e.PointerMoved(Cx + 2, 400, InputModifiers.None);
        Assert.AreEqual(WaveformHandle.Axis, e.ActiveWaveformHandle);
        StringAssert.Contains(e.PlacementHint, "波形");
        e.PointerMoved(Cx + 401, 400, InputModifiers.None);
        Assert.AreEqual(WaveformHandle.Edge, e.ActiveWaveformHandle);
        e.PointerExited();
        Assert.AreEqual(WaveformHandle.None, e.ActiveWaveformHandle);

        // 中轴上有 note: 悬停的是 note
        var note = new Note(NoteKind.Tap, TimeRef.Beat(2.5)); // 1250ms → y=507.5
        s.Chart.Lines[0].AddNote(note);
        s.MarkDirty();
        e.PointerMoved(Cx + 2, 507.5, InputModifiers.None);
        Assert.AreEqual(WaveformHandle.None, e.ActiveWaveformHandle);
        Assert.AreEqual(EditorHitPart.Note, e.HitTest(Cx + 2, 507.5).Part);

        // 拖动它移动的是 note, 波形不动
        Drag(e, Cx + 2, 507.5, Cx + 102, 507.5);
        Assert.AreEqual(1, note.Properties.Position.InitialValue.X, 1e-9);
        Assert.AreEqual(0, e.WaveformX);
    }

    [TestMethod]
    public void DragAxis_MovesWaveform_WithoutEditingTheChart()
    {
        var (s, e) = Create();
        string? undo = s.History.UndoDescription;
        Drag(e, Cx + 1, 400, Cx + 151, 405);
        Assert.AreEqual(1.5, e.WaveformX, 1e-9);
        Assert.AreEqual(1.5, s.Metadata.LineEditorWaveformX, 1e-9);
        Assert.AreEqual(undo, s.History.UndoDescription);
        Assert.IsEmpty(s.Chart.Lines[0].Notes);
        Assert.IsFalse(e.IsInteracting);
    }

    [TestMethod]
    public void DragEdge_ChangesWidth_FromEitherSide()
    {
        var (_, e) = Create();
        Drag(e, Cx + 400, 400, Cx + 450, 400);
        Assert.AreEqual(4.5, e.WaveformHalfWidth, 1e-9);
        Drag(e, Cx - 450, 400, Cx - 500, 400);
        Assert.AreEqual(5, e.WaveformHalfWidth, 1e-9);
        Drag(e, Cx + 500, 400, Cx + 300, 400); // 向内收
        Assert.AreEqual(3, e.WaveformHalfWidth, 1e-9);
    }

    [TestMethod]
    public void ClickOnHandle_StillPlacesNote_VerticalDragStillMarquees()
    {
        var (s, e) = Create();
        e.PointerPressed(Cx + 2, 400, InputModifiers.None);
        e.PointerReleased(InputModifiers.None);
        var line = s.Chart.Lines[0];
        Assert.HasCount(1, line.Notes);
        Assert.AreEqual(0, line.Notes[0].Properties.Position.InitialValue.X, 1e-9);
        Assert.AreEqual(0, e.WaveformX);

        // 竖着拖: 框选 (框住刚放的 note), 波形不动
        e.Selection.Clear();
        Drag(e, Cx + 2, 300, Cx - 20, 700);
        Assert.AreEqual(0, e.WaveformX);
        Assert.AreEqual(1, e.Selection.Count);
        Assert.HasCount(1, line.Notes);
    }

    [TestMethod]
    public void EscapeDuringDrag_RestoresWaveform()
    {
        var (_, e) = Create();
        e.WaveformHalfWidth = 3;
        e.PointerPressed(Cx + 300, 400, InputModifiers.None);
        e.PointerMoved(Cx + 380, 400, InputModifiers.None);
        Assert.AreEqual(3.8, e.WaveformHalfWidth, 1e-9);
        Assert.AreEqual(WaveformHandle.Edge, e.ActiveWaveformHandle);
        Assert.IsTrue(e.Escape());
        Assert.AreEqual(3, e.WaveformHalfWidth, 1e-9);
        Assert.IsFalse(e.IsInteracting);
    }

    [TestMethod]
    public void HiddenWaveform_HasNoHandles()
    {
        var (s, e) = Create(visible: false);
        Assert.AreEqual(WaveformHandle.None, e.WaveformHitTest(Cx, 400));
        Drag(e, Cx + 1, 400, Cx + 151, 405); // 普通的横向拖动: 框选
        Assert.AreEqual(0, e.WaveformX);
        Assert.IsEmpty(s.Chart.Lines[0].Notes);
    }

    [TestMethod]
    public void Amplitude_IsSymmetricPeak_Clamped()
    {
        Assert.AreEqual(0.7, LineEditorViewModel.Amplitude(-0.7f, 0.2f), 1e-6);
        Assert.AreEqual(0.4, LineEditorViewModel.Amplitude(-0.1f, 0.4f), 1e-6);
        Assert.AreEqual(1, LineEditorViewModel.Amplitude(-1.5f, 0f), 1e-6);
        Assert.AreEqual(0, LineEditorViewModel.Amplitude(0f, 0f), 1e-6);
    }

    [TestMethod]
    public void SampleAverage_ShowsLoudnessBelowSaturatedPeaks()
    {
        // 前 512ms 满幅 (正好 16 个最细的格子), 其后静音 (每毫秒一帧, 立体声)
        var samples = new float[1024 * 2];
        for (int i = 0; i < 512 * 2; i++) samples[i] = i % 4 < 2 ? 1 : -1;
        var peaks = WaveformPeaks.Build(new AudioClip(samples, 1000, 2));
        var avg = new float[3];
        peaks.SampleAverage(0, 1024, avg.AsSpan(0, 1));
        Assert.AreEqual(0.5, avg[0], 0.05); // 峰值是 1, 平均只有一半
        peaks.SampleAverage(0, 256, avg);
        Assert.AreEqual(1, avg[0], 1e-6);
        Assert.AreEqual(1, avg[1], 1e-6);
        Assert.AreEqual(0, avg[2], 1e-6);
        peaks.SampleAverage(5000, 100, avg); // 音频之外
        Assert.AreEqual(0, avg.Max());
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => peaks.SampleAverage(0, 0, avg));
    }

    // ================= 滚轮方向 =================

    [TestMethod]
    public void Wheel_DefaultUpIsLater_ReversedDownIsLater_ZoomAndPanUnaffected()
    {
        var prefs = new UserPreferences();
        var (_, e) = Create(prefs: prefs);
        e.Playhead.Ms = 2000;
        e.Wheel(1, ctrl: false);
        Assert.IsGreaterThan(2000, e.Playhead.Ms);

        prefs.ReverseLineEditorWheel = true;
        e.Playhead.Ms = 2000;
        e.Wheel(1, ctrl: false);
        Assert.IsLessThan(2000, e.Playhead.Ms);
        e.Playhead.Ms = 2000;
        e.Wheel(-1, ctrl: false);
        Assert.IsGreaterThan(2000, e.Playhead.Ms);

        // Ctrl / Alt 缩放、Shift 平移不受影响
        e.Playhead.Ms = 2000;
        double z = e.PxPerMs;
        e.Wheel(1, ctrl: true);
        Assert.IsGreaterThan(z, e.PxPerMs);
        z = e.PxPerMs;
        e.Wheel(1, ctrl: false, alt: true);
        Assert.IsGreaterThan(z, e.PxPerMs);
        double x0 = e.XToScreen(0);
        e.Wheel(1, ctrl: false, shift: true);
        Assert.IsGreaterThan(x0, e.XToScreen(0));
        Assert.AreEqual(2000, e.Playhead.Ms);
    }

    [TestMethod]
    public void Preferences_RoundTrip_AndToleratesBadFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"axphi-prefs-{Guid.NewGuid():N}.json");
        try
        {
            var p = new UserPreferences(path);
            Assert.IsFalse(p.ReverseLineEditorWheel);
            Assert.IsFalse(File.Exists(path));
            var changed = new List<string?>();
            p.PropertyChanged += (_, a) => changed.Add(a.PropertyName);
            p.ReverseLineEditorWheel = true;
            CollectionAssert.Contains(changed, nameof(UserPreferences.ReverseLineEditorWheel));
            Assert.IsTrue(File.Exists(path));
            Assert.IsTrue(new UserPreferences(path).ReverseLineEditorWheel);

            File.WriteAllText(path, "{ not json");
            Assert.IsFalse(new UserPreferences(path).ReverseLineEditorWheel);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void Settings_EditorPage_BindsWheelDirection()
    {
        var s = new DocumentSession();
        var prefs = new UserPreferences();
        var vm = new ViewModels.SettingsViewModel(s, Fakes.CreatePreview(s), preferences: prefs);
        vm.ShowPage(ViewModels.SettingsViewModel.PageEditor);
        Assert.IsTrue(vm.IsEditorPage);
        Assert.IsFalse(vm.ReverseLineEditorWheel);
        var changed = new List<string?>();
        vm.PropertyChanged += (_, a) => changed.Add(a.PropertyName);
        vm.ReverseLineEditorWheel = true;
        Assert.IsTrue(prefs.ReverseLineEditorWheel);
        CollectionAssert.Contains(changed, nameof(ViewModels.SettingsViewModel.ReverseLineEditorWheel));
        Assert.IsFalse(s.History.CanUndo); // 本机设置, 不进撤销栈
    }
}
