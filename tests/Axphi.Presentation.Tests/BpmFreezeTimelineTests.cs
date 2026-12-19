using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Input;
using Axphi.Presentation.Services;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>
/// 时间线上 BPM 为 0 的冻结: 网格 (冻结之前照常画, 冻结里没有线, 冻结结束处再画冻结那一拍的线)、淡色、吸附到冻结结束点、
/// 拖动冻结之后的 BPM 关键帧 (三种方式都不会拖丢)、BPM 曲线终点是 0 时的浮出小图。
/// 视口 1000 宽, 0.1 px/ms, 从 0 开始: 第 4 拍 120 (x = 200), 第 12 拍 0 (x = 600)。
/// </summary>
[TestClass]
public sealed class BpmFreezeTimelineTests
{
    private sealed record Env(DocumentSession S, TimelineViewModel T, PropertyRow Bpm)
    {
        public TempoMap Tempo => S.Chart.Tempo;
        public double Y => Bpm.Top + Bpm.Height / 2 - T.ScrollY;
    }

    /// <param name="ramp">第 4 拍的关键帧是线性曲线 (否则定格)。</param>
    /// <param name="resumeMs">不为 null 时在 T0 的这一毫秒加一个 150 的关键帧 (结束冻结)。</param>
    private static Env Create(bool ramp = false, double? resumeMs = null, TempoDragMode mode = TempoDragMode.KeyframeFollowsPointer)
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        t.Preferences.TempoDragMode = mode;
        t.SetViewport(1000, 400);
        t.PxPerMs = 0.1;
        t.ScrollTo(ms: 0, y: 0);
        t.ExpandAudio();
        var keys = new List<KeyframeChange>
        {
            new(s.Chart.TempoProperty, null, new TempoKeyframe(TimeRef.Beat(4), 120) { Easing = ramp ? Easing.Linear : Easing.Hold }),
            new(s.Chart.TempoProperty, null, new TempoKeyframe(TimeRef.Beat(12), 0)),
        };
        if (resumeMs is { } r) keys.Add(new(s.Chart.TempoProperty, null, new TempoKeyframe(TimeRef.Ms(r), 150)));
        s.Execute(new KeyframesCommand("加 BPM", keys));
        var bpm = t.Rows.OfType<PropertyRow>().Single(row => row.Id == TimelineViewModel.BpmRowId);
        return new Env(s, t, bpm);
    }

    [TestMethod]
    public void FrozenInterior_RejectsAnimationButAcceptsAResumePoint()
    {
        var e = Create();
        var line = e.S.Chart.Lines[0];
        e.T.ExpandLine(line);
        var row = e.T.Rows.OfType<PropertyRow>().First(r => r.Id == "rotation");
        e.T.Playhead.Ms = 8200;
        int before = e.S.History.UndoCount;
        e.T.ToggleKeyframeAtPlayhead(row);
        Assert.AreEqual(before, e.S.History.UndoCount);
        Assert.IsEmpty(line.Properties.Rotation.Keyframes);
        e.T.SetValue(e.Bpm, 150d);
        Assert.AreEqual(8200, e.Tempo.Freezes.Single().EndMs);
        e.T.ToggleKeyframeAtPlayhead(row);
        Assert.HasCount(1, line.Properties.Rotation.Keyframes);
    }

    // ================= 网格 =================

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void EndlessFreeze_GridBeforeItStillDrawn(bool ramp)
    {
        var e = Create(ramp);
        double freezeX = e.T.MsToX(e.Tempo.Freezes.Single().StartMs);
        var grid = e.T.BeatGrid();
        Assert.IsNotEmpty(grid, "BPM 变成 0 之后网格不会全部消失");
        Assert.IsTrue(grid.Any(g => g.Level == 3 && Math.Abs(g.X) < 1e-9), "第 0 拍 (第一个关键帧之前) 的小节线");
        Assert.IsTrue(grid.Any(g => Math.Abs(g.X - 200) < 1e-9), "第 4 拍");
        if (freezeX < 1000) Assert.IsTrue(grid.Any(g => Math.Abs(g.X - freezeX) < 1e-6), "冻结的那一拍");
        Assert.IsTrue(grid.All(g => double.IsFinite(g.X) && g.X <= freezeX + 1e-6), "冻结里没有线");
    }

    [TestMethod]
    public void EndlessFreeze_ScrolledIntoTheFreeze_NoLinesNoCrash()
    {
        var e = Create();
        e.T.ScrollTo(ms: 20000, y: 0);
        Assert.IsEmpty(e.T.BeatGrid());
        var span = e.T.FrozenSpans().Single();
        Assert.IsLessThanOrEqualTo(0, span.X0);
        Assert.IsGreaterThanOrEqualTo(1000, span.X1);
    }

    [TestMethod]
    public void Hold_120_0_150_FreezeTintedAndBeatLineAtResume()
    {
        var e = Create(resumeMs: 9000);
        var grid = e.T.BeatGrid();
        Assert.IsFalse(grid.Any(g => g.X > 600 + 1e-6 && g.X < 900 - 1e-6), "冻结里没有线");
        var bar4 = grid.Where(g => Math.Abs(g.X - 600) < 1e-6).ToList();
        Assert.IsTrue(bar4.Any(g => g.Level == 3 && g.Label == "4"), "第 4 小节线在冻结起点");
        var resume = grid.Single(g => Math.Abs(g.X - 900) < 1e-6);
        Assert.AreEqual(3, resume.Level, "冻结结束处再画一条第 4 小节线 (不写标签)");
        Assert.IsNull(resume.Label);
        Assert.IsTrue(grid.Any(g => Math.Abs(g.X - 940) < 1e-6), "之后按 150 BPM: 第 13 拍在 9400 ms");
        Assert.AreEqual((600.0, 900.0), e.T.FrozenSpans().Single());
    }

    // ================= 吸附 / 放置 =================

    [TestMethod]
    public void FreezeEnd_IsASnapAndPlaceTarget()
    {
        var e = Create(resumeMs: 9000.4);
        var rulers = e.S.Chart.Rulers;
        var end = TimeRef.Ms(9000.4);
        Assert.AreEqual(end, e.T.Snapper.Place(9000.3, rulers), "冻结里: 比取整更近");
        Assert.AreEqual(end, e.T.Snapper.Place(9000.45, rulers), "冻结刚结束: 比下一个最小单位近");
        Assert.AreEqual(TimeRef.Ms(8000), e.T.Snapper.Place(8000.2, rulers), "冻结中间仍是整毫秒");
        Assert.IsTrue(e.T.Snapper.TrySnap(9030, rulers, e.T.PxPerMs, out var snapped, out _));
        Assert.AreEqual(end, snapped, "吸附: 冻结结束点比下一条拍线近");
        Assert.IsTrue(e.T.Snapper.TrySnap(8975, rulers, e.T.PxPerMs, out snapped, out _));
        Assert.AreEqual(end, snapped);
        Assert.AreEqual(9000.4, rulers.ToMs(snapped), 1e-9);
    }

    // ================= 拖动冻结之后的 BPM 关键帧 =================

    private static TempoKeyframe Resume(Env e) => e.Tempo.Keyframes.Single(k => k.Bpm == 150);

    private static void Drag(Env e, double fromX, double toX)
    {
        e.T.GraphPointerPressed(fromX, e.Y, InputModifiers.None, PointerButton.Left, 1);
        for (int i = 1; i <= 10; i++) e.T.GraphPointerMoved(fromX + (toX - fromX) * i / 10, e.Y, InputModifiers.Shift); // 不吸附
        e.T.GraphPointerReleased(toX, e.Y, InputModifiers.Shift);
    }

    [TestMethod]
    [DataRow(TempoDragMode.KeyframeFollowsPointer)]
    [DataRow(TempoDragMode.FrozenGrid)]
    [DataRow(TempoDragMode.PointerFollowsKeyframe)]
    public void DragKeyframeAfterZero_WithinAndPastTheFreeze_StaysOnTimeRulerUnderPointer(TempoDragMode mode)
    {
        foreach (double toX in new[] { 800.0, 950.0, 990.0, 650.0 })
        {
            var e = Create(resumeMs: 9000, mode: mode);
            Drag(e, 900, toX);
            var k = Resume(e);
            double ms = e.S.Chart.Rulers.ToMs(k.Time);
            Assert.IsTrue(double.IsFinite(ms), $"{mode} → {toX}: 不会拖丢");
            Assert.AreEqual(RulerId.Time, k.Time.Ruler, $"{mode} → {toX}: 冻结之后只能放在 T0 上");
            Assert.AreEqual(toX, e.T.MsToX(ms), 0.5, $"{mode} → {toX}: 在指针下");
            var f = e.Tempo.Freezes.Single();
            Assert.AreEqual(6000, f.StartMs, 1e-9);
            Assert.AreEqual(ms, f.EndMs, 1e-9, "冻结在它这里结束");
        }
    }

    [TestMethod]
    [DataRow(TempoDragMode.KeyframeFollowsPointer)]
    [DataRow(TempoDragMode.FrozenGrid)]
    public void DragKeyframeAfterZero_InSmallSteps_NeverLost(TempoDragMode mode)
    {
        var e = Create(resumeMs: 9000, mode: mode);
        e.T.GraphPointerPressed(900, e.Y, InputModifiers.None, PointerButton.Left, 1);
        for (double x = 900; x <= 990; x += 3)
        {
            e.T.GraphPointerMoved(x, e.Y, InputModifiers.None); // 吸附
            Assert.IsTrue(double.IsFinite(e.S.Chart.Rulers.ToMs(Resume(e).Time)), $"x = {x}");
        }
        for (double x = 990; x >= 610; x -= 7)
        {
            e.T.GraphPointerMoved(x, e.Y, InputModifiers.Shift);
            Assert.IsTrue(double.IsFinite(e.S.Chart.Rulers.ToMs(Resume(e).Time)), $"x = {x}");
        }
        e.T.GraphPointerMoved(610, e.Y, InputModifiers.Shift);
        e.T.GraphPointerReleased(610, e.Y, InputModifiers.Shift);
        Assert.AreEqual(610, e.T.MsToX(e.S.Chart.Rulers.ToMs(Resume(e).Time)), 0.5);
    }

    [TestMethod]
    public void LiveB_DragKeyframeAfterZero_BeforeTheZero_GoesBackToBeats()
    {
        var e = Create(resumeMs: 9000);
        Drag(e, 900, 500);
        var k = Resume(e);
        Assert.AreEqual(RulerId.Beat, k.Time.Ruler, "冻结之前拍子在走: 放回 B0");
        Assert.AreEqual(500, e.T.MsToX(e.S.Chart.Rulers.ToMs(k.Time)), 1.6);
        Assert.IsTrue(e.Tempo.Freezes.Single().IsEndless, "150 在 0 前面了: 0 之后一直冻结");
    }

    // ================= 浮出小图 =================

    [TestMethod]
    public void RampToZero_PopupShowsZeroLine_FiniteSteps()
    {
        var e = Create(ramp: true);
        var bar = e.T.BpmRampBars().Single();
        Assert.IsTrue(double.IsFinite(bar.X1));
        e.T.PopupHeadroom = 600;
        e.T.UpdateBpmRampHover(bar.X0 + 10, e.Y);
        var pop = e.T.BpmRampPopupView()!;
        Assert.AreEqual(0, pop.MinBpm, "终点 0 的那条线");
        Assert.AreEqual(120, pop.MaxBpm, 1e-9);
        Assert.IsTrue(pop.Steps.All(v => double.IsFinite(v) && v >= TempoCurve.MinStepBpm));
        Assert.IsTrue(pop.Curve.All(p => double.IsFinite(p.Bpm)));
    }
}
