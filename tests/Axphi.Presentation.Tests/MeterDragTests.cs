using Axphi.Core.Animation;
using Axphi.Core.Audio;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Audio;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Input;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>
/// 拍号点可以在任何时刻: 拖动拍号点 (同关键帧的吸附)、落在小节中间时前一小节被截短 (网格、提示、连音、节拍器)
/// (视口 1000 宽, 0.1 px/ms, 从 0 开始: x = ms / 10, 120 BPM: 1 拍 = 500ms = 50px; 测试默认"一直吸附", 按住 Shift 不吸附)。
/// </summary>
[TestClass]
public sealed class MeterDragTests
{
    private static TimeSignature Sig(int p, int q) => new(p, q);

    /// <summary>第 3 小节 (第 8 拍, 400px) 起 3/4, 第 5 小节 (第 14 拍, 700px) 起 4/4。</summary>
    private static (DocumentSession S, TimelineViewModel T, double Y) Create()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s, new FakeAudioEngine(), new ManualTime());
        t.SetViewport(1000, 400);
        t.PxPerMs = 0.1;
        t.ScrollTo(ms: 0, y: 0);
        Assert.IsTrue(t.SetMeterAtBar(2, Sig(3, 4)));
        Assert.IsTrue(t.SetMeterAtBar(4, TimeSignature.Common));
        CollectionAssert.AreEqual(new[] { 0.0, 8, 14 }, s.Chart.Meters.PointBeats.ToArray());
        t.ExpandAudio();
        var row = t.Rows.OfType<MeterRow>().Single();
        return (s, t, row.Top + row.Height / 2 - t.ScrollY);
    }

    /// <summary>在第 <paramref name="beat"/> 拍 (游标处) 设置拍号。</summary>
    private static void SetMeterAt(TimelineViewModel t, double beat, TimeSignature sig)
    {
        t.Playhead.Ms = beat * 500;
        Assert.IsTrue(t.SetMeterAtPlayhead(sig));
    }

    private static void Drag(TimelineViewModel t, double x0, double x1, double y, InputModifiers mods = InputModifiers.None)
    {
        t.GraphPointerPressed(x0, y, mods, PointerButton.Left, 1);
        t.GraphPointerMoved((x0 + x1) / 2, y, mods);
        t.GraphPointerMoved(x1, y, mods);
        t.GraphPointerReleased(x1, y, mods);
    }

    [TestMethod]
    public void DragOffBarLine_Unsnapped_LandsOnUnit_TruncatesBar_OneUndoStep()
    {
        var (s, t, y) = Create();
        int undo = s.History.UndoCount;
        // 按住 Shift: 不吸附, 落到最小单位 (1/32 拍) 上: 432px = 第 8.64 拍 → 8.625
        Drag(t, 400, 432, y, InputModifiers.Shift);
        // 后面的 4/4 保持小节号 (第 5 小节开头): 第 3 小节被截短后第 4 小节 (3/4) 从第 8.625 拍起, 第 5 小节从第 11.625 拍起
        CollectionAssert.AreEqual(new[] { 0.0, 8.625, 11.625 }, s.Chart.Meters.PointBeats.ToArray());
        Assert.AreEqual(4, s.Chart.Meters.StartBarOf(2));
        Assert.AreEqual(TimeRef.Beat(8.625), s.Chart.Meters.Points[1].Time);
        Assert.AreEqual(Sig(3, 4), s.Chart.Meters.Points[1].Signature);
        // 第 3 小节 (4/4) 被截短成 0.625 拍; 小节号不变
        Assert.AreEqual(new MeterBar(2, 8, TimeSignature.Common, 0.625), s.Chart.Meters.Bar(2));
        Assert.AreEqual(3, s.Chart.Meters.BarAt(8.625).Index);
        Assert.AreEqual(undo + 1, s.History.UndoCount, "一步撤销");
        Assert.AreEqual("移动拍号点", s.History.UndoDescription);
        CollectionAssert.AreEqual(new[] { 8.625 }, t.SelectedMeterBeats.ToArray(), "选择跟着拍号点");

        s.History.Undo();
        CollectionAssert.AreEqual(new[] { 0.0, 8, 14 }, s.Chart.Meters.PointBeats.ToArray());
        s.History.Redo();
        Assert.AreEqual(8.625, s.Chart.Meters.BeatOf(1));
    }

    [TestMethod]
    public void DragSnapped_LandsOnGridOrKeyframe()
    {
        var (s, t, y) = Create();
        // 吸附: 432px 附近最近的网格线是第 8.75 拍 (437.5px)
        Drag(t, 400, 432, y);
        Assert.AreEqual(TimeRef.Beat(8.75), s.Chart.Meters.Points[1].Time);
        Assert.AreEqual(4375, t.Playhead.Ms, 1e-9, "单击时游标移到了拍号点上: 跟到它的新位置");

        // 关键帧也是吸附目标 (同拖关键帧): 第 9.9 拍 (495px) 的关键帧
        var rot = s.Chart.Lines[0].Properties.Rotation;
        var k = new Keyframe<double>(TimeRef.Beat(9.9), 5);
        rot.Add(k);
        s.MarkDirty();
        Drag(t, 437.5, 493, y);
        Assert.AreEqual(TimeRef.Beat(9.9), s.Chart.Meters.Points[1].Time);
        Assert.AreEqual(1.9, s.Chart.Meters.Bar(2).Length, 1e-9);
    }

    [TestMethod]
    public void DragOntoTupletTick_StoresRulerTick()
    {
        var (s, t, y) = Create();
        // 第 2 小节 (第 4~8 拍) 变成三连音: 一格 1/3 拍
        Assert.IsTrue(t.RulerService.MakeTuplet(1, 2, TupletMode.PerPulse, 3));
        var r = s.Chart.Rulers.Rulers.Single(x => !x.IsRoot);
        // 不吸附: 落到这一时刻生效的尺子 (三连音尺) 的刻度上: 383px = 第 7.66 拍 → 第 11 格 (第 7⅔ 拍)
        Drag(t, 400, 383, y, InputModifiers.Shift);
        Assert.AreEqual(new TimeRef(r.Id, 11), s.Chart.Meters.Points[1].Time);
        Assert.AreEqual(4 + 11.0 / 3, s.Chart.Meters.BeatOf(1), 1e-12);
        var bar = s.Chart.Meters.Bar(1);
        Assert.IsTrue(bar.IsTruncated);
        Assert.AreEqual(11.0 / 3, bar.Length, 1e-12);
        // 被拍号点用着的连音尺也能删: 拍号点改挂到母尺上的同一时刻, 小节不变
        Assert.IsNull(t.RulerService.RemovalBlocker(r));
        Assert.IsTrue(t.RulerService.Remove(r));
        Assert.AreEqual(RulerId.Beat, s.Chart.Meters.Points[1].Time.Ruler);
        Assert.AreEqual(11.0 / 3, s.Chart.Meters.Bar(1).Length, 1e-9);
    }

    [TestMethod]
    public void FirstPointCannotMove_PointsCannotPassBeatZero_EscCancels()
    {
        var (s, t, y) = Create();
        int undo = s.History.UndoCount;
        Drag(t, 0, 120, y);
        CollectionAssert.AreEqual(new[] { 0.0, 8, 14 }, s.Chart.Meters.PointBeats.ToArray(), "第 0 拍的基础拍号拖不动");

        // 拖到第 0 拍及以前: 停在最后一个合法位置
        t.GraphPointerPressed(400, y, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(300, y, InputModifiers.None);
        t.GraphPointerMoved(-30, y, InputModifiers.None);
        t.GraphPointerReleased(-30, y, InputModifiers.None);
        Assert.AreEqual(6, s.Chart.Meters.BeatOf(1));
        Assert.AreEqual(undo + 1, s.History.UndoCount);

        // Esc: 全部回滚, 选择回到原来的点
        t.GraphPointerPressed(300, y, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(350, y, InputModifiers.None);
        Assert.AreEqual(7, s.Chart.Meters.BeatOf(1));
        t.CancelInteraction();
        Assert.AreEqual(6, s.Chart.Meters.BeatOf(1));
        CollectionAssert.AreEqual(new[] { 6.0 }, t.SelectedMeterBeats.ToArray());
        Assert.AreEqual(undo + 1, s.History.UndoCount);
    }

    [TestMethod]
    public void DragOntoAnotherPoint_ReplacesIt_PassingOverDoesNot()
    {
        var (s, t, y) = Create();
        // 第 14 拍的 4/4 拖过第 8 拍的 3/4 再回到第 12 拍: 第 8 拍的还在
        t.GraphPointerPressed(700, y, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(500, y, InputModifiers.None);
        t.GraphPointerMoved(400, y, InputModifiers.None);
        Assert.HasCount(2, s.Chart.Meters.Points, "拖到别的拍号点上: 代替它");
        t.GraphPointerMoved(600, y, InputModifiers.None);
        t.GraphPointerReleased(600, y, InputModifiers.None);
        CollectionAssert.AreEqual(new[] { new MeterPoint(0, TimeSignature.Common), new MeterPoint(8, Sig(3, 4)), new MeterPoint(12, TimeSignature.Common) },
            s.Chart.Meters.Points.ToArray());

        // 松在别的拍号点上: 代替它 (同关键帧)
        Drag(t, 600, 400, y);
        CollectionAssert.AreEqual(new[] { new MeterPoint(0, TimeSignature.Common), new MeterPoint(8, TimeSignature.Common) },
            s.Chart.Meters.Points.ToArray());
    }

    [TestMethod]
    public void MultipleSelected_DragTogether_ClickWithoutDragSelectsOnlyIt()
    {
        var (s, t, y) = Create();
        t.GraphPointerPressed(400, y, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerReleased(400, y, InputModifiers.None);
        t.GraphPointerPressed(700, y, InputModifiers.Ctrl, PointerButton.Left, 1);
        t.GraphPointerReleased(700, y, InputModifiers.Ctrl);
        CollectionAssert.AreEqual(new[] { 8.0, 14 }, t.SelectedMeterBeats.ToArray());

        Drag(t, 400, 425, y); // 半拍
        CollectionAssert.AreEqual(new[] { 0.0, 8.5, 14.5 }, s.Chart.Meters.PointBeats.ToArray());
        CollectionAssert.AreEqual(new[] { 8.5, 14.5 }, t.SelectedMeterBeats.ToArray());
        s.History.Undo();
        CollectionAssert.AreEqual(new[] { 0.0, 8, 14 }, s.Chart.Meters.PointBeats.ToArray());

        // 选中了两个时单击其中一个 (不拖动): 只选它
        t.GraphPointerPressed(700, y, InputModifiers.Ctrl, PointerButton.Left, 1);
        t.GraphPointerReleased(700, y, InputModifiers.Ctrl);
        t.GraphPointerPressed(400, y, InputModifiers.Ctrl, PointerButton.Left, 1);
        t.GraphPointerReleased(400, y, InputModifiers.Ctrl);
        CollectionAssert.AreEqual(new[] { 8.0, 14 }, t.SelectedMeterBeats.ToArray());
        t.GraphPointerPressed(400, y, InputModifiers.None, PointerButton.Left, 1);
        CollectionAssert.AreEqual(new[] { 8.0, 14 }, t.SelectedMeterBeats.ToArray(), "按下时保持 (可以一起拖)");
        t.GraphPointerReleased(400, y, InputModifiers.None);
        CollectionAssert.AreEqual(new[] { 8.0 }, t.SelectedMeterBeats.ToArray());
    }

    [TestMethod]
    public void DragPoint_LaterPointsFollowTheirBar_DuringDragAndOnRelease_OneUndoStep()
    {
        var (s, t, y) = Create();
        int undo = s.History.UndoCount;
        // 第 8 拍的 3/4 往右拖: 第 14 拍的 4/4 (第 5 小节开头) 拖动时就跟着
        t.GraphPointerPressed(400, y, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(450, y, InputModifiers.None);
        t.GraphPointerMoved(500, y, InputModifiers.None);
        // 3/4 在第 10 拍 (第 3 小节被截短成 2 拍, 它开始第 4 小节): 第 5 小节从第 13 拍起
        CollectionAssert.AreEqual(new[] { 0.0, 10, 13 }, s.Chart.Meters.PointBeats.ToArray());
        t.GraphPointerMoved(600, y, InputModifiers.None);
        t.GraphPointerReleased(600, y, InputModifiers.None);
        // 3/4 在第 12 拍 (第 4 小节开头): 第 5 小节从第 15 拍起
        CollectionAssert.AreEqual(new[] { 0.0, 12, 15 }, s.Chart.Meters.PointBeats.ToArray());
        Assert.AreEqual(4, s.Chart.Meters.StartBarOf(2));
        Assert.AreEqual(undo + 1, s.History.UndoCount, "一步撤销");
        CollectionAssert.AreEqual(new[] { 12.0 }, t.SelectedMeterBeats.ToArray());

        s.History.Undo();
        CollectionAssert.AreEqual(new[] { new MeterPoint(0, TimeSignature.Common), new MeterPoint(8, Sig(3, 4)), new MeterPoint(14, TimeSignature.Common) },
            s.Chart.Meters.Points.ToArray());
    }

    [TestMethod]
    public void DragPointPastLaterPoint_ItKeepsItsBar()
    {
        var (s, t, y) = Create();
        // 第 8 拍的 3/4 拖到第 19 拍: 第 14 拍的 4/4 仍在第 5 小节开头 (前面全是 4/4: 第 16 拍), 3/4 在它后面
        Drag(t, 400, 950, y);
        CollectionAssert.AreEqual(new[] { new MeterPoint(0, TimeSignature.Common), new MeterPoint(16, TimeSignature.Common), new MeterPoint(19, Sig(3, 4)) },
            s.Chart.Meters.Points.ToArray());
    }

    [TestMethod]
    public void DragPointJustBeforeEarlierPoint_EarlierPointStaysPut()
    {
        var (s, t, y) = Create();
        // 第 14 拍的 4/4 拖到第 7 拍: 它开始第 3 小节, 第 8 拍的 3/4 (第 3 小节开头) 会落在它上面 → 留在原来的第 8 拍
        Drag(t, 700, 350, y);
        CollectionAssert.AreEqual(new[] { new MeterPoint(0, TimeSignature.Common), new MeterPoint(7, TimeSignature.Common), new MeterPoint(8, Sig(3, 4)) },
            s.Chart.Meters.Points.ToArray());
    }

    [TestMethod]
    public void ChangingFirstSignature_LaterPointsFollow_SelectionFollows()
    {
        var (s, t, y) = Create();
        t.GraphPointerPressed(700, y, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerReleased(700, y, InputModifiers.None);
        CollectionAssert.AreEqual(new[] { 14.0 }, t.SelectedMeterBeats.ToArray());
        int undo = s.History.UndoCount;
        // 第 1 小节起改成 5/4: 3/4 仍在第 3 小节开头 (第 10 拍), 4/4 仍在第 5 小节开头 (10 + 2×3 = 第 16 拍)
        Assert.IsTrue(t.SetMeterAtBar(0, Sig(5, 4)));
        CollectionAssert.AreEqual(new[] { 0.0, 10, 16 }, s.Chart.Meters.PointBeats.ToArray());
        CollectionAssert.AreEqual(new[] { 16.0 }, t.SelectedMeterBeats.ToArray(), "选中的拍号点跟着移动, 选择也跟着");
        Assert.AreEqual(undo + 1, s.History.UndoCount);
        s.History.Undo();
        CollectionAssert.AreEqual(new[] { 0.0, 8, 14 }, s.Chart.Meters.PointBeats.ToArray());

        // 删除第 8 拍的 3/4 (◇): 4/4 仍在第 5 小节开头 = 第 16 拍
        t.Playhead.Ms = 4000;
        t.ToggleMeterAtPlayhead();
        CollectionAssert.AreEqual(new[] { 0.0, 16 }, s.Chart.Meters.PointBeats.ToArray());
        s.History.Undo();
        CollectionAssert.AreEqual(new[] { 0.0, 8, 14 }, s.Chart.Meters.PointBeats.ToArray());
    }

    [TestMethod]
    public void TruncatedBar_GridLabelTooltipAndMenus()
    {
        var (s, t, y) = Create();
        // 第 5 小节 (第 14 拍起, 4/4) 里的第 16.5 拍起 3/4: 第 5 小节只有 2.5 拍
        t.Playhead.Ms = 8250;
        Assert.IsTrue(t.TrySetMeterFromText("3/4"));
        Assert.AreEqual(16.5, s.Chart.Meters.BeatOf(3));
        var fifth = s.Chart.Meters.Bar(4);
        Assert.AreEqual(2.5, fifth.Length);

        // 网格: 第 5 小节的小节号写出长度 (地方够时), 第 6 小节从拍号点起
        Assert.IsTrue(t.BeatGrid().Any(g => g.Level == 3 && g.Label == "5 (2.5拍)" && Math.Abs(g.X - 700) < 1e-6));
        Assert.IsTrue(t.BeatGrid().Any(g => g.Level == 3 && g.Label == "6" && Math.Abs(g.X - 825) < 1e-6));

        // 悬停提示: 拍尺上、拍号行的空白处和拍号点上
        StringAssert.Contains(t.BeatRulerTooltip(760), "第 5 小节 · 4/4 · 被截短, 只有 2.5 拍");
        StringAssert.Contains(t.BeatRulerTooltip(650), "第 4 小节 · 3/4 · 3 拍");
        StringAssert.Contains(t.MeterRowTooltip(760)!, "只有 2.5 拍");
        StringAssert.Contains(t.MeterRowTooltip(825)!, "第 6 小节起 3/4");
        StringAssert.Contains(t.MeterRowTooltip(825)!, "前一小节 (第 5 小节) 被截短, 只有 2.5 拍");

        // 右键菜单: 说明截短; "第 5 小节起的拍号" 改的是第 5 小节的小节线
        var menu = t.RulerContextActions(760);
        Assert.IsTrue(menu.Any(a => a.Header.StartsWith("第 5 小节被截短, 只有 2.5 拍", StringComparison.Ordinal) && !a.IsEnabled));
        var sig = menu.First(a => a.Header.StartsWith("第 5 小节起的拍号", StringComparison.Ordinal));
        sig.Children!.First(a => a.Header == "2/4").Execute!();
        Assert.AreEqual(new MeterPoint(14, Sig(2, 4)), s.Chart.Meters.Points[2]);
        // 2/4 从第 14 拍起: 第 5 小节只有 2 拍, 放不下原来在它 2.5 拍处的 3/4: 退到小节末尾 (第 6 小节开头, 第 16 拍)
        Assert.AreEqual(new MeterPoint(16, Sig(3, 4)), s.Chart.Meters.Points[3]);
        Assert.AreEqual(new MeterBar(4, 14, Sig(2, 4)), s.Chart.Meters.Bar(4));
        Assert.AreEqual(new MeterBar(5, 16, Sig(3, 4)), s.Chart.Meters.Bar(5));
    }

    [TestMethod]
    public void Tuplet_OverTruncatedBar()
    {
        var (s, t, _) = Create();
        // 第 16.5 拍起 3/4: 第 5 小节 (第 14 拍起, 4/4) 只有 2.5 拍
        SetMeterAt(t, 16.5, Sig(3, 4));

        // 每小节 3 等分: 截短的小节自己 3 等分 (一格 2.5/3 拍)
        Assert.AreEqual(3, t.RulerService.TupletSegments(4, 5, TupletMode.PerBar, 3));
        Assert.IsTrue(t.RulerService.MakeTuplet(4, 5, TupletMode.PerBar, 3));
        var perBar = s.Chart.Rulers.Rulers.Single(x => !x.IsRoot);
        Assert.AreEqual((TimeRef.Beat(14), TimeRef.Beat(16.5), 3), (perBar.Start, perBar.End, perBar.Segments));
        StringAssert.Contains(t.RulerService.DivisionName(perBar), "每小节 3 等分");
        s.History.Undo();

        // 每拍 3 等分: 只覆盖完整的 2 拍 (剩下半拍仍用母尺)
        Assert.AreEqual(6, t.RulerService.TupletSegments(4, 5, TupletMode.PerPulse, 3));
        Assert.IsTrue(t.RulerService.MakeTuplet(4, 5, TupletMode.PerPulse, 3));
        var perPulse = s.Chart.Rulers.Rulers.Single(x => !x.IsRoot);
        Assert.AreEqual((TimeRef.Beat(14), TimeRef.Beat(16), 6), (perPulse.Start, perPulse.End, perPulse.Segments));
        StringAssert.Contains(t.RulerService.DivisionName(perPulse), "三连音");
        s.History.Undo();

        // 跨过截短小节的范围: 完整小节一把, 截短的一把, 后面的 3/4 一把
        Assert.IsTrue(t.RulerService.MakeTuplet(3, 6, TupletMode.PerBar, 2));
        var rulers = s.Chart.Rulers.Rulers.Where(x => !x.IsRoot).ToList();
        Assert.HasCount(3, rulers);
        Assert.AreEqual((TimeRef.Beat(11), TimeRef.Beat(14), 2), (rulers[0].Start, rulers[0].End, rulers[0].Segments));
        Assert.AreEqual((TimeRef.Beat(14), TimeRef.Beat(16.5), 2), (rulers[1].Start, rulers[1].End, rulers[1].Segments));
        Assert.AreEqual((TimeRef.Beat(16.5), TimeRef.Beat(19.5), 2), (rulers[2].Start, rulers[2].End, rulers[2].Segments));
    }

    [TestMethod]
    public void TruncatedBar_RulerSpanningItIsNamedByBars()
    {
        var (s, t, _) = Create();
        SetMeterAt(t, 16, Sig(3, 4)); // 第 5 小节 (第 14 拍起, 4/4) 只有 2 拍
        // 第 4 小节 (3/4, 第 11~14 拍) 每拍 2 等分; 范围延长到截短的小节线 (第 16 拍), 每拍仍 2 等分
        Assert.IsTrue(t.RulerService.MakeTuplet(3, 4, TupletMode.PerPulse, 2));
        var r = s.Chart.Rulers.Rulers.Single(x => !x.IsRoot);
        Assert.AreEqual(TimeRef.Beat(14), r.End);
        var resized = r with { End = TimeRef.Beat(16), Beats = 5 };
        Assert.AreEqual(10, resized.Segments);
        Assert.AreEqual("第 4–5 小节", t.RulerService.RangeName(resized));
        StringAssert.Contains(t.RulerService.DivisionName(resized), "每拍 2 等分");
    }

    [TestMethod]
    public void TruncatedBar_WorkAreaBarsAndMetronome()
    {
        var (s, t, _) = Create();
        SetMeterAt(t, 16.5, Sig(3, 4));
        // 工作区: 两端取最近的小节线, 截短的小节线也算
        s.Metadata.WorkAreaStart = TimeRef.Beat(14.2);
        s.Metadata.WorkAreaEnd = TimeRef.Beat(16.4);
        Assert.AreEqual((4L, 5L), t.WorkAreaBars());

        // 节拍器: 第 5 小节响 3 声 (第 14、15、16 拍), 第 16.5 拍是新小节的重音
        var chart = s.Chart;
        chart.Duration = TimeRef.Beat(20);
        var clicks = PlaybackController.BuildMetronome(chart, 0).Where(e => e.ClipMs >= 7000 - 1e-6 && e.ClipMs <= 9000).ToList();
        CollectionAssert.AreEqual(new double[] { 7000, 7500, 8000, 8250, 8750 }, clicks.Select(e => Math.Round(e.ClipMs, 6)).ToArray());
        CollectionAssert.AreEqual(new[] { HitsoundKind.MetronomeAccent, HitsoundKind.Metronome, HitsoundKind.Metronome, HitsoundKind.MetronomeAccent, HitsoundKind.Metronome },
            clicks.Select(e => e.Kind).ToArray());
    }

    [TestMethod]
    public void OffGridBarLines_AreSnapTargets()
    {
        var (s, t, y) = Create();
        Assert.IsTrue(t.RulerService.MakeTuplet(1, 2, TupletMode.PerPulse, 3));
        var r = s.Chart.Rulers.Rulers.Single(x => !x.IsRoot);
        // 拍号点放在三连音的刻度上 (第 7⅔ 拍): 后面的小节线 (7⅔ + 3 = 10⅔ 拍) 不在网格上, 但关键帧吸得上
        Drag(t, 400, 383, y, InputModifiers.Shift);
        Assert.AreEqual(new TimeRef(r.Id, 11), s.Chart.Meters.Points[1].Time);
        double barLine = 4 + 11.0 / 3 + 3;
        Assert.AreEqual(barLine, s.Chart.Meters.Bar(3).Start, 1e-12);

        var rot = s.Chart.Lines[0].Properties.Rotation;
        rot.Add(new Keyframe<double>(TimeRef.Beat(12), 5));
        s.MarkDirty();
        var lineRow = t.Rows.OfType<LineRow>().First();
        t.ToggleExpand(lineRow);
        var row = t.Rows.OfType<PropertyRow>().First(p => p.Id == "rotation" && p.Owner is not null);
        double ky = row.Top + row.Height / 2 - t.ScrollY;
        // 第 12 拍 (600px) 拖到第 10.6 拍 (530px) 附近: 网格线 (第 10.5、10.75 拍) 都比小节线远
        t.GraphPointerPressed(600, ky, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(560, ky, InputModifiers.None);
        t.GraphPointerMoved(533, ky, InputModifiers.None);
        t.GraphPointerReleased(533, ky, InputModifiers.None);
        Assert.AreEqual(barLine, s.Chart.Rulers.ToBeat(rot.Keyframes[0].Time), 1e-9);
    }
}
