using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Easings;
using Axphi.Presentation.Input;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>
/// 拍号点的选择与删除、Shift 拖动游标的吸附、拖动修改时暂停播放、拖动合成结尾
/// (视口 1000 宽, 0.1 px/ms, 从 0 开始: x = ms / 10, 120 BPM: 1 拍 = 500ms = 50px)。
/// </summary>
[TestClass]
public sealed class TimelineFeedbackTests
{
    private static (DocumentSession S, TimelineViewModel T, FakeAudioEngine E) Create()
    {
        var s = new DocumentSession();
        var e = new FakeAudioEngine();
        var t = Fakes.CreateTimeline(s, e, new ManualTime());
        t.SetViewport(1000, 400);
        t.PxPerMs = 0.1;
        t.ScrollTo(ms: 0, y: 0);
        return (s, t, e);
    }

    private static double CenterY(TimelineViewModel t, TimelineRow row) => row.Top + row.Height / 2 - t.ScrollY;

    private static PropertyRow Expand(TimelineViewModel t, string propId)
    {
        var lineRow = t.Rows.OfType<LineRow>().First();
        if (!lineRow.IsExpanded) t.ToggleExpand(lineRow);
        return t.Rows.OfType<PropertyRow>().First(r => r.Id == propId && r.Owner is not null);
    }

    private static void Click(TimelineViewModel t, double x, double y, InputModifiers mods = InputModifiers.None)
    {
        t.GraphPointerPressed(x, y, mods, PointerButton.Left, 1);
        t.GraphPointerReleased(x, y, mods);
    }

    // ================= 拍号点: 同关键帧一样选择、删除 =================

    /// <summary>第 2 小节 (第 8 拍, 4000ms) 起 3/4, 第 4 小节 (第 14 拍, 7000ms) 起 4/4。</summary>
    private static (DocumentSession S, TimelineViewModel T, double Y) TwoMeterPoints()
    {
        var (s, t, _) = Create();
        Assert.IsTrue(t.SetMeterAtBar(2, new TimeSignature(3, 4)));
        Assert.IsTrue(t.SetMeterAtBar(4, TimeSignature.Common));
        Assert.HasCount(3, s.Chart.Meters.Points);
        t.ExpandAudio(); // 拍号行在音频行里
        return (s, t, CenterY(t, t.Rows.OfType<MeterRow>().Single()));
    }

    [TestMethod]
    public void MeterPoint_ClickSelects_CtrlToggles_DeleteRemovesInOneUndoStep()
    {
        var (s, t, y) = TwoMeterPoints();
        Click(t, 400, y);
        CollectionAssert.AreEquivalent(new[] { 8.0 }, t.SelectedMeterBeats.ToArray());
        Assert.IsTrue(t.MeterMarkers().Single(m => m.Index == 1).Selected);
        Assert.AreEqual(4000, t.Playhead.Ms, "单击还把游标移到拍号点上 (轨道头的数值就改它)");

        Click(t, 700, y, InputModifiers.Ctrl);
        CollectionAssert.AreEquivalent(new[] { 8.0, 14.0 }, t.SelectedMeterBeats.ToArray());
        Click(t, 700, y, InputModifiers.Ctrl);
        CollectionAssert.AreEquivalent(new[] { 8.0 }, t.SelectedMeterBeats.ToArray());
        Click(t, 700, y, InputModifiers.Shift);
        CollectionAssert.AreEquivalent(new[] { 8.0, 14.0 }, t.SelectedMeterBeats.ToArray());

        int undo = s.History.UndoCount;
        Assert.IsTrue(t.DeleteSelectionCommand.CanExecute(null));
        t.DeleteSelectionCommand.Execute(null);
        Assert.HasCount(1, s.Chart.Meters.Points);
        Assert.IsEmpty(t.SelectedMeterBeats);
        Assert.AreEqual(undo + 1, s.History.UndoCount, "一步撤销");
        Assert.AreEqual("删除拍号点", s.History.UndoDescription);

        s.History.Undo();
        CollectionAssert.AreEqual(new[] { 0.0, 8, 14 }, s.Chart.Meters.PointBeats.ToArray());
    }

    [TestMethod]
    public void MeterPoint_ClickEmptySpaceClears_ClickKeyframeReplacesSelection()
    {
        var (s, t, y) = TwoMeterPoints();
        var rot = s.Chart.Lines[0].Properties.Rotation;
        rot.Add(new Keyframe<double>(TimeRef.Beat(2), 5));
        s.MarkDirty();
        double ky = CenterY(t, Expand(t, "rotation"));

        Click(t, 400, y);
        Assert.HasCount(1, t.SelectedMeterBeats);
        Click(t, 250, y); // 拍号行的空白处
        Assert.IsEmpty(t.SelectedMeterBeats);

        Click(t, 400, y);
        Click(t, 100, ky); // 单击关键帧: 只选它
        Assert.IsEmpty(t.SelectedMeterBeats);
        Assert.HasCount(1, t.Selection.Keyframes);
        Click(t, 400, y, InputModifiers.Shift); // Shift 加选拍号点
        Assert.HasCount(1, t.Selection.Keyframes);
        Assert.HasCount(1, t.SelectedMeterBeats);
    }

    [TestMethod]
    public void DeleteKeyframesAndMeterPointsTogether_OneUndoStep_FirstPointKept()
    {
        var (s, t, y) = TwoMeterPoints();
        var rot = s.Chart.Lines[0].Properties.Rotation;
        rot.Add(new Keyframe<double>(TimeRef.Beat(2), 5));
        s.MarkDirty();
        double ky = CenterY(t, Expand(t, "rotation"));

        // 框选: 从拍号行的空白处拖到旋转行的左边, 覆盖第 0 拍的拍号点、第 8 拍的拍号点和第 2 拍的关键帧
        t.GraphPointerPressed(450, y - 5, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(-2, ky + 5, InputModifiers.None);
        t.GraphPointerReleased(-2, ky + 5, InputModifiers.None);
        CollectionAssert.AreEquivalent(new[] { 0.0, 8 }, t.SelectedMeterBeats.ToArray());
        Assert.HasCount(1, t.Selection.Keyframes);

        int undo = s.History.UndoCount;
        t.DeleteSelectionCommand.Execute(null);
        Assert.IsEmpty(rot.Keyframes);
        // 第 0 拍的拍号点不删; 后面的拍号点保持小节号: 仍在第 5 小节开头, 全是 4/4 后是第 16 拍
        CollectionAssert.AreEqual(new[] { 0.0, 16 }, s.Chart.Meters.PointBeats.ToArray());
        Assert.IsFalse(s.Chart.Meters.Bar(3).IsTruncated);
        Assert.AreEqual(4, s.Chart.Meters.StartBarOf(1));
        Assert.AreEqual(undo + 1, s.History.UndoCount);

        s.History.Undo();
        Assert.HasCount(1, rot.Keyframes);
        CollectionAssert.AreEqual(new[] { 0.0, 8, 14 }, s.Chart.Meters.PointBeats.ToArray());
    }

    [TestMethod]
    public void OnlyFirstMeterPointSelected_CannotDelete()
    {
        var (s, t, y) = TwoMeterPoints();
        Click(t, 0, y);
        CollectionAssert.AreEquivalent(new[] { 0.0 }, t.SelectedMeterBeats.ToArray());
        Assert.IsFalse(t.DeleteSelectionCommand.CanExecute(null));
    }

    [TestMethod]
    public void MeterPointContextMenu_SelectsIt_AndDeletes()
    {
        var (s, t, y) = TwoMeterPoints();
        Assert.IsNull(t.MeterPointContextActions(250, y));
        var actions = t.MeterPointContextActions(700, y)!;
        CollectionAssert.AreEquivalent(new[] { 14.0 }, t.SelectedMeterBeats.ToArray());
        Assert.IsFalse(actions.Any(a => a.Header is "新建判定线" or "编组" or "删除"), "只有拍号相关的项");
        actions.First(a => a.Header == "删除拍号点").Execute!();
        CollectionAssert.AreEqual(new[] { 0.0, 8 }, s.Chart.Meters.PointBeats.ToArray());
    }

    // ================= Shift 拖动游标的吸附 =================

    [TestMethod]
    public void ShiftDragPlayheadLeft_SnapsToKeyframeOffTheUnitGrid()
    {
        var (s, t, _) = Create();
        // 2900ms = 第 5.8 拍, 不在网格 (1/4 拍 = 125ms: 2875、3000) 上, 也不在最小单位 (1/32 拍 = 15.625ms) 上
        var rot = s.Chart.Lines[0].Properties.Rotation;
        rot.Add(new Keyframe<double>(TimeRef.Ms(2900), 30));
        s.MarkDirty();
        Expand(t, "rotation");

        t.RulerPointerPressed(350, InputModifiers.Shift);
        t.RulerPointerMoved(320, InputModifiers.Shift);
        t.RulerPointerMoved(288.5, InputModifiers.Shift); // 2885ms: 网格线 2875 更近, 但阈值内有关键帧
        Assert.AreEqual(2900, t.Playhead.Ms, 1e-9);
        Assert.AreSame(rot.Keyframes[0], t.KeyframeAtPlayhead(t.Rows.OfType<PropertyRow>().First(r => r.Id == "rotation")));
        t.RulerPointerReleased();

        // 阈值外: 吸到网格线
        t.RulerPointerPressed(240, InputModifiers.Shift);
        Assert.AreEqual(2375, t.Playhead.Ms, 1e-9);
        t.RulerPointerReleased();
    }

    [TestMethod]
    public void ShiftDragPlayhead_SnapsToKeyframeInCollapsedLine_AndToMeterPoints()
    {
        var (s, t, _) = Create();
        var rot = s.Chart.Lines[0].Properties.Rotation;
        rot.Add(new Keyframe<double>(TimeRef.Ms(2900), 30));
        s.MarkDirty();
        // 判定线折叠着看不到关键帧, 也吸附 (所有关键帧都是吸附目标)
        Assert.IsFalse(t.IsLineExpanded(s.Chart.Lines[0]));
        t.RulerPointerPressed(288.5, InputModifiers.Shift);
        Assert.AreEqual(2900, t.Playhead.Ms, 1e-9);
        t.RulerPointerReleased();

        // 拍号点也是吸附目标
        Assert.IsTrue(t.SetMeterAtBar(1, new TimeSignature(7, 8))); // 第 4 拍 = 2000ms
        t.RulerPointerPressed(207, InputModifiers.Shift); // 2070ms: 网格线 2125 更近, 但阈值内有拍号点
        Assert.AreEqual(2000, t.Playhead.Ms, 1e-9);
        t.RulerPointerReleased();
    }

    // ================= 拖动修改时暂停播放 =================

    [TestMethod]
    public void DraggingKeyframe_PausesPlayback_ProgrammaticCommandsDoNot()
    {
        var (s, t, e) = Create();
        var rot = s.Chart.Lines[0].Properties.Rotation;
        rot.Add(new Keyframe<double>(TimeRef.Beat(2), 5));
        s.MarkDirty();
        double y = CenterY(t, Expand(t, "rotation"));

        t.Playback.Play();
        Assert.IsTrue(t.Playback.IsPlaying);
        // 程序里执行的命令、一次性的事务: 不暂停
        t.SetValue(t.Rows.OfType<PropertyRow>().First(r => r.Id == "opacity"), 0.5);
        using (var tx = s.BeginTransaction("批量"))
        {
            s.Execute(new Core.Editing.KeyframesCommand("x", [new Core.Editing.KeyframeChange(rot, null, new Keyframe<double>(TimeRef.Beat(6), 1))]));
            tx.Commit();
        }
        Assert.IsTrue(t.Playback.IsPlaying);

        // 只按下 (还没拖动) 不暂停
        t.GraphPointerPressed(100, y, InputModifiers.None, PointerButton.Left, 1);
        Assert.IsTrue(t.Playback.IsPlaying);
        t.GraphPointerMoved(150, y, InputModifiers.None);
        Assert.IsFalse(t.Playback.IsPlaying, "开始拖动关键帧时暂停");
        Assert.IsFalse(e.IsPlaying);
        t.GraphPointerReleased(150, y, InputModifiers.None);
    }

    [TestMethod]
    public void RulerClickOrScrub_PausesPlayback_AtTheClickedTime()
    {
        var (_, t, e) = Create();
        // 单击时间尺 (不拖动): 暂停, 游标停在点的地方, 不再继续播放
        t.Playback.Play();
        t.RulerPointerPressed(t.MsToX(3000), InputModifiers.None);
        Assert.IsFalse(t.Playback.IsPlaying, "单击时间尺跳转时暂停");
        Assert.IsFalse(e.IsPlaying);
        t.RulerPointerReleased();
        Assert.AreEqual(3000, t.Playhead.Ms, 1);

        // 拖动游标: 同样暂停, 游标跟着指针
        t.Playback.Play();
        t.RulerPointerPressed(t.MsToX(1000), InputModifiers.None);
        t.RulerPointerMoved(t.MsToX(2000), InputModifiers.None);
        Assert.IsFalse(t.Playback.IsPlaying);
        t.RulerPointerReleased();
        Assert.AreEqual(2000, t.Playhead.Ms, 1);
    }

    [TestMethod]
    public void TickStepping_PausesPlayback_HomeKeepsPlaying()
    {
        var (_, t, _) = Create();
        t.Playhead.Ms = 1000;
        t.Playback.Play();
        t.NextTickCommand.Execute(null);
        Assert.IsFalse(t.Playback.IsPlaying, "逐刻度移动时暂停");
        Assert.IsGreaterThan(1000, t.Playhead.Ms);

        // 跳到开头 (Home) 等跳转: 从新位置接着播放
        t.Playback.Play();
        t.GoToStartCommand.Execute(null);
        Assert.IsTrue(t.Playback.IsPlaying);
        Assert.AreEqual(0, t.Playhead.Ms, 1e-9);
        t.Playback.Pause();
    }

    [TestMethod]
    public void ScrubbingHeaderValue_PausesPlayback()
    {
        var (s, t, _) = Create();
        var row = Expand(t, "rotation");
        double y = CenterY(t, row);
        double x = t.Layout.ValueX + 10;
        t.Playback.Play();
        t.HeaderPointerPressed(x, y, InputModifiers.None, PointerButton.Left, 1);
        Assert.IsTrue(t.Playback.IsPlaying);
        t.HeaderPointerMoved(x + 20, y, InputModifiers.None);
        Assert.IsFalse(t.Playback.IsPlaying);
        t.HeaderPointerReleased(x + 20, y, InputModifiers.None);
        Assert.AreNotEqual(0.0, s.Chart.Lines[0].Properties.Rotation.InitialValue);
    }

    [TestMethod]
    public void DraggingInPreview_AndEditingEasingCurve_PausePlayback()
    {
        var s = new DocumentSession();
        var p = Fakes.CreatePreview(s);
        var playback = p.Timeline.Playback;
        playback.Play();
        p.PointerPressed(1100, 450, InputModifiers.None, PointerButton.Left);
        Assert.IsTrue(playback.IsPlaying);
        p.PointerMoved(1150, 420, InputModifiers.None);
        Assert.IsFalse(playback.IsPlaying, "在预览里拖动判定线时暂停");
        p.PointerReleased();
        Assert.AreNotEqual(Vec2.Zero, s.Chart.Lines[0].Properties.Position.InitialValue);

        string dir = Directory.CreateTempSubdirectory("axphi-pause-").FullName;
        try
        {
            var easing = new EasingPanelViewModel(s, p.Selection, new EasingFavoritesStore(Path.Combine(dir, "fav.json")));
            playback.Play();
            easing.BeginEdit();
            Assert.IsFalse(playback.IsPlaying, "拖动缓动曲线时暂停");
            easing.EndEdit();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [TestMethod]
    public void InteractiveEditSignal_PausesOnlyWhilePlaying()
    {
        var (s, t, _) = Create();
        t.Playhead.Ms = 1234;
        using (var tx = s.BeginInteractiveEdit("拖动"))
            tx.Commit();
        Assert.IsFalse(t.Playback.IsPlaying);
        Assert.AreEqual(1234, t.Playhead.Ms, "没在播放时什么也不做");
    }

    // ================= 合成结尾 =================

    [TestMethod]
    public void DragDurationEnd_ChangesDuration_Snaps_OneUndoStep()
    {
        var (s, t, _) = Create();
        s.Chart.Duration = TimeRef.Ms(8000);
        s.MarkDirty();
        var rot = s.Chart.Lines[0].Properties.Rotation;
        rot.Add(new Keyframe<double>(TimeRef.Ms(6010), 5));
        s.MarkDirty();
        double y = CenterY(t, Expand(t, "rotation")) + 300; // 行下面的空白处
        Assert.IsTrue(t.HitTestDurationEnd(800, y));
        Assert.IsTrue(t.HitTestDurationEnd(803, y));
        Assert.IsFalse(t.HitTestDurationEnd(810, y));
        Assert.Contains("合成结尾", t.DurationTooltip);

        int undo = s.History.UndoCount;
        t.GraphPointerPressed(801, y, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(700, y, InputModifiers.None);
        t.GraphPointerMoved(602, y, InputModifiers.None); // 一直吸附: 吸到关键帧 (6010ms)
        Assert.AreEqual(6010, t.DurationMs, 1e-9);
        t.GraphPointerMoved(552, y, InputModifiers.Shift); // 临时不吸附: 落到最小单位上
        Assert.AreEqual(5515.625, t.DurationMs, 1e-9);
        t.GraphPointerReleased(552, y, InputModifiers.Shift);
        Assert.AreEqual(undo + 1, s.History.UndoCount, "一步撤销");
        Assert.AreEqual("修改时长", s.History.UndoDescription);

        s.History.Undo();
        Assert.AreEqual(8000, t.DurationMs, 1e-9);
    }

    [TestMethod]
    public void DragDurationEnd_EscRollsBack_AndInfiniteLayerEndEdgeKeepsPriority()
    {
        var (s, t, _) = Create();
        s.Chart.Duration = TimeRef.Ms(8000);
        s.MarkDirty();
        double lineY = CenterY(t, t.Rows.OfType<LineRow>().First());
        Assert.IsFalse(t.HitTestDurationEnd(800, lineY), "判定线无限的出点就画在合成结尾, 那里拖动修剪图层");
        double y = lineY + 200;
        t.GraphPointerPressed(800, y, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(900, y, InputModifiers.None);
        Assert.AreEqual(9000, t.DurationMs, 1e-9);
        t.CancelInteraction();
        Assert.AreEqual(8000, t.DurationMs, 1e-9);
    }
}
