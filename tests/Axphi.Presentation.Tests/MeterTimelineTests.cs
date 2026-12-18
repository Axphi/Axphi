using Axphi.Core.Audio;
using Axphi.Core.Timing;
using Axphi.Presentation.Audio;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Input;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>拍号行、拍尺右键菜单与"变成 N 连音" (视口 1000 宽, 0.1 px/ms, 从 0 开始: x = ms / 10, 120 BPM: 1 拍 = 50px)。</summary>
[TestClass]
public sealed class MeterTimelineTests
{
    private static (DocumentSession S, TimelineViewModel T) Create()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        t.SetViewport(1000, 400);
        t.PxPerMs = 0.1;
        t.ScrollTo(ms: 0, y: 0);
        return (s, t);
    }

    private static TimeSignature Sig(int p, int q) => new(p, q);

    private static TimelineAction Find(IEnumerable<TimelineAction> actions, string prefix) =>
        actions.First(a => a.Header.StartsWith(prefix, StringComparison.Ordinal));

    [TestMethod]
    public void SetMeterAtPlayhead_WithoutChanges_SetsWholeSong_Undoable()
    {
        var (s, t) = Create();
        t.Playhead.Ms = 5000; // 第 10 拍
        Assert.IsTrue(t.TrySetMeterFromText("3/4"));
        Assert.HasCount(1, s.Chart.Meters.Points);
        Assert.AreEqual(Sig(3, 4), s.Chart.Meters.Points[0].Signature);
        Assert.AreEqual(Sig(3, 4), t.SignatureAtPlayhead);
        Assert.IsTrue(s.IsDirty);
        Assert.AreEqual(5000, s.Chart.Rulers.ToMs(TimeRef.Beat(10)), 1e-9, "拍号不改变时间");

        Assert.IsFalse(t.TrySetMeterFromText("3/5"));
        Assert.IsFalse(t.TrySetMeterFromText("3/4"), "没有变化不记撤销");

        s.History.Undo();
        Assert.AreEqual(TimeSignature.Common, s.Chart.Meters.Points[0].Signature);
    }

    [TestMethod]
    public void ToggleAddsPointAtPlayhead_TruncatingTheBar_ThenEditChangesIt()
    {
        var (s, t) = Create();
        t.Playhead.Ms = 4375; // 第 8.75 拍 (第 3 小节第 1.75 拍): 加在游标处, 不再取到小节线
        t.ToggleMeterAtPlayhead();
        Assert.HasCount(2, s.Chart.Meters.Points);
        Assert.AreEqual(8.75, s.Chart.Meters.BeatOf(1));
        Assert.AreEqual(1, t.MeterPointAtPlayhead(), "游标就在新的拍号点上");
        Assert.AreEqual(4375, t.Playhead.Ms, 1e-9);
        CollectionAssert.AreEqual(new[] { 8.75 }, t.SelectedMeterBeats.ToArray());
        // 第 3 小节被截短成 0.75 拍, 第 4 小节从拍号点起
        Assert.AreEqual(new MeterBar(2, 8, TimeSignature.Common, 0.75), s.Chart.Meters.Bar(2));
        Assert.AreEqual(3, s.Chart.Meters.BarAt(8.75).Index);
        Assert.IsTrue(t.BeatGrid().Any(g => g.Level == 3 && g.Label == "4" && Math.Abs(g.X - 437.5) < 1e-6));
        Assert.IsFalse(t.BeatGrid().Any(g => g.Level == 2 && Math.Abs(g.X - 450) < 1e-6), "截短的小节里拍线只画到拍号点, 新小节的拍线从拍号点数起");
        Assert.IsTrue(t.BeatGrid().Any(g => g.Level == 2 && g.Label == "4.2" && Math.Abs(g.X - 487.5) < 1e-6));

        // 游标不在拍号点上, 已有拍号点: 在游标处 (第 13 拍) 设置
        t.Playhead.Ms = 6500;
        Assert.IsTrue(t.TrySetMeterFromText("7/8"));
        Assert.HasCount(3, s.Chart.Meters.Points);
        Assert.AreEqual(new MeterPoint(13, Sig(7, 8)), s.Chart.Meters.Points[2]);
        // 游标在拍号点上: 改它
        t.Playhead.Ms = 4375;
        Assert.IsTrue(t.TrySetMeterFromText("3/4"));
        Assert.AreEqual(new MeterPoint(8.75, Sig(3, 4)), s.Chart.Meters.Points[1]);
        Assert.AreEqual(TimeSignature.Common, s.Chart.Meters.Points[0].Signature);
        s.History.Undo();
        s.History.Undo();
        Assert.HasCount(2, s.Chart.Meters.Points);

        // 跳到拍号点上, 再按 ◆ 删掉
        t.Playhead.Ms = 0;
        t.JumpMeter(1);
        Assert.AreEqual(4375, t.Playhead.Ms, 1e-9);
        Assert.AreEqual(1, t.MeterPointAtPlayhead());
        t.ToggleMeterAtPlayhead();
        Assert.HasCount(1, s.Chart.Meters.Points);
        s.History.Undo();
        Assert.HasCount(2, s.Chart.Meters.Points);
    }

    [TestMethod]
    public void MeterValue_ClickRequestsPrompt()
    {
        var (s, t) = Create();
        TimelinePrompt? prompt = null;
        Fakes.HostOf(t).OnShowPrompt += p => prompt = p;
        t.ExpandAudio();
        var row = t.Rows.OfType<MeterRow>().Single();
        double y = row.Top + row.Height / 2 - t.ScrollY;
        var l = t.Layout;
        Assert.AreEqual(HeaderZone.Value0, t.HitTestHeader(l.ValueX + 5, y).Zone);
        t.HeaderPointerPressed(l.ValueX + 5, y, InputModifiers.None, PointerButton.Left, 1);
        t.HeaderPointerReleased(l.ValueX + 5, y, InputModifiers.None);
        Assert.IsNotNull(prompt);
        Assert.AreSame(row, prompt.Row);
        Assert.AreEqual("4/4", prompt.Text);
        prompt.Commit("6/8");
        Assert.AreEqual(Sig(6, 8), s.Chart.Meters.Points[0].Signature);
    }

    [TestMethod]
    public void RulerContextMenu_SetsMeterFromThatBar()
    {
        var (s, t) = Create();
        var actions = t.RulerContextActions(430); // 第 8.6 拍: 第 3 小节
        var sigMenu = Find(actions, "第 3 小节起的拍号");
        Assert.IsNotNull(sigMenu.Children);
        Assert.IsTrue(Find(sigMenu.Children, "4/4").IsChecked);
        Find(sigMenu.Children, "3/4").Execute!();
        CollectionAssert.AreEqual(new[] { new MeterPoint(0, TimeSignature.Common), new MeterPoint(8, Sig(3, 4)) },
            s.Chart.Meters.Points.ToArray());

        // 第 4 小节起 = 第 11 拍
        Assert.IsTrue(t.BeatGrid().Any(g => g.Level == 3 && g.Label == "4" && Math.Abs(g.X - 550) < 1e-6));

        var again = t.RulerContextActions(410);
        var remove = Find(again, "删除第 3 小节的拍号点");
        Assert.IsTrue(remove.IsEnabled);
        remove.Execute!();
        Assert.IsFalse(s.Chart.Meters.HasChanges);
        Assert.IsFalse(Find(t.RulerContextActions(410), "删除第 3 小节的拍号点").IsEnabled);
    }

    [TestMethod]
    public void Tuplet_PerPulse_GeneratesRulerSizedByMeter_SnapsAndUndoes()
    {
        var (s, t) = Create();
        // 第 2 小节 (第 4~8 拍, 4/4) 变成三连音: 4 拍 × 3 = 12 格
        Assert.IsTrue(t.RulerService.MakeTuplet(1, 2, TupletMode.PerPulse, 3));
        var r = s.Chart.Rulers.Rulers.Single(x => !x.IsRoot);
        Assert.AreEqual(TimeRef.Beat(4), r.Start);
        Assert.AreEqual(TimeRef.Beat(8), r.End);
        Assert.AreEqual(12, r.Segments);
        StringAssert.Contains(r.Name, "三连音");
        Assert.AreEqual(2000 + 500.0 / 3, s.Chart.Rulers.ToMs(new TimeRef(r.Id, 1)), 1e-9);

        // 吸附能落在三连音上
        var snapped = t.Snapper.Snap(2000 + 500.0 / 3 + 3, s.Chart.Rulers, t.PxPerMs);
        Assert.AreEqual(new TimeRef(r.Id, 1), snapped);

        // 同样的再来一次: 不重复生成
        Assert.IsFalse(t.RulerService.MakeTuplet(1, 2, TupletMode.PerPulse, 3));

        // 画出来: 刻度间距 50/3 px
        var view = t.DerivedRulerViews().Single();
        Assert.AreEqual(200, view.X0, 1e-6);
        Assert.AreEqual(400, view.X1, 1e-6);
        Assert.HasCount(11, view.Ticks);

        s.History.Undo();
        Assert.IsFalse(s.Chart.Rulers.Rulers.Any(x => !x.IsRoot));
    }

    [TestMethod]
    public void Tuplet_OverMeterChange_OneRulerPerSignatureRun()
    {
        var (s, t) = Create();
        // 4/4 两小节 (0~8), 第 8 拍起 6/8 (每小节 3 拍)
        s.Chart.Meters.SetPoints([new MeterPoint(0, TimeSignature.Common), new MeterPoint(8, Sig(6, 8))]);
        s.MarkDirty();
        // 工作区: 第 4 拍 ~ 第 14 拍 → 第 2~4 小节 [1, 4)
        s.Metadata.WorkAreaStart = TimeRef.Beat(4.2);
        s.Metadata.WorkAreaEnd = TimeRef.Beat(13.8);
        Assert.AreEqual((1L, 4L), t.WorkAreaBars());
        Assert.AreEqual(4 * 3 + 2 * 6 * 3, t.RulerService.TupletSegments(1, 4, TupletMode.PerPulse, 3));

        var menu = Find(t.RulerContextActions(10), "工作区 (第 2–4 小节) 变成连音");
        var item = Find(menu.Children!, "三连音");
        StringAssert.Contains(item.Header, "共 48 格");
        item.Execute!();

        var rulers = s.Chart.Rulers.Rulers.Where(x => !x.IsRoot).ToList();
        Assert.HasCount(2, rulers);
        Assert.AreEqual((TimeRef.Beat(4), TimeRef.Beat(8), 12), (rulers[0].Start, rulers[0].End, rulers[0].Segments));
        Assert.AreEqual((TimeRef.Beat(8), TimeRef.Beat(14), 36), (rulers[1].Start, rulers[1].End, rulers[1].Segments));
        // 6/8 每拍 (八分音符) 3 等分: 一格 1/6 拍
        Assert.AreEqual(8 + 1.0 / 6, s.Chart.Rulers.ToBeat(new TimeRef(rulers[1].Id, 1)), 1e-9);

        // 一次撤销全部撤掉
        s.History.Undo();
        Assert.IsFalse(s.Chart.Rulers.Rulers.Any(x => !x.IsRoot));
    }

    [TestMethod]
    public void Tuplet_PerBar_AndRemoveWhenUnused()
    {
        var (s, t) = Create();
        s.Chart.Meters.SetPoints([new MeterPoint(0, Sig(3, 4))]);
        s.MarkDirty();
        Assert.IsTrue(t.RulerService.MakeTuplet(0, 1, TupletMode.PerBar, 2)); // 3/4 一小节 2 等分
        var r = s.Chart.Rulers.Rulers.Single(x => !x.IsRoot);
        Assert.AreEqual(2, r.Segments);
        Assert.AreEqual(1.5, s.Chart.Rulers.ToBeat(new TimeRef(r.Id, 1)), 1e-9);

        // 被 note 用着时也能删: note 改挂到母尺上的同一时刻
        var line = s.Chart.Lines[0];
        var note = new Core.Model.Note(Core.Model.NoteKind.Tap, new TimeRef(r.Id, 1));
        line.AddNote(note);
        var remove = Find(t.RulerContextActions(50), "删除连音尺");
        Assert.IsTrue(remove.IsEnabled);
        remove.Execute!();
        Assert.IsFalse(s.Chart.Rulers.Contains(r.Id));
        Assert.AreEqual(TimeRef.Beat(1.5), note.HitTime);
        s.History.Undo();
        Assert.IsTrue(s.Chart.Rulers.Contains(r.Id));
        Assert.AreEqual(new TimeRef(r.Id, 1), note.HitTime);
    }

    [TestMethod]
    public void Metronome_FollowsTimeSignature()
    {
        var chart = new Core.Model.Chart(120) { Duration = TimeRef.Ms(3100) };
        chart.Meters.SetPoints([new MeterPoint(0, Sig(6, 8))]); // 一小节 3 拍, 每个八分音符 (250ms) 一声
        var events = PlaybackController.BuildMetronome(chart, 0);
        Assert.HasCount(13, events);
        CollectionAssert.AreEqual(new double[] { 0, 1500, 3000 },
            events.Where(e => e.Kind == HitsoundKind.MetronomeAccent).Select(e => e.ClipMs).ToArray());
        Assert.AreEqual(250, events[1].ClipMs, 1e-9);
    }
}
