namespace Axphi.Core.Timing;

/// <summary>吸附的一个网格候选: 时间引用和它的毫秒。</summary>
public readonly record struct PlacementTick(TimeRef Time, double Ms);

/// <summary>
/// 时间的落点规则 (纯计算, 只看谱面的尺子、BPM 和显示尺, 与界面无关; 时间线、判定线编辑区、属性面板都按它放置)。
/// <para>
/// 离散 (同 AE 的帧): 关键帧、note、图层等一切位置都落在尺子的离散点上 —— 显示尺 (<see cref="DisplayRulerMap"/>) 的刻度,
/// 母尺的段里是 B0 的最小单位 (每拍 <see cref="UnitsPerBeat"/> 份, 4/4 拍即 1/128 小节)。
/// 时间线上的"自由"只影响游标 (可以停在单位之间, 视觉用), 不影响物体的位置;
/// 想要连续的时间位置, 声明一把自由尺 (<see cref="RulerKind.Free"/>) 并在其中放置: 它是显示尺的地方刻度是整毫秒 (同 T0; 随处自由会破坏音乐的小节性)。
/// </para>
/// <para>
/// BPM=0 冻结: 冻结期间拍子分不出时刻 (<see cref="BeatAt"/> 为 NaN), 用 T0 整毫秒。冻结结束的那一刻 (拍子从冻结的那一拍接着走,
/// 是 T0 上结束冻结的 BPM 关键帧的位置) 是冻结 (连续的毫秒) 和拍子 (离散的刻度) 的交界: 拍尺上同一拍在冻结起点和这里各有一个位置,
/// B0 的拍只能表示起点, 所以这里是一个单独的刻度 (T0 上的那个毫秒, 见 <see cref="FreezeEnds"/>), 吸附和放置都能落上去。
/// </para>
/// </summary>
public static class TimePlacement
{
    /// <summary>时间的最小单位: 每拍分几份 (固定 32, 即 128 分音符; 4/4 拍一小节 128 份, 同旧版的 tick)。</summary>
    public const int UnitsPerBeat = MeterMap.UnitsPerBeat;

    // ================= BPM=0 冻结 =================

    /// <summary>
    /// 时刻 <paramref name="ms"/> 在拍子 (B0) 上的拍; 拍子表示不了这一时刻 (BPM=0 的冻结里, 拍子停在冻结起点) 时为 NaN。
    /// 挂在 B0 还是 T0 上、游标是否跟着拍走, 都按它判断。
    /// </summary>
    public static double BeatAt(double ms, RulerGraph rulers)
    {
        double beat = rulers.ToLocal(RulerId.Beat, ms);
        return double.IsFinite(beat) && Math.Abs(rulers.ToMs(TimeRef.Beat(beat)) - ms) < 0.01 ? beat : double.NaN;
    }

    /// <summary>BPM=0 冻结中: 拍子无法区分这一时刻 (<see cref="BeatAt"/> 为 NaN)。</summary>
    public static bool IsFrozen(double ms, RulerGraph rulers) => !double.IsFinite(BeatAt(ms, rulers));

    /// <summary>
    /// 离 <paramref name="ms"/> 不超过 <paramref name="maxDist"/> 毫秒的冻结结束点 (拍子重新开始走的时刻), 只取母尺是显示尺的地方
    /// (冻结结束点在 B0 上没有写法, 是 T0 的毫秒)。
    /// </summary>
    public static IEnumerable<double> FreezeEnds(double ms, DisplayRulerMap display, double maxDist)
    {
        foreach (var f in display.Rulers.Tempo.Freezes)
        {
            if (f.IsEndless || !(Math.Abs(f.EndMs - ms) <= maxDist)) continue;
            if (display.At(f.EndMs) == RulerId.Beat) yield return f.EndMs;
        }
    }

    // ================= 放置 =================

    /// <summary>不吸附也不放到刻度上: B0 的小数拍, 冻结期间用 T0。</summary>
    public static TimeRef Free(double ms, RulerGraph rulers) =>
        BeatAt(ms, rulers) is var beat && double.IsFinite(beat) ? TimeRef.Beat(beat) : TimeRef.Ms(ms);

    /// <summary>
    /// 不吸附时的放置: 落到显示尺 (例如连音尺) 最近的刻度上; 母尺的段里落到 B0 的最小单位上 (冻结中取 T0 整毫秒, 冻结结束点更近时取它)。
    /// 被盖住的尺子的刻度不能落上去; 两段交界处只有是显示尺的刻度时才能落上去。
    /// <paramref name="direction"/>: 0 取最近的, 负数向前取 (不晚于 ms), 正数向后取 (不早于 ms) —— 限制最短长度时用。
    /// </summary>
    public static TimeRef Place(double ms, DisplayRulerMap display, int direction = 0)
    {
        var rulers = display.Rulers;
        if (!double.IsFinite(ms)) return Free(ms, rulers);
        const double eps = 1e-6; // 恰好在刻度上时不要因浮点误差跳到下一格
        bool Allowed(double t) => !(direction < 0 && t > ms + eps || direction > 0 && t < ms - eps);
        if (display.At(ms) == RulerId.Beat && IsFrozen(ms, rulers))
        {
            Func<double, double> round = direction switch { < 0 => Math.Floor, > 0 => Math.Ceiling, _ => Math.Round };
            double r = round(ms);
            // 冻结结束的那一刻 (不一定是整毫秒) 比取整更近时落在它上面
            foreach (var end in FreezeEnds(ms, display, 1))
                if (Math.Abs(end - ms) < Math.Abs(r - ms) && Allowed(end)) r = end;
            return TimeRef.Ms(r);
        }
        TimeRef? best = null;
        double bestDist = double.PositiveInfinity;
        foreach (var t in display.TicksAround(ms, UnitsPerBeat))
        {
            if (!Allowed(t.Ms)) continue;
            double d = Math.Abs(t.Ms - ms);
            if (d < bestDist - 1e-9)
            {
                bestDist = d;
                best = OnTick(t.Time);
            }
        }
        // 冻结结束的那一刻也是母尺上的一个刻度
        foreach (var end in FreezeEnds(ms, display, bestDist))
        {
            if (!Allowed(end)) continue;
            if (Math.Abs(end - ms) < bestDist - 1e-9)
            {
                bestDist = Math.Abs(end - ms);
                best = TimeRef.Ms(end);
            }
        }
        return best ?? Free(ms, rulers);
    }

    /// <summary><see cref="Place"/> 的毫秒值 (游标用): <paramref name="free"/> (自由游标) 时取整毫秒。</summary>
    public static double PlaceMs(double ms, DisplayRulerMap display, bool free = false)
    {
        if (!double.IsFinite(ms)) return ms;
        if (free) return Math.Round(ms);
        double q = display.Rulers.ToMs(Place(ms, display));
        return double.IsFinite(q) ? q : Math.Round(ms);
    }

    // ================= 吸附的网格候选 =================

    /// <summary>显示尺是 <paramref name="id"/> 的段能不能吸附 (母尺要可见且启用吸附, 派生尺子要启用吸附)。</summary>
    public static bool IsSnapRuler(RulerId id, RulerGraph rulers) =>
        rulers.Find(id) is { SnapEnabled: true } r && (id != RulerId.Beat || r.Visible);

    /// <summary>
    /// <paramref name="ms"/> 附近能吸附上去的网格位置 (不含调用方另给的目标和游标): 显示尺前后最近的刻度 (母尺是每拍 <paramref name="beatDivision"/> 份;
    /// 不吸附的尺子的段跳过), 冻结中的 T0 整毫秒 (母尺的段里, T0 启用吸附时), 离得不超过 <paramref name="maxDist"/> 毫秒的冻结结束点 (母尺能吸附时)。
    /// 按这个顺序给出; 选哪一个 (距离阈值、一样近时谁优先) 由调用方决定。
    /// </summary>
    public static IEnumerable<PlacementTick> SnapCandidates(double ms, DisplayRulerMap display, int beatDivision, double maxDist)
    {
        var rulers = display.Rulers;
        foreach (var t in display.TicksAround(ms, Math.Max(1, beatDivision), id => IsSnapRuler(id, rulers)))
            yield return new PlacementTick(OnTick(t.Time), t.Ms);
        if (display.At(ms) == RulerId.Beat && rulers.Find(RulerId.Time) is { SnapEnabled: true } && IsFrozen(ms, rulers))
            yield return new PlacementTick(TimeRef.Ms(Math.Round(ms)), Math.Round(ms));
        if (IsSnapRuler(RulerId.Beat, rulers))
            foreach (var end in FreezeEnds(ms, display, maxDist))
                yield return new PlacementTick(TimeRef.Ms(end), end);
    }

    /// <summary>
    /// 从 <paramref name="ms"/> 起移动 <paramref name="steps"/> 个显示尺的刻度 (母尺是每拍 <paramref name="beatDivision"/> 份) 后的毫秒:
    /// 不在刻度上时第一步先落到前/后一个刻度上。往那边没有刻度时停在最后到达的刻度上。
    /// </summary>
    public static double Step(double ms, int steps, DisplayRulerMap display, int beatDivision)
    {
        int div = Math.Max(1, beatDivision), dir = Math.Sign(steps);
        for (int i = 0; i < Math.Abs(steps); i++)
        {
            const double eps = 1e-3;
            double next = double.NaN;
            foreach (var t in display.TicksAround(ms + dir * eps, div))
                if (dir > 0 ? t.Ms > ms + eps && !(t.Ms >= next) : t.Ms < ms - eps && !(t.Ms <= next)) next = t.Ms;
            if (!double.IsFinite(next)) break;
            ms = next;
        }
        return ms;
    }

    // ================= 平移 =================

    /// <summary>
    /// 把一组时间整体平移: 拖动的那个 (anchor) 从 <paramref name="anchorFrom"/> 移到 <paramref name="anchorTo"/>,
    /// 其余的按各自的尺子做等量平移, 尽量保持"在刻度上"的语义 (避免 4.2500000001 这种浮点尾巴):
    /// <list type="bullet">
    /// <item>和 anchor 在同一把尺子上: 按这把尺子的局部坐标差。</item>
    /// <item>存成拍 (B0): 按拍差 (变速前后仍落在同样的拍上)。</item>
    /// <item>存成毫秒 (T0): 按毫秒差。</item>
    /// <item>别的尺子: 仍留在自己的尺子上; 按拍等分的尺子按拍差平移 (变速前后仍在刻度上), 按毫秒等分的和自由尺按毫秒差。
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

        bool byBeat = rulers.Find(original.Ruler) is { Domain: RulerDomain.Beat, IsFree: false }
                      && anchorFrom.Ruler != RulerId.Time && anchorTo.Ruler != RulerId.Time;
        double ms = byBeat ? rulers.ToMs(TimeRef.Beat(rulers.ToBeat(original) + beatDelta)) : rulers.ToMs(original) + msDelta;
        double local = rulers.ToLocal(original.Ruler, ms);
        return double.IsFinite(local) ? original with { Local = Normalize(local) } : Free(ms, rulers);
    }

    /// <summary>去掉浮点尾巴: 离某个小分母 (不超过 128) 分数极近时取那个分数。</summary>
    public static double Normalize(double v)
    {
        double whole = Math.Floor(v);
        return TryRational(v - whole, 128, out int n, out int d) ? whole + (double)n / d : v;
    }

    /// <summary>找分母不超过 <paramref name="maxDen"/> 的分数逼近 (误差 1e-6 内)。</summary>
    public static bool TryRational(double x, int maxDen, out int num, out int den)
    {
        for (den = 1; den <= maxDen; den++)
        {
            double n = Math.Round(x * den);
            if (Math.Abs(n / den - x) < 1e-6)
            {
                num = (int)n;
                return true;
            }
        }
        num = 0;
        return false;
    }

    /// <summary>刻度的写法: B0 上的拍去掉浮点尾巴, 别的尺子原样。</summary>
    private static TimeRef OnTick(TimeRef t) => t.Ruler == RulerId.Beat ? TimeRef.Beat(Normalize(t.Local)) : t;

    // ================= 具体的东西 =================

    /// <summary>Hold 的最短长度是一个吸附细分: 打击时刻 <paramref name="hit"/> 之后第 1/<paramref name="beatDivision"/> 拍 (B0)。</summary>
    public static TimeRef MinimumHoldEnd(TimeRef hit, RulerGraph rulers, int beatDivision) =>
        TimeRef.Beat(Normalize(rulers.ToBeat(hit) + 1.0 / Math.Max(1, beatDivision)));

    /// <summary>Hold 尾: 不晚于打击时刻时改为最短长度 (<see cref="MinimumHoldEnd"/>)。</summary>
    public static TimeRef ClampHoldEnd(TimeRef hit, TimeRef end, RulerGraph rulers, int beatDivision) =>
        rulers.ToMs(end) <= rulers.ToMs(hit) ? MinimumHoldEnd(hit, rulers, beatDivision) : end;

    /// <summary>
    /// 移动 BPM 关键帧 (<paramref name="moving"/>, 都在 <paramref name="tempo"/> 里) 到 <paramref name="targets"/> (一一对应, 就地修改) 时,
    /// 要放在 B0 上一个按新的 BPM 到不了的拍 (在 BPM 为 0 的无限冻结之后: 冻结里拍子不走) 的, 改放在 T0 上
    /// 它在 <paramref name="rulers"/> (算出目标用的那一份) 上的毫秒 (取整; 到不了时用 <paramref name="fallbackMs"/> 里它原来的毫秒),
    /// 不会拖丢 (毫秒尺上的关键帧总能到达, 而且会结束冻结)。从最早的一个改起, 每改一个重新检查 (它结束了冻结, 后面的也许就到得了)。
    /// </summary>
    public static void KeepTempoKeyframesReachable(TempoMap tempo, IReadOnlyList<TempoKeyframe> moving, TimeRef[] targets,
        IReadOnlyList<double> fallbackMs, RulerGraph rulers)
    {
        if (moving.Count == 0) return;
        var trial = tempo.Snapshot();
        for (int round = 0; round < moving.Count; round++)
        {
            var list = tempo.Keyframes.ToList();
            for (int i = 0; i < moving.Count; i++)
            {
                int at = list.FindIndex(k => ReferenceEquals(k, moving[i]));
                if (at >= 0) list[at] = moving[i] with { Time = targets[i] };
            }
            trial.SetKeyframes(list);
            int lost = -1;
            double lostMs = double.PositiveInfinity;
            for (int i = 0; i < moving.Count; i++)
            {
                var t = targets[i];
                if (t.Ruler != RulerId.Beat || double.IsFinite(trial.BeatToMs(t.Local))) continue;
                double ms = rulers.ToMs(t);
                if (lost < 0 || ms < lostMs) { lost = i; lostMs = ms; }
            }
            if (lost < 0) return;
            if (!double.IsFinite(lostMs)) lostMs = fallbackMs[lost];
            if (!double.IsFinite(lostMs)) return;
            targets[lost] = TimeRef.Ms(Math.Round(lostMs));
        }
    }
}
