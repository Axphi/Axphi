using Axphi.Core.Timing;
using Axphi.Presentation.Input;

namespace Axphi.Presentation.Timeline;

/// <summary>
/// 吸附 (界面这一侧): 吸附开关和细分、用户指定的显示尺、按像素的吸附距离、调用方给的额外目标 (其他关键帧、note、图层起止等) 和游标。
/// 网格上能落到哪里 (显示尺的刻度、冻结里的整毫秒、冻结结束点) 和不吸附时的放置是谱面的规则, 见 <see cref="TimePlacement"/>。
/// 吸附时取像素距离最近且在阈值内的; 都不在阈值内则按 <see cref="Place"/> 放置。
/// </summary>
public sealed class Snapper
{
    public const double DefaultThresholdPx = 8;

    /// <summary>
    /// B0 每拍 (四分音符) 的吸附细分数: 只用 2 的幂 (1, 2, 4, 8, 16, 32), 其他值取不小于它的 2 的幂。
    /// 三连音等连音不靠细分, 靠派生尺子 (见"变成 N 连音")。
    /// </summary>
    public int BeatDivision
    {
        get => _beatDivision;
        set => _beatDivision = (int)Math.Min(MeterMap.UnitsPerBeat, System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Max(1, value)));
    }

    private int _beatDivision = 4;

    /// <summary>时间的最小单位: 每拍分几份 (见 <see cref="TimePlacement.UnitsPerBeat"/>)。</summary>
    public int UnitsPerBeat => TimePlacement.UnitsPerBeat;

    /// <summary>
    /// 一直吸附 (时间线工具条上的"吸附"开关)。关闭时 (默认, 同旧版 / AE) 拖动不吸附, 按住 Shift 才吸附;
    /// 打开后拖动一直吸附, 按住 Shift 临时不吸附。见 <see cref="ShouldSnap"/>。
    /// </summary>
    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value) return;
            _enabled = value;
            EnabledChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private bool _enabled;

    public event EventHandler? EnabledChanged;

    /// <summary>这次拖动是否吸附: <see cref="Enabled"/> 与 Shift 异或。</summary>
    public bool ShouldSnap(InputModifiers mods) => Enabled != mods.HasFlag(InputModifiers.Shift);

    public TimeRef Snap(double ms, RulerGraph rulers, double pxPerMs, double? playheadMs = null, double thresholdPx = DefaultThresholdPx,
        IReadOnlyCollection<TimeRef>? targets = null) =>
        TrySnap(ms, rulers, pxPerMs, out var result, out _, playheadMs, thresholdPx, targets) ? result : TimePlacement.Free(ms, rulers);

    /// <summary>
    /// 用户指定的显示尺 (尺子道里选的, 存在工程里; 见 <see cref="DisplayRulerMap"/>)。没有设置时都用默认的显示尺。
    /// </summary>
    public Func<IReadOnlyCollection<RulerId>>? DisplayChoice { get; set; }

    private (RulerGraph Graph, long Version, string Key, DisplayRulerMap Map)? _mapCache;

    /// <summary>
    /// 这组尺子现在的显示尺 (按版本号和指定的显示尺缓存)。
    /// 加、删尺子和改尺子的定义都会递增 <see cref="RulerGraph.Version"/>, 不必再比尺子的个数。
    /// </summary>
    public DisplayRulerMap DisplayMap(RulerGraph rulers)
    {
        var chosen = DisplayChoice?.Invoke() ?? [];
        string key = chosen.Count == 0 ? "" : string.Join(",", chosen.Select(c => c.Value).Order(StringComparer.Ordinal));
        long v = rulers.Version;
        if (_mapCache is { } c && ReferenceEquals(c.Graph, rulers) && c.Version == v && c.Key == key) return c.Map;
        var map = DisplayRulerMap.Build(rulers, chosen);
        _mapCache = (rulers, v, key, map);
        return map;
    }

    /// <summary>
    /// 吸附; 没有候选在阈值内时返回 false, <paramref name="result"/> 为 <see cref="Place"/> 的放置。是否要吸附由调用方决定 (<see cref="ShouldSnap"/>)。
    /// 网格候选见 <see cref="TimePlacement.SnapCandidates"/> (母尺是吸附细分 <see cref="BeatDivision"/>; 被盖住的尺子不吸附)。
    /// <paramref name="targets"/> 是额外的吸附目标 (其他关键帧、note、图层起止等), 吸上时原样返回该目标。
    /// 距离相同时网格优先于额外目标; 游标严格更近时才选游标。
    /// </summary>
    public bool TrySnap(double ms, RulerGraph rulers, double pxPerMs, out TimeRef result, out double distanceMs,
        double? playheadMs = null, double thresholdPx = DefaultThresholdPx, IReadOnlyCollection<TimeRef>? targets = null)
    {
        distanceMs = double.PositiveInfinity;
        double bestDist = thresholdPx / pxPerMs;
        TimeRef? best = null;

        void Consider(TimeRef candidate, double cms, bool tieWins)
        {
            double d = Math.Abs(cms - ms);
            if (d < bestDist || (tieWins && d <= bestDist)) { bestDist = d; best = candidate; }
        }

        var map = DisplayMap(rulers);
        foreach (var c in TimePlacement.SnapCandidates(ms, map, BeatDivision, bestDist)) Consider(c.Time, c.Ms, true);

        if (targets is not null)
            foreach (var t in targets) Consider(t, rulers.ToMs(t), false);

        if (playheadMs is { } p && Math.Abs(p - ms) < bestDist)
        {
            distanceMs = Math.Abs(p - ms);
            result = Place(p, rulers);
            return true;
        }
        if (best is { } b)
        {
            distanceMs = bestDist;
            result = b;
            return true;
        }
        result = Place(ms, rulers);
        return false;
    }

    /// <summary>
    /// 时刻 <paramref name="ms"/> 处默认的显示尺 (不看用户指定的): 在覆盖这一时刻的可见尺子里, 没有被 (同样覆盖这一时刻的) 别的尺子依赖的那把
    /// (这一时刻尺子 DAG 的终点, 即嵌套最深的); 有多把时越后创建的越优先。没有时返回 null, 用母尺 B0。见 <see cref="DisplayRulerMap"/>。
    /// <para>例: 三连音尺上嵌套了一把只覆盖其中一段的五连音尺, 那一段用五连音尺, 三连音尺的其余部分仍用三连音尺。</para>
    /// </summary>
    public static Ruler? ActiveRulerAt(double ms, RulerGraph rulers)
    {
        var id = DisplayRulerMap.Build(rulers).At(ms);
        return id == RulerId.Beat ? null : rulers.Find(id);
    }

    /// <summary>时刻 <paramref name="ms"/> 处的显示尺 (看用户指定的显示尺)。</summary>
    public RulerId DisplayRulerAt(double ms, RulerGraph rulers) => DisplayMap(rulers).At(ms);

    /// <summary>不吸附时的放置 (按现在的显示尺, 见 <see cref="TimePlacement.Place"/>)。</summary>
    public TimeRef Place(double ms, RulerGraph rulers, int direction = 0) => TimePlacement.Place(ms, DisplayMap(rulers), direction);

    /// <summary><see cref="Place"/> 的毫秒值 (游标用): <paramref name="free"/> (自由游标) 时取整毫秒。</summary>
    public double PlaceMs(double ms, RulerGraph rulers, bool free = false) => TimePlacement.PlaceMs(ms, DisplayMap(rulers), free);
}
