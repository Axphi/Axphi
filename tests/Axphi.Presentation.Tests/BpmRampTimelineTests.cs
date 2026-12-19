using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Input;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>
/// BPM 行上的 BPM 曲线: 连接条、等分数输入、悬停小图、采样滑条、右键菜单、生成的等分尺。
/// 视口 1000 宽, 0.1 px/ms, 从 0 开始: x = ms / 10; 120 BPM: 第 4 拍 = 2000ms = x 200。
/// </summary>
[TestClass]
public sealed class BpmRampTimelineTests
{
    private sealed record Env(DocumentSession S, TimelineViewModel T, PropertyRow Bpm, TempoKeyframe A, TempoKeyframe B)
    {
        public TempoMap Tempo => S.Chart.Tempo;
        public double Y => Bpm.Top + Bpm.Height / 2 - T.ScrollY;

        /// <summary>当前从第 4 拍开始的关键帧 (修改后会换成新的实例)。</summary>
        public TempoKeyframe First => Tempo.Keyframes.Single(k => k.Time == A.Time);
    }

    /// <summary>第 4 拍 120 → 第 8 拍 180; <paramref name="easing"/> 为 null 时是定格 (默认)。</summary>
    private static Env Create(Easing? easing = null, int steps = TempoCurve.DefaultSteps)
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        t.SetViewport(1000, 400);
        t.PxPerMs = 0.1;
        t.ScrollTo(ms: 0, y: 0);
        t.ExpandAudio(); // BPM 在音频行里
        var a = new TempoKeyframe(TimeRef.Beat(4), 120) { Easing = easing ?? Easing.Hold, Steps = steps };
        var b = new TempoKeyframe(TimeRef.Beat(8), 180);
        s.Execute(new KeyframesCommand("加 BPM", [new(s.Chart.TempoProperty, null, a), new(s.Chart.TempoProperty, null, b)]));
        var bpm = t.Rows.OfType<PropertyRow>().Single(r => r.Id == TimelineViewModel.BpmRowId);
        return new Env(s, t, bpm, a, b);
    }

    private static TimelineAction Find(IEnumerable<TimelineAction> actions, string prefix) =>
        actions.First(a => a.Header.StartsWith(prefix, StringComparison.Ordinal));

    // ================= 连接条 =================

    [TestMethod]
    public void Bar_OnlyForNonHoldEasing()
    {
        var e = Create();
        Assert.IsEmpty(e.T.BpmRampBars(), "定格: 没有连接条");

        e.S.Execute(new KeyframesCommand("缓动", [new(e.S.Chart.TempoProperty, e.A, e.A.WithEasing(Easing.Linear))]));
        var bar = e.T.BpmRampBars().Single();
        Assert.AreEqual(200, bar.X0, 1e-9);
        Assert.AreEqual(e.T.MsToX(e.S.Chart.Rulers.ToMs(TimeRef.Beat(8))), bar.X1, 1e-9);
        Assert.IsLessThan(400, bar.X1, "BPM 渐快, 第 8 拍比定格时早");
        Assert.AreEqual("16", bar.Label);
        Assert.IsTrue(bar.ShowLabel);
        Assert.HasCount(15, bar.Ticks, "生成的等分尺: 15 个等分点");
        Assert.AreEqual(e.Y, bar.Top + bar.Height / 2, 1e-9);

        // 改回定格: 条消失
        Assert.IsNotNull(e.T.RemoveBpmRampCurve(e.First));
        Assert.IsEmpty(e.T.BpmRampBars());
        Assert.AreEqual(Easing.Hold, e.First.Easing);
    }

    [TestMethod]
    public void Bar_HiddenWhenBpmRowCollapsed()
    {
        var e = Create(Easing.Linear);
        Assert.HasCount(1, e.T.BpmRampBars());
        e.T.ToggleExpand(e.T.Rows.OfType<AudioRow>().Single());
        Assert.IsEmpty(e.T.BpmRampBars());
    }

    // ================= 等分数 =================

    [TestMethod]
    public void ClickNumber_RequestsInput_TextSetsSteps_OneUndoEach()
    {
        var e = Create(Easing.Linear);
        var bar = e.T.BpmRampBars().Single();
        BpmStepsEdit? request = null;
        Fakes.HostOf(e.T).OnEditBpmSteps += r => request = r;

        double nx = bar.LabelX + bar.LabelWidth / 2;
        Assert.AreEqual(BpmRampZone.Number, e.T.HitTestBpmRamp(nx, e.Y)!.Value.Zone);
        Assert.AreEqual(BpmRampZone.Body, e.T.HitTestBpmRamp(bar.X0 + 5, e.Y)!.Value.Zone);
        e.T.GraphPointerPressed(nx, e.Y, InputModifiers.None, PointerButton.Left, 1);
        e.T.GraphPointerReleased(nx, e.Y, InputModifiers.None);
        Assert.IsNotNull(request);
        Assert.AreSame(e.A, request.From);
        Assert.AreEqual("16", request.Text);

        int undo = e.S.History.UndoCount;
        Assert.IsTrue(e.T.TrySetBpmRampStepsFromText(e.A, " 32 "));
        Assert.AreEqual(32, e.First.Steps);
        Assert.AreEqual(32, e.Tempo.Ramps.Single().Steps);
        Assert.AreEqual(undo + 1, e.S.History.UndoCount);

        // 方向键: 每次 ±1, 各一步撤销
        var k = e.T.SetBpmRampSteps(e.First, e.First.Steps + 1)!;
        k = e.T.SetBpmRampSteps(k, k.Steps + 1)!;
        Assert.AreEqual(34, k.Steps);
        Assert.AreEqual(undo + 3, e.S.History.UndoCount);

        Assert.IsTrue(e.T.TrySetBpmRampStepsFromText(k, "999"));
        Assert.AreEqual(TempoCurve.MaxSteps, e.First.Steps, "超出范围的限制到 256");
        Assert.IsTrue(e.T.TrySetBpmRampStepsFromText(e.First, "1"));
        Assert.AreEqual(TempoCurve.MinSteps, e.First.Steps);
        int before = e.S.History.UndoCount;
        Assert.IsFalse(e.T.TrySetBpmRampStepsFromText(e.First, "abc"));
        Assert.AreEqual(before, e.S.History.UndoCount);

        e.S.History.Undo();
        Assert.AreEqual(TempoCurve.MaxSteps, e.First.Steps);
    }

    [TestMethod]
    public void SelectedKeyframe_StaysSelectedAfterEdit()
    {
        var e = Create(Easing.Linear);
        e.T.Selection.SelectKeyframes([new KeyframeRef(e.S.Chart.TempoProperty, e.A)]);
        var k = e.T.SetBpmRampSteps(e.A, 8)!;
        Assert.AreSame(k, e.T.Selection.Keyframes.Single().Keyframe);
    }

    // ================= 悬停的小图 =================

    [TestMethod]
    public void HoverPopup_CenteredAboveBar_TwoCurves()
    {
        var e = Create(new PresetEasing(EasingPreset.QuadIn), steps: 8);
        e.T.PopupHeadroom = 600; // 时间尺、尺子道和上面的预览区
        var bar = e.T.BpmRampBars().Single();
        Assert.IsNull(e.T.BpmRampPopupView());

        e.T.UpdateBpmRampHover(bar.X0 + 10, e.Y);
        Assert.AreSame(e.A, e.T.HoveredBpmRamp);
        Assert.IsTrue(e.T.BpmRampBars().Single().Hovered);
        var pop = e.T.BpmRampPopupView()!;
        Assert.AreEqual((bar.X0 + bar.X1) / 2, pop.X + pop.Width / 2, 1e-9, "水平居中在两个关键帧中间");
        Assert.IsLessThan(e.Bpm.Top - e.T.ScrollY, pop.Y + pop.Height, "在 BPM 行上方");
        Assert.HasCount(8, pop.Steps);
        Assert.AreEqual(120, pop.Curve[0].Bpm, 1e-9);
        Assert.AreEqual(180, pop.Curve[^1].Bpm, 1e-9);
        Assert.IsTrue(pop.MinBpm <= 120 && pop.MaxBpm >= 180);
        Assert.AreEqual("按拍 · 8 等分", pop.StepsText);
        Assert.AreEqual("积分相等", pop.SamplingText);
        Assert.AreEqual(pop.Width, pop.Height, "正方形");

        // 关键帧上不算悬停在条上; 离开就没有
        e.T.UpdateBpmRampHover(bar.X0, e.Y);
        Assert.IsNull(e.T.BpmRampPopupView());
        e.T.UpdateBpmRampHover(bar.X0 + 10, e.Y);
        e.T.ClearBpmRampHover();
        Assert.IsNull(e.T.BpmRampPopupView());
    }

    [TestMethod]
    public void HoverPopup_GoesBelowWhenNoRoomAbove()
    {
        var e = Create(Easing.Linear);
        e.T.PopupHeadroom = 0;
        var bar = e.T.BpmRampBars().Single();
        e.T.UpdateBpmRampHover(bar.X0 + 10, e.Y);
        var pop = e.T.BpmRampPopupView()!;
        Assert.IsGreaterThanOrEqualTo(e.Bpm.Top - e.T.ScrollY + e.Bpm.Height, pop.Y);
    }

    // ================= 采样方式 =================

    [TestMethod]
    public void BlendSlider_DragIsOneUndoStep_PopupFollows()
    {
        var e = Create(Easing.Linear, steps: 4);
        TempoRamp? opened = null;
        Fakes.HostOf(e.T).OnShowBpmRampEditor += r => opened = r;
        e.T.OpenBpmRampEditor(e.A);
        Assert.AreSame(e.A, opened!.From);
        Assert.AreSame(e.A, e.T.BpmRampEditorRamp!.From);
        Assert.IsNotNull(e.T.BpmRampEditorAnchor());

        int undo = e.S.History.UndoCount;
        e.T.BeginBpmBlendDrag(e.A);
        Assert.IsTrue(e.T.IsDraggingBpmBlend);
        foreach (double v in new[] { 0.1, 0.4, 0.8 })
        {
            e.T.UpdateBpmBlendDrag(v);
            var pop = e.T.BpmRampPopupView()!; // 没有悬停也显示
            Assert.AreEqual(v, pop.Ramp.From.Blend!.Value, 1e-12);
            // 线性 120 → 180, 第 0 份 [120, 135]
            Assert.AreEqual(120 + v * 15, pop.Steps[0], 1e-6, "小图跟着变");
        }
        e.T.EndBpmBlendDrag();
        Assert.IsFalse(e.T.IsDraggingBpmBlend);
        Assert.AreEqual(undo + 1, e.S.History.UndoCount, "一次拖动一步撤销");
        Assert.AreEqual(0.8, e.First.Blend);
        Assert.AreSame(e.First, e.T.BpmRampEditorRamp!.From, "编辑框跟着新的关键帧");

        e.S.History.Undo();
        Assert.IsNull(e.First.Blend);

        // 积分相等 / 直接设置: 各一步
        e.T.OpenBpmRampEditor(e.First);
        e.T.SetBpmRampBlend(e.First, 0.25);
        Assert.AreEqual(0.25, e.First.Blend);
        e.T.SetBpmRampBlend(e.First, null);
        Assert.IsNull(e.First.Blend);
        Assert.AreEqual(undo + 2, e.S.History.UndoCount);

        e.T.CloseBpmRampEditor();
        Assert.IsNull(opened);
        Assert.IsNull(e.T.BpmRampPopupView());
    }

    [TestMethod]
    public void BlendSlider_Cancel_RestoresBefore()
    {
        var e = Create(Easing.Linear);
        e.T.OpenBpmRampEditor(e.A);
        int undo = e.S.History.UndoCount;
        e.T.BeginBpmBlendDrag(e.A);
        e.T.UpdateBpmBlendDrag(0.6);
        e.T.CancelBpmBlendDrag();
        Assert.AreSame(e.A, e.First);
        Assert.AreEqual(undo, e.S.History.UndoCount);
        Assert.AreSame(e.A, e.T.BpmRampEditorRamp!.From);
    }

    [TestMethod]
    public void RampBasisMenu_UndoAndEditTheActualEndpoint()
    {
        var e = Create(Easing.Linear);
        var bar = e.T.BpmRampBars().Single();
        Find(e.T.GraphContextActions(bar.X0 + 10, e.Y), "按秒缓动").Execute!();
        Assert.AreEqual(TempoBasis.Seconds, e.First.Basis);
        e.S.History.Undo();
        Assert.AreEqual(TempoBasis.Beat, e.First.Basis);
        e.T.Playhead.Ms = e.Tempo.BeatToMs(8);
        foreach (int rate in new[] { 0, 20, 40 })
        {
            e.T.SetValue(e.Bpm, (double)rate);
            Assert.HasCount(2, e.Tempo.Keyframes);
            Assert.AreEqual((double)rate, e.T.EditBaseValue(e.Bpm));
            Assert.AreEqual((double)rate, e.T.CurrentValue(e.Bpm));
        }
    }

    [TestMethod]
    public void ContextMenu_OnBar()
    {
        var e = Create(Easing.Linear);
        var bar = e.T.BpmRampBars().Single();
        var menu = e.T.GraphContextActions(bar.X0 + 10, e.Y);
        Assert.IsTrue(Find(menu, "积分相等").IsChecked);
        Assert.IsFalse(Find(menu, "下和 ↔ 上和").IsChecked);
        var steps = Find(menu, "等分数 (当前 16)");
        Assert.IsTrue(steps.Children!.Single(c => c.Header == "16").IsChecked);
        steps.Children!.Single(c => c.Header == "64").Execute!();
        Assert.AreEqual(64, e.First.Steps);

        TempoRamp? opened = null;
        Fakes.HostOf(e.T).OnShowBpmRampEditor += r => opened = r;
        Find(e.T.GraphContextActions(bar.X0 + 10, e.Y), "下和 ↔ 上和").Execute!();
        Assert.IsNotNull(opened);

        Find(e.T.GraphContextActions(bar.X0 + 10, e.Y), "去掉曲线").Execute!();
        Assert.AreEqual(Easing.Hold, e.First.Easing);
        Assert.IsEmpty(e.T.GraphContextActions(bar.X0 + 10, e.Y), "没有条了, 空白处没有菜单");
    }

    [TestMethod]
    public void DoubleClickBody_OpensSamplingEditor()
    {
        var e = Create(Easing.Linear);
        var bar = e.T.BpmRampBars().Single();
        TempoRamp? opened = null;
        Fakes.HostOf(e.T).OnShowBpmRampEditor += r => opened = r;
        e.T.GraphPointerPressed(bar.X0 + 10, e.Y, InputModifiers.None, PointerButton.Left, 2);
        e.T.GraphPointerReleased(bar.X0 + 10, e.Y, InputModifiers.None);
        Assert.AreSame(e.A, opened!.From);
    }

    // ================= 生成的等分尺 =================

    [TestMethod]
    public void GeneratedRuler_IsDerived_NotASnapTarget_ShownInLowestLaneRow()
    {
        var e = Create(Easing.Linear, steps: 3);
        Assert.IsFalse(e.S.Chart.Rulers.Rulers.Any(r => !r.IsRoot), "不是独立的尺子对象");

        var ramp = e.Tempo.Ramps.Single();
        double boundary = ramp.BoundaryMs[1]; // 第 4 + 4/3 拍, 不在 1/32 拍的网格上
        Assert.AreNotEqual(0, (4 + 4.0 / 3) * 32 % 1, 1e-6);
        var snapped = e.T.Snapper.Snap(boundary, e.S.Chart.Rulers, e.T.PxPerMs, thresholdPx: 50);
        Assert.AreEqual(RulerId.Beat, snapped.Ruler);
        Assert.AreNotEqual(boundary, e.S.Chart.Rulers.ToMs(snapped), 1e-3, "不会吸到生成的等分点上");

        // 尺子道: 最下面多一排, 淡色的生成尺
        e.T.RulerLaneExpanded = true;
        var bars = e.T.GeneratedRulerBars();
        Assert.AreEqual(0, bars.Single().Row, "没有派生尺子时在第 0 排");
        Assert.HasCount(2, bars.Single().Ticks);
        double ly = TimelineViewModel.RulerLaneRowTop(0) + TimelineViewModel.RulerLaneBarHeight / 2;
        StringAssert.StartsWith(e.T.RulerLaneTooltip(bars.Single().X0 + 5, ly), "BPM 曲线生成的等分尺: 第 2 小节, 3 等分");
        Assert.IsNull(e.T.HitTestRulerLane(bars.Single().X0 + 5, ly), "不能拖动、不能当派生尺子编辑");
        StringAssert.StartsWith(e.T.RulerLaneContextActions(bars.Single().X0 + 5, ly)[0].Header, "BPM 曲线");

        // 有派生尺子时排在它们下面
        double heightWithRamp = e.T.RulerLaneHeight;
        e.S.Execute(new AddRulersCommand(e.S.Chart.Rulers,
            [new Ruler { Id = new RulerId("R1"), Start = TimeRef.Beat(4), End = TimeRef.Beat(8), DivisionsPerBeat = 3, Beats = 4 }], "连音"));
        Assert.AreEqual(1, e.T.GeneratedRulerBars().Single().Row);
        Assert.IsGreaterThan(heightWithRamp, e.T.RulerLaneHeight);
    }
}
