using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Input;
using Axphi.Presentation.Services;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>
/// 拖动 BPM 关键帧的三种方式 (<see cref="TempoDragMode"/>)。视口 1000 宽, 0.1 px/ms, 从 0 开始; 测试里一直吸附 (Shift 不吸附)。
/// 冻结网格: 拖动中时间线按拖动开始时的 BPM 画 (网格不动), 关键帧沿着这个网格移动、吸附; 松开后按新的 BPM 重新排布, 抓着的关键帧留在指针下。
/// 实时 B (默认): 关键帧放在"放上去以后画在指针下"的位置; 实时 A: 按当前网格放, 再把鼠标移到关键帧上。实时方式下游标跟着拍走。
/// </summary>
[TestClass]
public sealed class BpmKeyframeDragTests
{
    private sealed record Env(DocumentSession S, TimelineViewModel T, PropertyRow Bpm, TempoKeyframe A, TempoKeyframe B)
    {
        public TempoMap Tempo => S.Chart.Tempo;
        public double Y => Bpm.Top + Bpm.Height / 2 - T.ScrollY;

        /// <summary>现在第 <paramref name="beat"/> 拍在时间线上的 x。</summary>
        public double BeatX(double beat) => T.MsToX(T.Rulers.ToMs(TimeRef.Beat(beat)));

        /// <summary>小节线的 x (4/4 拍: 第 n 小节在第 4(n−1) 拍)。</summary>
        public double[] BarLines() => T.BeatGrid().Where(g => g.Level == 3).Select(g => g.X).ToArray();
    }

    /// <summary>第 4 拍 120 (线性曲线) → 第 8 拍 180。</summary>
    private static Env Create(TempoDragMode mode = TempoDragMode.FrozenGrid)
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        t.Preferences.TempoDragMode = mode;
        t.SetViewport(1000, 400);
        t.PxPerMs = 0.1;
        t.ScrollTo(ms: 0, y: 0);
        t.ExpandAudio(); // BPM 在音频行里
        var a = new TempoKeyframe(TimeRef.Beat(4), 120) { Easing = Easing.Linear };
        var b = new TempoKeyframe(TimeRef.Beat(8), 180);
        s.Execute(new KeyframesCommand("加 BPM", [new(s.Chart.TempoProperty, null, a), new(s.Chart.TempoProperty, null, b)]));
        var bpm = t.Rows.OfType<PropertyRow>().Single(r => r.Id == TimelineViewModel.BpmRowId);
        return new Env(s, t, bpm, a, b);
    }

    /// <summary>按在 <paramref name="fromX"/>, 分几步拖到 <paramref name="toX"/> (不松开)。</summary>
    private static void DragTo(Env e, double fromX, double toX, InputModifiers mods = InputModifiers.None)
    {
        e.T.GraphPointerPressed(fromX, e.Y, InputModifiers.None, PointerButton.Left, 1);
        for (int i = 1; i <= 10; i++) e.T.GraphPointerMoved(fromX + (toX - fromX) * i / 10, e.Y, mods);
    }

    private static void AssertSame(double[] expected, double[] actual, string message)
    {
        Assert.HasCount(expected.Length, actual, message);
        for (int i = 0; i < expected.Length; i++) Assert.AreEqual(expected[i], actual[i], 1e-9, message);
    }

    [TestMethod]
    public void DuringDrag_GridAndOtherThingsStayPut()
    {
        var e = Create();
        var bars = e.BarLines();
        double ax = e.BeatX(4), bx = e.BeatX(8);
        var ramp = e.T.BpmRampBars().Single();

        e.T.GraphPointerPressed(bx, e.Y, InputModifiers.None, PointerButton.Left, 1);
        for (double x = bx + 5; x <= bx + 300; x += 5)
        {
            e.T.GraphPointerMoved(x, e.Y, InputModifiers.Shift); // 测试里一直吸附: Shift 不吸附
            Assert.IsTrue(e.T.IsTempoFrozen);
            AssertSame(bars, e.BarLines(), "小节线不动");
            Assert.AreEqual(ax, e.BeatX(4), 1e-9, "前一个关键帧不动");
            var bar = e.T.BpmRampBars().Single();
            Assert.AreEqual(ramp.X0, bar.X0, 1e-9, "连接条的起点不动");
            var moved = e.Tempo.Keyframes.Single(k => !ReferenceEquals(k, e.A));
            Assert.AreEqual(e.T.MsToX(e.T.Rulers.ToMs(moved.Time)), bar.X1, 1e-9, "连接条的终点跟着被拖的关键帧");
            Assert.AreEqual(x, bar.X1, 50.0 / 32 + 1e-9, "被拖的关键帧在指针下 (最小单位以内)");
        }
        Assert.AreNotEqual(e.B.Time, e.Tempo.Keyframes.Single(k => !ReferenceEquals(k, e.A)).Time, "谱面实时修改");
        e.T.CancelInteraction();
    }

    [TestMethod]
    public void DropOnFrozenBarLine_WithSnapping_LandsOnThatBarsBeat()
    {
        var e = Create();
        double bar4 = e.BeatX(12); // 第 4 小节线 (拖动前画出来的位置)
        Assert.IsTrue(e.BarLines().Any(x => Math.Abs(x - bar4) < 1e-9));

        DragTo(e, e.BeatX(8), bar4 + 3); // 差 3 像素, 吸附 (测试里一直吸附)
        e.T.GraphPointerReleased(bar4 + 3, e.Y, InputModifiers.None);

        var moved = e.Tempo.Keyframes.Single(k => !ReferenceEquals(k, e.A));
        Assert.AreEqual(TimeRef.Beat(12), moved.Time);
        Assert.AreEqual(180, moved.Bpm);
        Assert.IsFalse(e.T.IsTempoFrozen);
    }

    [TestMethod]
    public void Release_KeepsKeyframeUnderPointer_ThenRelaysOut()
    {
        var e = Create();
        double bar4 = e.BeatX(12);
        double scroll = e.T.ScrollMs;
        DragTo(e, e.BeatX(8), bar4);
        e.T.GraphPointerReleased(bar4, e.Y, InputModifiers.None);

        var moved = e.Tempo.Keyframes.Single(k => !ReferenceEquals(k, e.A));
        Assert.AreEqual(TimeRef.Beat(12), moved.Time);
        // 曲线变长了 (8 拍从 120 加速到 180), 第 12 拍比拖动前晚: 视图跟着滚动, 关键帧还在指针下
        Assert.IsGreaterThan(scroll, e.T.ScrollMs);
        Assert.AreEqual(bar4, e.T.MsToX(e.S.Chart.Rulers.ToMs(moved.Time)), 1e-6);
        Assert.AreEqual(bar4, e.BeatX(12), 1e-6, "第 4 小节线也还在那里");
        Assert.AreEqual(bar4, e.T.BpmRampBars().Single().X1, 1e-6);
        // 网格按新的 BPM: 第 4 拍处的关键帧随视图移动
        Assert.AreEqual(e.T.MsToX(e.S.Chart.Rulers.ToMs(TimeRef.Beat(4))), e.BeatX(4), 1e-9);
    }

    [TestMethod]
    public void Escape_RestoresEverything()
    {
        var e = Create();
        var bars = e.BarLines();
        double scroll = e.T.ScrollMs;
        DragTo(e, e.BeatX(8), e.BeatX(12));
        e.T.CancelInteraction();

        Assert.IsFalse(e.T.IsTempoFrozen);
        Assert.AreSame(e.A, e.Tempo.Keyframes[0]);
        Assert.AreSame(e.B, e.Tempo.Keyframes[1]);
        Assert.AreEqual(scroll, e.T.ScrollMs);
        AssertSame(bars, e.BarLines(), "网格回到原样");
    }

    [TestMethod]
    [DataRow(TempoDragMode.FrozenGrid)]
    [DataRow(TempoDragMode.KeyframeFollowsPointer)]
    [DataRow(TempoDragMode.PointerFollowsKeyframe)]
    public void Drag_IsOneUndoStep(TempoDragMode mode)
    {
        var e = Create(mode);
        double to = e.BeatX(12);
        DragTo(e, e.BeatX(8), to);
        e.T.GraphPointerReleased(to, e.Y, InputModifiers.None);
        var dropped = e.Tempo.Keyframes.Single(k => !ReferenceEquals(k, e.A)).Time;
        Assert.AreNotEqual(e.B.Time, dropped);

        e.S.History.Undo();
        Assert.AreSame(e.A, e.Tempo.Keyframes[0]);
        Assert.AreSame(e.B, e.Tempo.Keyframes[1]);
        e.S.History.Undo();
        Assert.IsEmpty(e.Tempo.Keyframes, "再撤销一步就是加 BPM 之前");
        e.S.History.Redo();
        e.S.History.Redo();
        Assert.AreEqual(dropped, e.Tempo.Keyframes.Single(k => !ReferenceEquals(k, e.A)).Time);
    }

    [TestMethod]
    public void MixedSelection_OtherKeyframesMoveAlongFrozenGridToo()
    {
        var e = Create();
        var rot = e.S.Chart.Lines[0].Properties.Rotation;
        var r = new Keyframe<double>(TimeRef.Beat(10), 5);
        rot.Add(r);
        e.S.MarkDirty();
        var lineRow = e.T.Rows.OfType<LineRow>().First();
        if (!lineRow.IsExpanded) e.T.ToggleExpand(lineRow);
        var rotRow = e.T.Rows.OfType<PropertyRow>().First(p => p.Id == "rotation");
        double ry = rotRow.Top + rotRow.Height / 2 - e.T.ScrollY;

        // 选中第 8 拍的 BPM 关键帧, Shift 加选第 10 拍的旋转关键帧, 再按住 BPM 关键帧拖到第 12 拍
        e.T.GraphPointerPressed(e.BeatX(8), e.Y, InputModifiers.None, PointerButton.Left, 1);
        e.T.GraphPointerReleased(e.BeatX(8), e.Y, InputModifiers.None);
        e.T.GraphPointerPressed(e.BeatX(10), ry, InputModifiers.Shift, PointerButton.Left, 1);
        e.T.GraphPointerReleased(e.BeatX(10), ry, InputModifiers.Shift);
        Assert.HasCount(2, e.T.Selection.Keyframes);
        DragTo(e, e.BeatX(8), e.BeatX(12));
        Assert.AreEqual(TimeRef.Beat(14), rot.Keyframes.Single().Time, "按冻结的网格一起平移 4 拍");
        e.T.GraphPointerReleased(e.BeatX(12), e.Y, InputModifiers.None);

        Assert.AreEqual(TimeRef.Beat(12), e.Tempo.Keyframes.Single(k => !ReferenceEquals(k, e.A)).Time);
        Assert.AreEqual(TimeRef.Beat(14), rot.Keyframes.Single().Time, "松开后还在第 14 拍");
    }

    [TestMethod]
    public void Frozen_PlayheadStaysDuringDrag_KeepsItsBeatOnRelease()
    {
        var e = Create();
        e.T.Playhead.Ms = e.S.Chart.Rulers.ToMs(TimeRef.Beat(10));
        double ms0 = e.T.Playhead.Ms;
        DragTo(e, e.BeatX(8), e.BeatX(12));
        Assert.AreEqual(ms0, e.T.Playhead.Ms, "拖动中游标不动 (网格也不动)");
        e.T.GraphPointerReleased(e.BeatX(12), e.Y, InputModifiers.None);
        Assert.AreEqual(e.S.Chart.Rulers.ToMs(TimeRef.Beat(10)), e.T.Playhead.Ms, 1e-9, "松开后还在第 10 拍");
        Assert.AreNotEqual(ms0, e.T.Playhead.Ms, 1e-6);
    }

    [TestMethod]
    public void Preference_DefaultsToLiveB_AndIsSaved()
    {
        Assert.AreEqual(TempoDragMode.KeyframeFollowsPointer, new Services.UserPreferences().TempoDragMode);
        var path = Path.Combine(Path.GetTempPath(), $"axphi-prefs-{Guid.NewGuid():N}.json");
        try
        {
            var p = new Services.UserPreferences(path) { TempoDragMode = TempoDragMode.FrozenGrid };
            StringAssert.Contains(File.ReadAllText(path), "\"tempoDragMode\": \"FrozenGrid\"");
            Assert.AreEqual(TempoDragMode.FrozenGrid, new Services.UserPreferences(path).TempoDragMode);
            File.WriteAllText(path, "{ \"tempoDragMode\": 9 }");
            Assert.AreEqual(TempoDragMode.KeyframeFollowsPointer, new Services.UserPreferences(path).TempoDragMode, "不认识的值回到默认");
            File.WriteAllText(path, "{ \"tempoDragMode\": \"PointerFollowsKeyframe\" }");
            Assert.AreEqual(TempoDragMode.KeyframeFollowsPointer, new Services.UserPreferences(path).TempoDragMode, "实时 A 是实验功能: 存过的回到实时 B");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void Settings_LiveA_IsListedAsExperimental_NotSelectable()
    {
        var a = ViewModels.SettingsViewModel.TempoDragModes.Single(o => o.Value == TempoDragMode.PointerFollowsKeyframe);
        Assert.IsFalse(a.Enabled);
        StringAssert.Contains(a.Name, "实验功能");
        Assert.IsTrue(ViewModels.SettingsViewModel.TempoDragModes.Where(o => o != a).All(o => o.Enabled));

        var s = new DocumentSession();
        var prefs = new Services.UserPreferences();
        var vm = new ViewModels.SettingsViewModel(s, Fakes.CreatePreview(s), preferences: prefs);
        Assert.AreEqual(TempoDragMode.KeyframeFollowsPointer, vm.SelectedTempoDragMode!.Value, "默认实时 B");
        vm.SelectedTempoDragMode = a;
        Assert.AreEqual(TempoDragMode.KeyframeFollowsPointer, prefs.TempoDragMode, "选不了实时 A");
        vm.SelectedTempoDragMode = ViewModels.SettingsViewModel.TempoDragModes.Single(o => o.Value == TempoDragMode.FrozenGrid);
        Assert.AreEqual(TempoDragMode.FrozenGrid, prefs.TempoDragMode);
    }

    // ================= 实时方式 =================

    /// <summary>第 8 拍的关键帧放到第 <paramref name="beat"/> 拍时, 第 <paramref name="at"/> 拍画在哪里 (独立算一遍)。</summary>
    private static double XIfMoved(Env e, double beat, double at)
    {
        var m = new TempoMap(120);
        m.SetKeyframes([e.A, new TempoKeyframe(TimeRef.Beat(beat), 180)]);
        return e.T.MsToX(new RulerGraph(m).ToMs(TimeRef.Beat(at)));
    }

    [TestMethod]
    public void LiveB_KeyframeStaysUnderPointer_GridMovesLive()
    {
        var e = Create(TempoDragMode.KeyframeFollowsPointer);
        double bar4 = e.BeatX(12);
        double bx = e.BeatX(8);
        e.T.GraphPointerPressed(bx, e.Y, InputModifiers.None, PointerButton.Left, 1);
        for (double x = bx + 5; x <= bx + 300; x += 5)
        {
            e.T.GraphPointerMoved(x, e.Y, InputModifiers.Shift); // 不吸附
            Assert.IsFalse(e.T.IsTempoFrozen);
            var moved = e.Tempo.Keyframes.Single(k => !ReferenceEquals(k, e.A));
            // 最小单位 1/32 拍, 最慢 120 BPM 时 1.5625 像素
            Assert.AreEqual(x, e.T.MsToX(e.S.Chart.Rulers.ToMs(moved.Time)), 50.0 / 32 + 1e-9, "关键帧 (按新的 BPM) 画在指针下");
            Assert.AreEqual(e.T.MsToX(e.S.Chart.Rulers.ToMs(moved.Time)), e.T.BpmRampBars().Single().X1, 1e-9);
        }
        Assert.AreNotEqual(bar4, e.BeatX(12), 1, "网格实时移动");
        e.T.CancelInteraction();
    }

    [TestMethod]
    public void LiveB_SnapsToWhereTheBarLineWillBe()
    {
        var e = Create(TempoDragMode.KeyframeFollowsPointer);
        double before = e.BeatX(12);
        double after = XIfMoved(e, 12, 12); // 关键帧放到第 4 小节线上以后, 第 4 小节线画在这里
        Assert.IsGreaterThan(2 * Snapper.DefaultThresholdPx, Math.Abs(after - before), "和拖动前的小节线位置差得够远, 测试才有意义");

        DragTo(e, e.BeatX(8), after + 3); // 差 3 像素, 吸附
        var moved = e.Tempo.Keyframes.Single(k => !ReferenceEquals(k, e.A));
        Assert.AreEqual(TimeRef.Beat(12), moved.Time);
        Assert.AreEqual(after, e.BeatX(12), 1e-9, "第 4 小节线就在那里, 和关键帧重合");
        e.T.GraphPointerReleased(after + 3, e.Y, InputModifiers.None);
        Assert.AreEqual(TimeRef.Beat(12), e.Tempo.Keyframes.Single(k => !ReferenceEquals(k, e.A)).Time);
        Assert.AreEqual(0, e.T.ScrollMs, "实时方式松开后不用滚动");

        // 指针在拖动前的第 4 小节线上: 不会吸到第 4 小节 (那里放上去以后小节线不在指针下)
        var e2 = Create(TempoDragMode.KeyframeFollowsPointer);
        DragTo(e2, e2.BeatX(8), before);
        Assert.AreNotEqual(TimeRef.Beat(12), e2.Tempo.Keyframes.Single(k => !ReferenceEquals(k, e2.A)).Time);
        e2.T.CancelInteraction();
    }

    [TestMethod]
    [DataRow(TempoDragMode.KeyframeFollowsPointer)]
    [DataRow(TempoDragMode.PointerFollowsKeyframe)]
    public void Live_PlayheadKeepsItsBeat_EscRestoresIt(TempoDragMode mode)
    {
        var e = Create(mode);
        e.T.Playhead.Ms = e.S.Chart.Rulers.ToMs(TimeRef.Beat(10));
        double ms0 = e.T.Playhead.Ms;

        DragTo(e, e.BeatX(8), e.BeatX(8) + 150);
        Assert.AreNotEqual(ms0, e.T.Playhead.Ms, 1e-6, "BPM 变了, 游标的毫秒跟着变");
        Assert.AreEqual(e.S.Chart.Rulers.ToMs(TimeRef.Beat(10)), e.T.Playhead.Ms, 1e-9, "游标还在第 10 拍");
        e.T.CancelInteraction();
        Assert.AreEqual(ms0, e.T.Playhead.Ms, "Esc: 游标回到原处");
        Assert.AreSame(e.B, e.Tempo.Keyframes[1]);

        DragTo(e, e.BeatX(8), e.BeatX(8) + 150);
        double end = e.T.Playhead.Ms;
        e.T.GraphPointerReleased(e.BeatX(8) + 150, e.Y, InputModifiers.None);
        Assert.AreEqual(end, e.T.Playhead.Ms, "松开后游标留在拖动结束时的位置");
        Assert.AreEqual(e.S.Chart.Rulers.ToMs(TimeRef.Beat(10)), e.T.Playhead.Ms, 1e-9);
    }

    [TestMethod]
    public void LiveA_ReportsPointerCorrection_ToTheKeyframe()
    {
        var e = Create(TempoDragMode.PointerFollowsKeyframe);
        double bx = e.BeatX(8);
        double x = bx + 100;
        double beatUnderPointer = e.T.Rulers.ToLocal(RulerId.Beat, e.T.XToMs(x)); // 按当前画出来的网格
        e.T.GraphPointerPressed(bx, e.Y, InputModifiers.None, PointerButton.Left, 1);
        e.T.GraphPointerMoved(bx + 50, e.Y, InputModifiers.Shift);
        e.T.TakePointerCorrection();
        beatUnderPointer = e.T.Rulers.ToLocal(RulerId.Beat, e.T.XToMs(x));
        e.T.GraphPointerMoved(x, e.Y, InputModifiers.Shift); // 不吸附

        var moved = e.Tempo.Keyframes.Single(k => !ReferenceEquals(k, e.A));
        Assert.AreEqual(Math.Round(beatUnderPointer * 32) / 32, e.T.Rulers.ToBeat(moved.Time), 1e-9, "放在移动前指针处的拍上");
        double kx = e.T.MsToX(e.S.Chart.Rulers.ToMs(moved.Time));
        double dx = e.T.TakePointerCorrection();
        Assert.AreEqual(kx - x, dx, 1e-9, "把鼠标移到关键帧上");
        Assert.IsGreaterThan(5, dx, "曲线变长, 关键帧跑到指针右边");
        Assert.AreEqual(0, e.T.TakePointerCorrection(), "取出后清零");

        // 鼠标移过去以后: 指针就在关键帧上, 不再变
        e.T.GraphPointerMoved(x + dx, e.Y, InputModifiers.Shift);
        Assert.AreSame(moved, e.Tempo.Keyframes.Single(k => !ReferenceEquals(k, e.A)));
        Assert.AreEqual(0, e.T.TakePointerCorrection(), 1e-9);
        e.T.CancelInteraction();
    }
}
