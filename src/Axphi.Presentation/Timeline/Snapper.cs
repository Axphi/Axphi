using Axphi.Core.Timing;

namespace Axphi.Presentation.Timeline;

/// <summary>
/// 把一个毫秒时刻吸附成 <see cref="TimeRef"/>。候选: 显示尺 (<see cref="DisplayRulerMap"/>) 的刻度 —— 母尺是 B0 的细分网格, 连音尺等的范围里是它们的刻度 (被盖住的尺子不吸附)、T0 整毫秒 (若启用, 且在冻结中)、
/// 调用方给的额外目标、游标。取像素距离最近且在阈值内的; 都不在阈值内则按 <see cref="Place"/> 放置。
/// <para>
/// 离散 (同 AE 的帧): 关键帧、note、图层等一切位置都落在尺子的离散点上 —— B0 的最小单位 (每拍 <see cref="UnitsPerBeat"/> 份,
/// 4/4 拍即 1/128 小节)。时间线上的"自由"只影响游标 (可以停在单位之间, 视觉用), 不影响物体的位置;
/// 想要连续的时间位置, 将来要声明一把自由尺并在其中放置 (随处自由会破坏音乐的小节性)。
/// BPM=0 冻结期间拍子分不出时刻, 用 T0 整毫秒。冻结结束的那一刻 (拍子从冻结的那一拍接着走, 是 T0 上结束冻结的 BPM 关键帧的位置)
/// 是冻结 (连续的毫秒) 和拍子 (离散的刻度) 的交界: 拍尺上同一拍在冻结起点和这里各有一个位置, B0 的拍只能表示起点,
/// 所以这里是一个单独的刻度 (T0 上的那个毫秒), 吸附和放置都能落上去。
/// </para>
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

    /// <summary>
    /// 时间的最小单位: 每拍分几份。固定为 32 (128 分音符; 4/4 拍一小节 128 份, 同旧版的 tick)。
    /// 2 的幂的吸附细分落在这个格点上; 拍号点在格点上时, 它后面的小节线、拍线也在格点上 (拍号点也可以放在连音尺的刻度上)。
    /// </summary>
    public int UnitsPerBeat => MeterMap.UnitsPerBeat;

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
        TrySnap(ms, rulers, pxPerMs, out var result, out _, playheadMs, thresholdPx, targets) ? result : Free(ms, rulers);

    /// <summary>
    /// 用户指定的显示尺 (尺子道里选的, 存在工程里; 见 <see cref="DisplayRulerMap"/>)。没有设置时都用默认的显示尺。
    /// </summary>
    public Func<IReadOnlyCollection<RulerId>>? DisplayChoice { get; set; }

    private (RulerGraph Graph, long Version, int Count, string Key, DisplayRulerMap Map)? _mapCache;

    /// <summary>这组尺子现在的显示尺 (按版本号和指定的显示尺缓存)。</summary>
    public DisplayRulerMap DisplayMap(RulerGraph rulers)
    {
        var chosen = DisplayChoice?.Invoke() ?? [];
        string key = chosen.Count == 0 ? "" : string.Join(",", chosen.Select(c => c.Value).Order(StringComparer.Ordinal));
        long v = rulers.Version;
        int count = rulers.Rulers.Count();
        if (_mapCache is { } c && ReferenceEquals(c.Graph, rulers) && c.Version == v && c.Count == count && c.Key == key) return c.Map;
        var map = DisplayRulerMap.Build(rulers, chosen);
        _mapCache = (rulers, v, count, key, map);
        return map;
    }

    /// <summary>
    /// 吸附; 没有候选在阈值内时返回 false, <paramref name="result"/> 为自由放置。是否要吸附由调用方决定 (<see cref="ShouldSnap"/>)。
    /// 网格候选只有显示尺的刻度 (母尺是吸附细分 <see cref="BeatDivision"/>; 被盖住的尺子不吸附, 见 <see cref="DisplayRulerMap"/>)。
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
        foreach (var t in map.TicksAround(ms, Math.Max(1, BeatDivision), id => IsSnapRuler(id, rulers)))
            Consider(t.Time.Ruler == RulerId.Beat ? TimeRef.Beat(Normalize(t.Time.Local)) : t.Time, t.Ms, true);
        if (map.At(ms) == RulerId.Beat && rulers.Find(RulerId.Time) is { SnapEnabled: true } && IsFrozen(ms, rulers))
            Consider(TimeRef.Ms(Math.Round(ms)), Math.Round(ms), true);
        if (IsSnapRuler(RulerId.Beat, rulers))
            foreach (var end in FreezeEnds(ms, rulers, map, bestDist))
                Consider(TimeRef.Ms(end), end, true);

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

    /// <summary>显示尺是 <paramref name="id"/> 的段能不能吸附 (母尺要可见且启用吸附, 派生尺子要启用吸附)。</summary>
    private static bool IsSnapRuler(RulerId id, RulerGraph rulers) =>
        rulers.Find(id) is { SnapEnabled: true } r && (id != RulerId.Beat || r.Visible);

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

    /// <summary>
    /// 不吸附时的放置: 落到显示尺 (<see cref="DisplayRulerMap"/>, 例如连音尺) 最近的刻度上; 母尺的段里落到 B0 的最小单位上
    /// (冻结中取 T0 整毫秒)。被盖住的尺子的刻度不能落上去; 两段交界处只有是显示尺的刻度时才能落上去。
    /// <paramref name="direction"/>: 0 取最近的, 负数向前取 (不晚于 ms), 正数向后取 (不早于 ms) —— 限制最短长度时用。
    /// </summary>
    public TimeRef Place(double ms, RulerGraph rulers, int direction = 0)
    {
        if (!double.IsFinite(ms)) return Free(ms, rulers);
        var map = DisplayMap(rulers);
        const double eps = 1e-6; // 恰好在刻度上时不要因浮点误差跳到下一格
        if (map.At(ms) == RulerId.Beat && IsFrozen(ms, rulers))
        {
            Func<double, double> round = direction switch { < 0 => Math.Floor, > 0 => Math.Ceiling, _ => Math.Round };
            double r = round(ms);
            // 冻结结束的那一刻 (不一定是整毫秒) 比取整更近时落在它上面
            foreach (var end in FreezeEnds(ms, rulers, map, 1))
                if (Math.Abs(end - ms) < Math.Abs(r - ms) && !(direction < 0 && end > ms + eps || direction > 0 && end < ms - eps)) r = end;
            return TimeRef.Ms(r);
        }
        TimeRef? best = null;
        double bestDist = double.PositiveInfinity;
        foreach (var t in map.TicksAround(ms, UnitsPerBeat))
        {
            if (direction < 0 && t.Ms > ms + eps || direction > 0 && t.Ms < ms - eps) continue;
            double d = Math.Abs(t.Ms - ms);
            if (d < bestDist - 1e-9)
            {
                bestDist = d;
                best = t.Time.Ruler == RulerId.Beat ? TimeRef.Beat(Normalize(t.Time.Local)) : t.Time;
            }
        }
        // 冻结结束的那一刻也是母尺上的一个刻度
        foreach (var end in FreezeEnds(ms, rulers, map, bestDist))
        {
            if (direction < 0 && end > ms + eps || direction > 0 && end < ms - eps) continue;
            if (Math.Abs(end - ms) < bestDist - 1e-9)
            {
                bestDist = Math.Abs(end - ms);
                best = TimeRef.Ms(end);
            }
        }
        return best ?? Free(ms, rulers);
    }

    /// <summary><see cref="Place"/> 的毫秒值 (游标用): <paramref name="free"/> (自由游标) 时取整毫秒。</summary>
    public double PlaceMs(double ms, RulerGraph rulers, bool free = false)
    {
        if (!double.IsFinite(ms)) return ms;
        if (free) return Math.Round(ms);
        double q = rulers.ToMs(Place(ms, rulers));
        return double.IsFinite(q) ? q : Math.Round(ms);
    }

    /// <summary>
    /// 离 <paramref name="ms"/> 不超过 <paramref name="maxDist"/> 毫秒的冻结结束点 (拍子重新开始走的时刻), 只取母尺是显示尺的地方
    /// (冻结结束点在 B0 上没有写法, 是 T0 的毫秒)。
    /// </summary>
    internal static IEnumerable<double> FreezeEnds(double ms, RulerGraph rulers, DisplayRulerMap map, double maxDist)
    {
        foreach (var f in rulers.Tempo.Freezes)
        {
            if (f.IsEndless || !(Math.Abs(f.EndMs - ms) <= maxDist)) continue;
            if (map.At(f.EndMs) == RulerId.Beat) yield return f.EndMs;
        }
    }

    /// <summary>BPM=0 冻结中: 拍子无法区分这一时刻。</summary>
    internal static bool IsFrozen(double ms, RulerGraph rulers, double? beat = null) =>
        Math.Abs(rulers.ToMs(TimeRef.Beat(beat ?? rulers.ToLocal(RulerId.Beat, ms))) - ms) > 0.01;

    /// <summary>不吸附: B0 小数, 冻结期间用 T0。</summary>
    public static TimeRef Free(double ms, RulerGraph rulers)
    {
        double beat = rulers.ToLocal(RulerId.Beat, ms);
        return Math.Abs(rulers.ToMs(TimeRef.Beat(beat)) - ms) < 0.01 ? TimeRef.Beat(beat) : TimeRef.Ms(ms);
    }

    /// <summary>
    /// 把一组关键帧整体平移: 拖动的那个 (anchor) 从 <paramref name="anchorFrom"/> 移到 <paramref name="anchorTo"/>,
    /// 其余的按各自的尺子做等量平移, 尽量保持"在刻度上"的语义 (避免 4.2500000001 这种浮点尾巴):
    /// <list type="bullet">
    /// <item>和 anchor 在同一把尺子上: 按这把尺子的局部坐标差。</item>
    /// <item>存成拍 (B0): 按拍差 (变速前后仍落在同样的拍上)。</item>
    /// <item>存成毫秒 (T0): 按毫秒差。</item>
    /// <item>别的尺子: 仍留在自己的尺子上; 按拍等分的尺子按拍差平移 (变速前后仍在刻度上), 按毫秒等分的按毫秒差。
    /// anchor 在 T0 上 (BPM 为 0 的冻结里, 拍子分不出移动量) 时都按毫秒差。</item>
    /// </list>
    /// </summary>
    public static TimeRef Shift(TimeRef original, TimeRef anchorFrom, TimeRef anchorTo, RulerGraph rulers)
    {
        if (original.Ruler == anchorFrom.Ruler && anchorFrom.Ruler == anchorTo.Ruler)
            return original with { Local = Normalize(original.Local + (anchorTo.Local - anchorFrom.Local)) };

        double beatDelta = rulers.ToBeat(anchorTo) - rulers.ToBeat(anchorFrom);
        if (original.Ruler == RulerId.Beat)
            return original with { Local = Normalize(original.Local + beatDelta) };

        double msDelta = rulers.ToMs(anchorTo) - rulers.ToMs(anchorFrom);
        if (original.Ruler == RulerId.Time)
            return original with { Local = Normalize(original.Local + msDelta) };

        bool byBeat = rulers.Find(original.Ruler) is { Domain: RulerDomain.Beat }
                      && anchorFrom.Ruler != RulerId.Time && anchorTo.Ruler != RulerId.Time;
        double ms = byBeat ? rulers.ToMs(TimeRef.Beat(rulers.ToBeat(original) + beatDelta)) : rulers.ToMs(original) + msDelta;
        double local = rulers.ToLocal(original.Ruler, ms);
        return double.IsFinite(local) ? original with { Local = Normalize(local) } : Free(ms, rulers);
    }

    /// <summary>去掉浮点尾巴: 离某个小分母分数极近时取那个分数。</summary>
    public static double Normalize(double v)
    {
        double whole = Math.Floor(v);
        return TimeFormat.TryRational(v - whole, 128, out int n, out int d) ? whole + (double)n / d : v;
    }
}
