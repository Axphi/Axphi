using Axphi.Core.Model;
using Axphi.Core.Scene;
using Axphi.Presentation.Documents;

namespace Axphi.Presentation.Preview;

/// <summary>
/// 帧缓存 (像 AE 那样): 时间按帧率量化, 每帧求出的场景状态 (不是位图) 缓存起来, 播放或拖动游标经过的帧之后直接取用。
/// 谱面一改就全部作废。时间线上方的绿条显示 <see cref="CachedRanges"/>。
/// 超出内存预算时先丢掉最早缓存的帧。
/// </summary>
public sealed class FrameCache
{
    public const double DefaultFps = 60;
    public const long DefaultBudgetBytes = 512L * 1024 * 1024;

    private readonly DocumentSession _session;
    private readonly Dictionary<long, SceneFrame> _frames = [];
    private readonly Queue<long> _order = new();
    private SceneEvaluator _evaluator;
    private Chart _chart;
    private List<(double StartMs, double EndMs)>? _ranges;

    public FrameCache(DocumentSession session, double fps = DefaultFps, long budgetBytes = DefaultBudgetBytes)
    {
        _session = session;
        Fps = fps;
        BudgetBytes = budgetBytes;
        _chart = session.Chart;
        _evaluator = new SceneEvaluator(_chart);
        session.ModelChanged += (_, _) =>
        {
            if (!ReferenceEquals(_chart, session.Chart))
            {
                _chart = session.Chart;
                _evaluator = new SceneEvaluator(_chart) { CullScale = _evaluator.CullScale };
            }
            else
            {
                _evaluator.Invalidate();
            }
            Clear();
        };
    }

    public double Fps { get; }

    public long BudgetBytes { get; }

    public long UsedBytes { get; private set; }

    public int Count => _frames.Count;

    /// <summary>缓存内容变了 (新增一帧或清空)。</summary>
    public event EventHandler? Changed;

    public SceneEvaluator Evaluator => _evaluator;

    /// <summary>
    /// note 剔除范围是画面的几倍 (见 <see cref="SceneEvaluator.CullScale"/>; 预览按 显示 面板里的设置设它)。
    /// 改了以后缓存的帧作废。
    /// </summary>
    public double CullScale
    {
        get => _evaluator.CullScale;
        set
        {
            double old = _evaluator.CullScale;
            _evaluator.CullScale = value;
            if (_evaluator.CullScale != old) Clear();
        }
    }

    public long FrameOf(double ms) => (long)Math.Floor(ms * Fps / 1000 + 1e-9);

    public double MsOf(long frame) => frame * 1000 / Fps;

    public bool IsCached(double ms) => _frames.ContainsKey(FrameOf(ms));

    /// <summary>取某一时刻所在帧的场景 (没缓存就现算并存起来)。</summary>
    public SceneFrame Get(double ms)
    {
        long f = FrameOf(ms);
        if (_frames.TryGetValue(f, out var frame)) return frame;
        frame = _evaluator.Evaluate(MsOf(f));
        _frames[f] = frame;
        _order.Enqueue(f);
        UsedBytes += frame.EstimatedBytes;
        while (UsedBytes > BudgetBytes && _order.TryDequeue(out long old))
            if (old != f && _frames.Remove(old, out var removed)) UsedBytes -= removed.EstimatedBytes;
        _ranges = null;
        Changed?.Invoke(this, EventArgs.Empty);
        return frame;
    }

    public void Clear()
    {
        if (_frames.Count == 0) return;
        _frames.Clear();
        _order.Clear();
        UsedBytes = 0;
        _ranges = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>已缓存的时间段 (毫秒, 升序, 相邻的帧合并)。</summary>
    public IReadOnlyList<(double StartMs, double EndMs)> CachedRanges()
    {
        if (_ranges is not null) return _ranges;
        var keys = _frames.Keys.ToArray();
        Array.Sort(keys);
        var ranges = new List<(double, double)>();
        int i = 0;
        while (i < keys.Length)
        {
            int j = i;
            while (j + 1 < keys.Length && keys[j + 1] == keys[j] + 1) j++;
            ranges.Add((MsOf(keys[i]), MsOf(keys[j] + 1)));
            i = j + 1;
        }
        return _ranges = ranges;
    }
}
