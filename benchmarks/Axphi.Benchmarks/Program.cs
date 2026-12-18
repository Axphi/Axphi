using System.Diagnostics;
using Axphi.Benchmarks;
using Axphi.Core.Audio;
using Axphi.Core.Editing;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Scene;
using Axphi.Core.Timing;
using Axphi.Expressions;
using Axphi.Presentation.Audio;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Editing;
using Axphi.Presentation.Preview;
using Axphi.Presentation.Timeline;

// 性能基准 (不是单元测试): dotnet run -c Release --project benchmarks/Axphi.Benchmarks [-- 过滤词]
// 每项先预热, 再跑几批取最快一批的平均值; 分配量是每次操作在当前线程上分配的字节数。
string? filter = args.Length > 0 ? args[0] : null;
Console.WriteLine($"{"case",-52} {"mean",12} {"alloc/op",14}");

foreach (var variant in Enum.GetValues<ChartVariant>())
{
    var chart = SyntheticCharts.Build(variant);
    int notes = chart.Lines.Sum(l => l.Notes.Count);
    Console.WriteLine($"--- {variant}: {chart.Lines.Count} lines, {notes} notes ---");

    var runtime = new ExpressionRuntime();
    runtime.Bind(chart);
    var eval = new SceneEvaluator(chart);
    foreach (double t in (double[])[2_000, 45_000, 90_000, 170_000])
    {
        int visible = eval.Evaluate(t).Notes.Length;
        Run($"{variant} Evaluate @{t / 1000:0}s ({visible} notes drawn)", () => eval.Evaluate(t), 200);
    }
    // 播放: 连续 600 帧 (60fps, 10 秒) 从 30s 起, 每帧一个新时刻
    int frame = 0;
    Run($"{variant} Evaluate playback (per frame)", () => eval.Evaluate(30_000 + (frame++ % 600) * 1000.0 / 60), 600);

    Run($"{variant} ExpressionRuntime.Bind", () => runtime.Bind(chart), 50);
    Run($"{variant} SceneEvaluator Prepare (unchanged)", () =>
    {
        eval.Invalidate();
        _ = eval.TotalNoteCount;
    }, 50);
    var moved = chart.Lines[7].Notes[20];
    var movedHit = moved.HitTime;
    int edits = 0;
    Run($"{variant} SceneEvaluator Prepare (note moved)", () =>
    {
        moved.HitTime = TimeRef.Ms(movedHit.Local + (++edits % 2));
        eval.Invalidate();
        _ = eval.TotalNoteCount;
    }, 50);
    moved.HitTime = movedHit;
    runtime.Unbind(chart);

    // 整条管线: 会话 + 时间线 + 帧缓存 (同测试里的 Fakes.CreateTimeline)
    var s = new DocumentSession();
    s.OpenImported(new Project { Chart = chart }, "bench");
    var engine = new NullAudioEngine();
    var playhead = new Playhead();
    var audio = new AudioTrack(s, engine);
    var playback = new PlaybackController(s, playhead, audio, engine);
    var grid = new TimeGrid(s, playhead, playback);
    var selection = new SelectionService(s, new NoteSelection(s));
    var cache = new FrameCache(s);
    var timeline = new TimelineViewModel(s, playhead, grid, selection, new RulerService(s, grid, selection, playhead), audio, playback, cache);
    playhead.Ms = 45_000;
    timeline.ExpandLine(chart.Lines[0]);
    _ = timeline.Rows.Count;
    cache.Get(playhead.Ms);

    Run($"{variant} Timeline rows rebuild", () =>
    {
        s.NotifyViewStateChanged();
        _ = timeline.Rows.Count;
    }, 200);

    // 拖动 note: 每一步执行一次命令 (事务里合并), 然后预览取当前帧、时间线取行
    var note = chart.Lines[3].Notes[10];
    var hit0 = note.HitTime;
    using (s.BeginInteractiveEdit("移动 note"))
    {
        int step = 0;
        Run($"{variant} drag step: note time", () =>
        {
            s.Execute(new SetNoteTimesCommand([(note, TimeRef.Ms(hit0.Local + (++step % 20)), note.HoldEnd)]));
            cache.Get(playhead.Ms);
            _ = timeline.Rows.Count;
        }, 100);
    }

    // 拖动关键帧: 判定线 0 的位置关键帧改值
    var pos = chart.Lines[0].Properties.Position;
    using (s.BeginInteractiveEdit("移动关键帧"))
    {
        int step = 0;
        Run($"{variant} drag step: line keyframe", () =>
        {
            var old = pos.Keyframes[5];
            var @new = old with { Value = new Vec2(++step % 7, old.Value.Y) };
            s.Execute(new KeyframesCommand("移动关键帧", [new KeyframeChange(pos, old, @new)], "kf"));
            cache.Get(playhead.Ms);
            _ = timeline.Rows.Count;
        }, 100);
    }
}

void Run(string name, Action action, int iterations)
{
    if (filter is not null && !name.Contains(filter, StringComparison.OrdinalIgnoreCase)) return;
    for (int i = 0; i < Math.Max(3, iterations / 10); i++) action(); // 预热
    double best = double.MaxValue;
    long bestAlloc = 0;
    for (int batch = 0; batch < 3; batch++)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        long a0 = GC.GetAllocatedBytesForCurrentThread();
        long t0 = Stopwatch.GetTimestamp();
        for (int i = 0; i < iterations; i++) action();
        double us = Stopwatch.GetElapsedTime(t0).TotalMicroseconds / iterations;
        long alloc = (GC.GetAllocatedBytesForCurrentThread() - a0) / iterations;
        if (us < best)
        {
            best = us;
            bestAlloc = alloc;
        }
    }
    Console.WriteLine($"{name,-52} {Format(best),12} {bestAlloc / 1024.0,11:0.0} KB");
}

static string Format(double us) => us >= 1000 ? $"{us / 1000:0.00} ms" : $"{us:0.0} µs";

internal sealed class NullAudioEngine : IAudioEngine
{
    public bool IsAvailable => false;
    public int SampleRate => 48000;
    public AudioClip Decode(string fileName, byte[] data, CancellationToken ct) => throw new NotSupportedException();
    public void SetClip(AudioClip? clip) { }
    public void Play(double clipMs) => IsPlaying = true;
    public void Pause() => IsPlaying = false;
    public bool IsPlaying { get; private set; }
    public double PositionMs => 0;
    public float Volume { get; set; } = 1;
    public double Speed { get; set; } = 1;
    public bool PreservePitch { get; set; } = true;
    public void SetHitsounds(IReadOnlyList<HitsoundEvent> events) { }
    public float HitsoundVolume { get; set; } = 1;
    public float MetronomeVolume { get; set; } = 1;
    public void Dispose() { }
}
