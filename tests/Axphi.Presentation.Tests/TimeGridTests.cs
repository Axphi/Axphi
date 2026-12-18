using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Audio;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>
/// 时间网格服务 (<see cref="TimeGrid"/>): 游标落点、按刻度移动、游标处的时刻、显示尺、拖 BPM 时的尺子副本、节拍网格线。
/// 120 BPM: 一拍 500 ms, 最小单位 15.625 ms, 默认吸附细分 1/4 拍。
/// </summary>
[TestClass]
public sealed class TimeGridTests
{
    private static (DocumentSession S, Playhead P, PlaybackController Playback, TimeGrid G) Create()
    {
        var s = new DocumentSession();
        var playhead = new Playhead();
        var engine = new FakeAudioEngine();
        var audio = new AudioTrack(s, engine);
        var playback = new PlaybackController(s, playhead, audio, engine);
        return (s, playhead, playback, new TimeGrid(s, playhead, playback));
    }

    [TestMethod]
    public void QuantizeTime_MotherUnits_FreePlayheadWholeMs_TurningFreeOffQuantizesThePlayhead()
    {
        var (_, p, _, g) = Create();
        Assert.AreEqual(1015.625, g.QuantizeTime(1010), 1e-9);
        g.FreePlayhead = true;
        Assert.AreEqual(1010, g.QuantizeTime(1010.3), 1e-9);

        p.Ms = 1010;
        g.FreePlayhead = false;
        Assert.AreEqual(1015.625, p.Ms, 1e-9, "关掉自由游标: 游标落回最小单位");
    }

    [TestMethod]
    public void ClampTime_InsideComposition()
    {
        var (s, _, _, g) = Create();
        s.Chart.Duration = TimeRef.Ms(10_000);
        Assert.AreEqual(0, g.ClampTime(-5));
        Assert.AreEqual(10_000, g.ClampTime(12_000));
        Assert.AreEqual(10_000, g.DurationMs);
    }

    [TestMethod]
    public void PauseQuantizesThePlayhead_ThroughTheGrid()
    {
        var (_, _, playback, g) = Create();
        Assert.IsNotNull(playback.QuantizeOnPause);
        Assert.AreEqual(1015.625, playback.QuantizeOnPause!(1010), 1e-9);
        g.FreePlayhead = true;
        Assert.AreEqual(1010, playback.QuantizeOnPause!(1010.2), 1e-9);
        Assert.AreEqual(0, playback.QuantizeOnPause!(-30), "不超出合成");
    }

    [TestMethod]
    public void StepTick_MovesBySnapDivision_RaisesPlayheadStepped()
    {
        var (_, p, _, g) = Create();
        int stepped = 0;
        g.PlayheadStepped += (_, _) => stepped++;
        p.Ms = 1000;
        g.StepTick(2);
        Assert.AreEqual(1250, p.Ms, 1e-9);
        Assert.AreEqual(1, stepped);
        p.Ms = 1010;
        g.StepTick(-1);
        Assert.AreEqual(1000, p.Ms, 1e-9, "不在刻度上: 第一步先落到前一个刻度");
        g.StepTick(-100);
        Assert.AreEqual(0, p.Ms, "不超出合成开头");
        g.StepTick(0);
        Assert.AreEqual(3, stepped, "0 步不算移动");
    }

    [TestMethod]
    public void PlayheadTimeRef_OnAUnitIsExact_OtherwiseSnapsWithinHalfATimelinePixel()
    {
        var (_, p, _, g) = Create();
        p.Ms = 1015.625;
        Assert.AreEqual(TimeRef.Beat(65.0 / 32), g.PlayheadTimeRef());

        g.FreePlayhead = true;
        p.Ms = 1010;
        g.PxPerMs = 0.05; // 半像素 = 10 ms: 吸到 1000 ms 的网格线
        Assert.AreEqual(TimeRef.Beat(2), g.PlayheadTimeRef());
        g.PxPerMs = 1; // 半像素 = 0.5 ms: 不吸附
        Assert.AreEqual(1010, g.Rulers.ToMs(g.PlayheadTimeRef()), 10, "没有吸附时按落点规则放");
        Assert.AreNotEqual(TimeRef.Beat(2), g.PlayheadTimeRef());
    }

    [TestMethod]
    public void DisplayRulers_ChosenIsSavedAsViewState_RaisesChanged_IgnoresMissingRulers()
    {
        var (s, _, _, g) = Create();
        var tri = new Ruler { Id = s.Chart.Rulers.NextFreeId(), Start = TimeRef.Beat(0), End = TimeRef.Beat(2), DivisionsPerBeat = 3, Beats = 2 };
        s.Chart.Rulers.Add(tri);
        Assert.IsFalse(s.IsDirty);
        int changed = 0;
        g.DisplayRulersChanged += (_, _) => changed++;

        g.SetDisplayRulerChosen(tri.Id, true);
        Assert.IsTrue(g.IsDisplayRulerChosen(tri.Id));
        Assert.IsTrue(s.IsDirty, "视图状态: 不进撤销栈, 但要保存");
        Assert.IsFalse(s.History.CanUndo);
        Assert.AreEqual(1, changed);
        CollectionAssert.AreEqual(new[] { tri.Id }, g.ChosenDisplayRulers.ToArray());

        g.SetDisplayRulerChosen(tri.Id, true);
        Assert.AreEqual(1, changed, "没变不通知");
        g.ToggleDisplayRuler(tri.Id);
        Assert.IsFalse(g.IsDisplayRulerChosen(tri.Id));
        Assert.IsNull(s.Metadata.DisplayRulers);
        Assert.AreEqual(2, changed);

        g.SetDisplayRulerChosen(tri.Id, true);
        Assert.IsTrue(s.Chart.Rulers.TryRemove(tri.Id, out _));
        Assert.IsEmpty(g.ChosenDisplayRulers, "已不存在的尺子忽略");
    }

    [TestMethod]
    public void Snapshot_GridKeepsTheOldTempo_UntilCleared()
    {
        var (s, _, _, g) = Create();
        Assert.AreSame(s.Chart.Rulers, g.Rulers);
        g.UseSnapshot(s.Chart.Rulers.Snapshot());
        Assert.IsTrue(g.HasSnapshot);
        s.Chart.Tempo.AddKeyframe(new TempoKeyframe(TimeRef.Beat(0), 60));
        Assert.AreEqual(1000, g.Rulers.ToMs(TimeRef.Beat(2)), 1e-9, "网格不动");
        Assert.AreEqual(2000, s.Chart.Rulers.ToMs(TimeRef.Beat(2)), 1e-9);
        Assert.AreNotSame(s.Chart.Meters, g.Meters);

        g.ClearSnapshot();
        Assert.IsFalse(g.HasSnapshot);
        Assert.AreSame(s.Chart.Rulers, g.Rulers);
        Assert.AreSame(s.Chart.Meters, g.Meters);
    }

    [TestMethod]
    public void BeatLines_TimelineStyleAddsTheFreezeEnd_EditorStyleDoesNot()
    {
        var (s, _, _, g) = Create();
        // 第 12 拍 (6000 ms) BPM 变成 0, 9000.4 ms 处 150 结束冻结
        s.Chart.Tempo.AddKeyframe(new TempoKeyframe(TimeRef.Beat(12), 0));
        s.Chart.Tempo.AddKeyframe(new TempoKeyframe(TimeRef.Ms(9000.4), 150));
        var rulers = s.Chart.Rulers;

        var timeline = g.BeatLines(rulers, s.Chart.Meters, 5000, 10_000, ms => ms * 0.1, new BeatGridStyle(null, 6, 40, Pad: true, FreezeEnds: true));
        var editor = g.BeatLines(rulers, s.Chart.Meters, 5000, 10_000, ms => ms * 0.1, new BeatGridStyle(4, 6, 16, Pad: false, FreezeEnds: false));

        var end = timeline.Single(l => Math.Abs(l.Ms - 9000.4) < 1e-6);
        Assert.IsNull(end.Label, "冻结结束线不写标签");
        Assert.AreEqual(3, end.Level, "第 12 拍是小节线");
        Assert.IsFalse(editor.Any(l => Math.Abs(l.Ms - 9000.4) < 1e-6));
        Assert.IsTrue(timeline.Zip(timeline.Skip(1)).All(p => p.First.Ms <= p.Second.Ms), "按毫秒排序");
        Assert.IsFalse(timeline.Any(l => l.Ms > 6000 + 1e-6 && l.Ms < 9000.4 - 1e-6), "冻结里没有网格线");
        Assert.IsGreaterThan(editor.Max(l => l.Ms), timeline.Max(l => l.Ms), "时间线两边各多算一拍");
        Assert.IsTrue(editor.All(l => !l.Covered), "母尺是显示尺");
    }
}
