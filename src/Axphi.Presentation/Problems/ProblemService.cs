using Axphi.Core.Model;
using Axphi.Presentation.Audio;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Services;
using Axphi.Presentation.Timeline;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Axphi.Presentation.Problems;

/// <summary>
/// 谱面里的问题 (错误和警告) 汇总, 给主窗口右上角的问题栏 (单例服务)。问题由几个来源 (<see cref="IProblemProvider"/>) 找出:
/// 属性表达式、关键帧表达式、缓动 (公式非法、值被截取、和关键帧冲突)、不在刻度上的时间 (<see cref="OffTickProblems"/>)。各处原有的就地提示 (时间线上的错误标记、缓动面板的提示)
/// 和这里用同一套检查 (<see cref="ExpressionChecks"/>、<see cref="Core.Animation.EasingConflicts"/>), 两处结论一致。
/// <para>什么时候重新检查 (节流, 不会每帧都查): 谱面变了 (<see cref="DocumentSession.ModelChanged"/>, 含换工程) 之后全部重查;
/// 游标停着时移动、播放停下时只重查和游标时刻有关的来源 (属性表达式在游标处求值, 同时间线轨道头)。
/// 请求都经 <see cref="IUiScheduler"/> 推迟 <see cref="ThrottleDelay"/>, 这期间的多次修改 (例如拖动) 合成一次检查。</para>
/// <para>问题按级别 (错误在前), 再按位置排序: BPM 在前, 判定线按时间线上的顺序, 线上先是判定线的属性、后是 note 的属性
/// (属性按时间线上的行序), 同一属性里按关键帧时刻。</para>
/// </summary>
public sealed partial class ProblemService : ObservableObject
{
    /// <summary>修改之后等多久再检查。</summary>
    public static readonly TimeSpan ThrottleDelay = TimeSpan.FromMilliseconds(250);

    private readonly DocumentSession _session;
    private readonly Playhead _playhead;
    private readonly PlaybackController _playback;
    private readonly IUiScheduler _scheduler;
    private readonly IProblemProvider[] _providers;
    private readonly List<Problem>?[] _results;
    private bool _scheduled;

    public ProblemService(DocumentSession session, Playhead playhead, PlaybackController playback, IUiScheduler? scheduler = null)
    {
        _session = session;
        _playhead = playhead;
        _playback = playback;
        _scheduler = scheduler ?? ImmediateScheduler.Instance;
        _providers = [new PropertyExpressionProblems(), new KeyframeExpressionProblems(), new EasingProblems(), new TempoProblems(), new OffTickProblems()];
        _results = new List<Problem>?[_providers.Length];

        session.ModelChanged += (_, _) => Invalidate(playheadOnly: false);
        // 属性表达式在游标处求值: 游标停着时移动、播放停下后重查 (播放中不查)
        playhead.PropertyChanged += (_, _) =>
        {
            if (!_playback.IsPlaying) Invalidate(playheadOnly: true);
        };
        playback.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlaybackController.IsPlaying) && !_playback.IsPlaying) Invalidate(playheadOnly: true);
        };
        Refresh();
    }

    /// <summary>当前的问题, 已排序 (见类说明)。每次检查后整体换成新的列表 (有变化时才换, 并发出 <see cref="Changed"/>)。</summary>
    [ObservableProperty] private IReadOnlyList<Problem> _problems = [];

    [ObservableProperty] private int _errorCount;

    [ObservableProperty] private int _warningCount;

    public bool HasProblems => Problems.Count > 0;

    /// <summary>问题列表变了。</summary>
    public event EventHandler? Changed;

    /// <summary>已经安排了检查、还没执行。</summary>
    public bool IsRefreshPending => _scheduled;

    /// <summary>标记要重查 (<paramref name="playheadOnly"/>: 只重查和游标有关的来源), 并安排一次检查 (已经安排了就不重复安排)。</summary>
    public void Invalidate(bool playheadOnly = false)
    {
        for (int i = 0; i < _providers.Length; i++)
            if (!playheadOnly || _providers[i].DependsOnPlayhead) _results[i] = null;
        if (_scheduled) return;
        _scheduled = true;
        _scheduler.Schedule(ThrottleDelay, () =>
        {
            _scheduled = false;
            Update();
        });
    }

    /// <summary>立即全部重查。</summary>
    public void Refresh()
    {
        Array.Clear(_results);
        Update();
    }

    /// <summary>重查标记过的来源, 合并、排序; 结果有变化时更新列表和计数。</summary>
    private void Update()
    {
        var context = new ProblemContext(_session.Chart, _session.Expressions, _playhead.Ms, _session.Metadata);
        for (int i = 0; i < _providers.Length; i++)
        {
            if (_results[i] is not null) continue;
            var list = new List<Problem>();
            _providers[i].Collect(context, list);
            _results[i] = list;
        }
        var all = Sort(_results.SelectMany(r => r!), _session.Chart);
        if (all.SequenceEqual(Problems)) return;
        Problems = all;
        ErrorCount = all.Count(p => p.Level == ProblemLevel.Error);
        WarningCount = all.Count - ErrorCount;
        OnPropertyChanged(nameof(HasProblems));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>按级别、位置排序, 并填好位置文字。</summary>
    internal static IReadOnlyList<Problem> Sort(IEnumerable<Problem> problems, Chart chart)
    {
        var lineOrder = new Dictionary<string, int>();
        foreach (var t in chart.Layout.Descendants().OfType<LineTrack>()) lineOrder.TryAdd(t.LineId, lineOrder.Count);
        var lineProps = PropertyCatalog.Line.Select(d => d.Id).ToList();
        var noteProps = PropertyCatalog.Note.Select(d => d.Id).ToList();

        (int Level, int Line, int Note, int Property, double Time, int Slot, int Source) KeyOf(Problem p)
        {
            var l = p.Location;
            int line = l.Line is null ? -1 : lineOrder.GetValueOrDefault(l.Line.Id, int.MaxValue);
            int note = l.Line is null || l.Note is null ? -1 : l.Line.IndexOfNote(l.Note);
            int prop = (l.Note is null ? lineProps : noteProps).IndexOf(l.PropertyId);
            // 同一时刻的双向关键帧: 进入值在前
            return ((int)p.Level, line, note, prop, l.TimeMs ?? double.NegativeInfinity, l.InSlot ? 0 : 1, (int)p.Source);
        }

        return problems.Select(p => (Key: KeyOf(p), Problem: p with { LocationText = LocationTextOf(p.Location) }))
            .OrderBy(x => x.Key).Select(x => x.Problem).ToList();
    }

    /// <summary>位置文字: "判定线名 · note 名 · 属性 · 时刻 (进入值)"; BPM 是 "BPM · 时刻"。</summary>
    public static string LocationTextOf(ProblemLocation location)
    {
        var parts = new List<string>();
        if (location.Line is { } line)
        {
            parts.Add(string.IsNullOrEmpty(line.Name) ? "判定线" : line.Name);
            if (location.Note is { } note) parts.Add(string.IsNullOrEmpty(note.Name) ? $"note #{line.IndexOfNote(note) + 1}" : note.Name);
        }
        parts.Add(location.PropertyName);
        if (location.TimeMs is { } ms)
        {
            string time = TimeFormat.Clock(ms);
            if (location.Keyframe is { IsSplit: true }) time += location.InSlot ? " (进入值)" : " (离开值)";
            parts.Add(time);
        }
        return string.Join(" · ", parts);
    }
}
