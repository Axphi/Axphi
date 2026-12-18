using Axphi.Core.Editing;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>
/// 尺子的随机压力测试: 随机地创建 (连音、Ctrl+R, 也在别的尺子上)、设为显示尺、删除、撤销 / 重做、改 BPM (含 0)、改拍号、缩放滚动,
/// 每一步之后把尺子道、时间尺、网格要画的东西和悬停、右键菜单、吸附都算一遍。每一步有时间限制: 卡死算失败 (并打出操作记录)。
/// </summary>
[TestClass]
public sealed class RulerStressTests
{
    private static readonly TimeSpan StepBudget = TimeSpan.FromSeconds(5);

    [TestMethod]
    [DataRow(1), DataRow(2), DataRow(3), DataRow(4), DataRow(5), DataRow(6), DataRow(7), DataRow(8)]
    public void RandomRulerOperations_NeverHangOrThrow(int seed)
    {
        var log = new List<string>();
        Exception? error = null;
        int step = -1;
        var done = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            try
            {
                Run(seed, log, () => step++);
            }
            catch (Exception e)
            {
                error = e;
            }
            finally
            {
                done.Set();
            }
        }) { IsBackground = true, Name = "ruler-stress" };
        thread.Start();
        // 每一步最多 StepBudget: 超时 (卡死) 时打出最后几步
        int lastStep = -2;
        while (!done.Wait(StepBudget))
        {
            if (step == lastStep)
                Assert.Fail($"第 {step} 步卡住了 (seed {seed}), 在 {Phase}:\n" + Tail(log));
            lastStep = step;
        }
        if (error is not null) Assert.Fail($"第 {step} 步出错 (seed {seed}): {error}\n" + Tail(log));
    }

    private static string Tail(List<string> log)
    {
        lock (log) return string.Join("\n", log.TakeLast(25));
    }

    private static void Run(int seed, List<string> log, Action nextStep)
    {
        var rng = new Random(seed);
        var s = new DocumentSession();
        s.Chart.Duration = TimeRef.Ms(30000);
        var t = Fakes.CreateTimeline(s);
        t.SetViewport(1000, 400);
        t.PxPerMs = 0.1;
        t.ScrollTo(ms: 0, y: 0);
        t.RulerLaneExpanded = true;

        void Log(string text)
        {
            lock (log) log.Add(text);
            Phase = "执行 " + text.Trim();
        }

        for (int i = 0; i < 400; i++)
        {
            nextStep();
            int op = rng.Next(15);
            switch (op)
            {
                case 0:
                case 1:
                {
                    long first = rng.Next(0, 10), len = rng.Next(1, 4);
                    var mode = rng.Next(2) == 0 ? TupletMode.PerPulse : TupletMode.PerBar;
                    int n = new[] { 2, 3, 5, 6, 7 }[rng.Next(5)];
                    Log($"{i}: 连音 {first}..{first + len} {mode} {n}");
                    t.RulerService.MakeTuplet(first, first + len, mode, n);
                    break;
                }
                case 2:
                case 3:
                case 4:
                {
                    // Ctrl+R: 游标随机 (常常落在已有的尺子上, 新尺子挂在它下面)
                    t.Playhead.Ms = rng.NextDouble() * 20000;
                    Log($"{i}: Ctrl+R @ {t.Playhead.Ms:0.###}");
                    if (!t.RulerService.BeginCreation()) break;
                    if (rng.Next(3) == 0)
                        foreach (char c in rng.Next(1, 300).ToString(System.Globalization.CultureInfo.InvariantCulture))
                            t.RulerService.DraftKeyDown(RulerDraftKey.Digit, c - '0');
                    if (rng.Next(4) == 0) t.RulerService.DraftKeyDown(RulerDraftKey.Down);
                    Log($"   草稿 {t.RulerService.Draft}");
                    Phase = "draft"; Query(t, rng);
                    if (rng.Next(6) == 0) t.RulerService.CancelCreation();
                    else t.RulerService.CommitCreation();
                    break;
                }
                case 5:
                case 6:
                {
                    var list = s.Chart.Rulers.Rulers.Where(r => r.Id != RulerId.Time).ToList();
                    var r = list[rng.Next(list.Count)];
                    Log($"{i}: 显示尺切换 {r.Id}");
                    t.Grid.ToggleDisplayRuler(r.Id);
                    break;
                }
                case 7:
                case 8:
                {
                    var list = s.Chart.Rulers.Rulers.Where(r => !r.IsRoot).ToList();
                    if (list.Count == 0) break;
                    var r = list[rng.Next(list.Count)];
                    Log($"{i}: 删除 {r.Id} ({r.Start} – {r.End}, {r.Segments} 格)");
                    // 同右键菜单: 先算菜单 (含能不能删), 再删
                    _ = t.RulerLaneContextActions(t.MsToX(s.Chart.Rulers.ToMs(r.Start)) + 1, 20);
                    t.RulerService.Remove(r);
                    break;
                }
                case 9:
                    Log($"{i}: 撤销 {s.History.UndoDescription}");
                    if (s.History.CanUndo) s.History.Undo();
                    break;
                case 10:
                    Log($"{i}: 重做");
                    if (s.History.CanRedo) s.History.Redo();
                    break;
                case 11:
                {
                    // BPM: 初始 60~240, 0~3 个关键帧 (可能是 0: 冻结), 有时带曲线
                    double initial = 60 + rng.Next(180);
                    var kfs = new List<TempoKeyframe>();
                    int count = rng.Next(4);
                    double beat = 0;
                    for (int k = 0; k < count; k++)
                    {
                        beat += 1 + rng.Next(12);
                        double bpm = rng.Next(5) == 0 ? 0 : 40 + rng.Next(300);
                        var kf = rng.Next(3) == 0 && bpm > 0 ? new TempoKeyframe(TimeRef.Ms(500 * beat), bpm) : new TempoKeyframe(TimeRef.Beat(beat), bpm);
                        if (rng.Next(3) == 0) kf = kf with { Easing = Axphi.Core.Animation.Easing.Linear, Steps = 2 + rng.Next(6) };
                        kfs.Add(kf);
                    }
                    Log($"{i}: BPM {initial} " + string.Join(", ", kfs.Select(k => $"{k.Time}={k.Bpm}")));
                    s.Execute(new SetTempoCommand(s.Chart.Tempo, initial, kfs, "BPM"));
                    break;
                }
                case 12:
                {
                    long bar = rng.Next(0, 8);
                    var sig = new[] { TimeSignature.Common, new TimeSignature(3, 4), new TimeSignature(7, 8), new TimeSignature(5, 4) }[rng.Next(4)];
                    Log($"{i}: 拍号 第 {bar} 小节 {sig}");
                    t.SetMeterAtBar(bar, sig);
                    break;
                }
                case 14:
                {
                    // 工作区的一端放在某把尺子的刻度上 (拖工作区手柄时在尺子的范围里就会这样)
                    var list = s.Chart.Rulers.Rulers.Where(r => !r.IsRoot).ToList();
                    if (list.Count == 0) break;
                    var r = list[rng.Next(list.Count)];
                    var at = new TimeRef(r.Id, rng.Next(r.Segments + 1));
                    var meta = s.Metadata;
                    bool start = rng.Next(2) == 0;
                    Log($"{i}: 工作区{(start ? "起点" : "终点")} {at}");
                    s.Execute(new SetWorkAreaCommand(meta, meta.WorkAreaStart, meta.WorkAreaEnd,
                        start ? at : meta.WorkAreaStart, start ? meta.WorkAreaEnd : at));
                    break;
                }
                default:
                {
                    t.PxPerMs = Math.Exp(rng.NextDouble() * 8 - 7); // 约 0.001 ~ 3
                    t.ScrollTo(ms: rng.NextDouble() * 25000 - 2000);
                    if (rng.Next(5) == 0) t.RulerLaneExpanded = !t.RulerLaneExpanded;
                    Log($"{i}: 视图 {t.PxPerMs:0.#####} px/ms @ {t.ScrollMs:0.#}, 尺子道{(t.RulerLaneExpanded ? "展开" : "收起")}");
                    break;
                }
            }
            Query(t, rng);
        }
    }

    /// <summary>画一帧要用的东西、悬停、右键菜单、吸附都算一遍。</summary>
    private static void Query(TimelineViewModel t, Random rng)
    {
        Phase = "RulerLaneHeight"; _ = t.RulerLaneHeight;
        Phase = "RulerLaneBars"; _ = t.RulerLaneBars();
        Phase = "RulerLaneFeet"; _ = t.RulerLaneFeet();
        Phase = "RulerLaneMotherView"; _ = t.RulerLaneMotherView();
        Phase = "GeneratedRulerBars"; _ = t.GeneratedRulerBars();
        Phase = "DerivedRulerViews"; _ = t.DerivedRulerViews();
        Phase = "BeatGrid"; _ = t.BeatGrid();
        Phase = "TimeTicks"; _ = t.TimeTicks();
        Phase = "RulerDraftViewData"; _ = t.RulerDraftViewData();
        Phase = "PlayheadBeat"; _ = t.PlayheadBeat;
        Phase = "WorkAreaMs"; _ = t.WorkAreaMs;
        Phase = "HitTestWorkArea"; _ = t.HitTestWorkArea(500);
        double h = t.RulerLaneHeight;
        for (double x = 0; x <= 1000; x += 97)
            for (double y = 1; y < h; y += 7)
            {
                Phase = $"HitTestRulerLane({x}, {y})"; _ = t.HitTestRulerLane(x, y);
                Phase = $"RulerLaneTooltip({x}, {y})"; _ = t.RulerLaneTooltip(x, y);
            }
        Phase = "RulerLaneContextActions"; _ = t.RulerLaneContextActions(rng.NextDouble() * 1000, rng.NextDouble() * h);
        for (int k = 0; k < 10; k++)
        {
            double ms = rng.NextDouble() * 25000 - 1000;
            Phase = $"Snap({ms})"; _ = t.Snapper.Snap(ms, t.Rulers, t.PxPerMs, t.Playhead.Ms);
            Phase = $"Place({ms})"; _ = t.Snapper.Place(ms, t.Rulers);
        }
        Phase = "";
    }

    /// <summary>正在算的东西 (卡住时报出来)。</summary>
    private static string Phase
    {
        get => _phase;
        set => _phase = value;
    }

    private static volatile string _phase = "";
}
