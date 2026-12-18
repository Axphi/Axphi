namespace Axphi.Core.Timing;

/// <summary>"变成 N 连音" 的等分方式。</summary>
public enum TupletMode
{
    /// <summary>每拍 (拍号的分母音符) N 等分, 例如 4/4 每拍 3 等分 = 八分音符三连音。</summary>
    PerPulse,

    /// <summary>每小节 N 等分。</summary>
    PerBar,
}

/// <summary>
/// 正在创建的尺子: 两个把手的位置 (<see cref="Start"/> 在左, <see cref="End"/> 在右) 和等分数 <see cref="Divisions"/>;
/// <see cref="Free"/>: 建成自由尺 (<see cref="RulerKind.Free"/>, 不看等分数)。
/// </summary>
public sealed record RulerDraft(TimeRef Start, TimeRef End, int Divisions, bool Free = false);

/// <summary>
/// 尺子的颜色序号 (0 ~ <see cref="Count"/>-1; 母尺是 -1): 按标识 R1, R2, ... 的编号轮流, 删掉别的尺子时不会变色;
/// 别的标识按字符算一个固定的序号。界面里有同样多的颜色。
/// </summary>
public static class RulerColors
{
    /// <summary>派生尺子颜色的个数。</summary>
    public const int Count = 8;

    public static int IndexOf(RulerId id)
    {
        if (id.IsRoot) return -1;
        if (RulerGraph.IdNumber(id) is { } k) return (k - 1) % Count;
        int h = 0;
        foreach (char c in id.Value) h = (h * 31 + c) & 0x7FFFFFFF;
        return h % Count;
    }
}

/// <summary>
/// 编辑尺子的纯计算 (不修改谱面, 由调用方放进撤销栈): "变成 N 连音" 生成的尺子、改等分数、
/// 创建尺子的默认范围和检查、在尺子道里拖动尺子 (整体移动落点、拖一端) 时能落的刻度和结果。拍号用 <see cref="MeterMap"/>, 尺子端点按 <see cref="RulerGraph"/> 换算。
/// </summary>
public static class RulerEdits
{
    /// <summary>新尺子等分数的范围。</summary>
    public const int MinDivisions = 1, MaxDivisions = 256;

    // ================= N 连音 =================

    /// <summary>
    /// 把第 [<paramref name="firstBar"/>, <paramref name="endBar"/>) 小节变成 N 连音要生成的派生尺子: 按拍号, 拍号相同的连续完整小节一把,
    /// 每拍 (分母音符) 或每小节 <paramref name="n"/> 等分, 格数按拍号算好。已有完全相同的尺子时不重复生成。
    /// 被截短的小节 (下一个拍号点落在小节中间) 单独一把: 每小节 N 等分时把这个短小节 N 等分;
    /// 每拍 N 等分时只覆盖其中完整的拍 (例如 4/4 截短成 2.5 拍时覆盖前 2 拍, 剩下半拍仍用母尺), 不到一拍时不生成。
    /// </summary>
    public static IReadOnlyList<Ruler> BuildTuplets(RulerGraph rulers, MeterMap meters, long firstBar, long endBar, TupletMode mode, int n)
    {
        var list = new List<Ruler>();
        if (n < 2 || n > 64 || firstBar < 0 || endBar <= firstBar || endBar - firstBar > 10_000) return list;
        for (long i = firstBar; i < endBar;)
        {
            var bar = meters.Bar(i);
            long j = i + 1;
            // 拍号相同的连续完整小节一把; 被截短的小节单独一把 (它的格子和完整小节的不一样宽)
            if (!bar.IsTruncated)
                while (j < endBar && meters.Bar(j) is { IsTruncated: false } next && next.Signature == bar.Signature) j++;
            int bars = (int)(j - i);
            int beats = mode == TupletMode.PerPulse ? bars * bar.Signature.Numerator : bars;
            double endBeat = meters.Bar(j).Start;
            if (bar.IsTruncated && mode == TupletMode.PerPulse)
            {
                // 每拍 N 等分: 只覆盖完整的拍
                beats = WholePulses(bar);
                endBeat = bar.Start + beats * bar.Signature.PulseBeats;
            }
            if (beats < 1)
            {
                i = j;
                continue;
            }
            var start = TimeRef.Beat(bar.Start);
            var end = TimeRef.Beat(endBeat);
            bool exists = rulers.Rulers.Any(r => !r.IsRoot && r.Domain == RulerDomain.Beat && r.Start == start && r.End == end
                                                 && r.Segments == n * beats);
            if (!exists)
            {
                list.Add(new Ruler
                {
                    Id = rulers.NextFreeId(list.Count),
                    Name = $"{RulerNames.Tuplet(mode, n)} {RulerNames.BarRange(i, j)}",
                    Domain = RulerDomain.Beat,
                    Start = start,
                    End = end,
                    DivisionsPerBeat = n,
                    Beats = beats,
                });
            }
            i = j;
        }
        return list;
    }

    /// <summary>"变成 N 连音" 一共多少格。</summary>
    public static long TupletSegments(MeterMap meters, long firstBar, long endBar, TupletMode mode, int n)
    {
        long total = 0;
        for (long i = Math.Max(0, firstBar); i < endBar && i - firstBar < 10_000; i++)
            total += mode == TupletMode.PerPulse ? (long)WholePulses(meters.Bar(i)) * n : n;
        return total;
    }

    /// <summary>小节里完整的拍号拍 (分母音符) 有几个: 完整小节是分子; 被截短的小节不足一拍的部分不算。</summary>
    public static int WholePulses(MeterBar bar) =>
        bar.IsTruncated ? (int)Math.Floor(bar.Pulses + 1e-6) : bar.Signature.Numerator;

    /// <summary>包含第 <paramref name="beat"/> 拍的派生尺子 (拍域)。</summary>
    public static IEnumerable<Ruler> DerivedAt(RulerGraph rulers, double beat) =>
        rulers.Rulers.Where(r => !r.IsRoot && r.Domain == RulerDomain.Beat
                                 && Math.Min(rulers.ToBeat(r.Start), rulers.ToBeat(r.End)) <= beat + 1e-9
                                 && Math.Max(rulers.ToBeat(r.Start), rulers.ToBeat(r.End)) >= beat - 1e-9);

    // ================= 等分数 =================

    /// <summary>
    /// 把尺子改成每份 <paramref name="divisions"/> 等分后的新定义 (格数 = 等分数 × 拍数 / 小节数不变的那部分), 名称跟着改。
    /// 等分数超出 <see cref="TempoCurve.MinSteps"/> ~ <see cref="TempoCurve.MaxSteps"/>、没有变化或是自由尺 (没有等分数) 时返回 null。
    /// </summary>
    public static Ruler? WithDivisions(RulerGraph rulers, MeterMap meters, Ruler current, int divisions)
    {
        if (current.IsFree || divisions < TempoCurve.MinSteps || divisions > TempoCurve.MaxSteps || current.DivisionsPerBeat == divisions) return null;
        var changed = current with { DivisionsPerBeat = divisions };
        return changed with { Name = RulerNames.NameFor(rulers, meters, changed) };
    }

    // ================= 创建 =================

    /// <summary>不能在这里创建尺子时的提示。</summary>
    public const string CannotCreateHere = "此处不允许创建尺子";

    /// <summary>显示尺是自由尺时不能在这里创建尺子 (自由尺是 DAG 的终点)。</summary>
    public const string CannotCreateOnFree = "自由尺上不能创建尺子";

    /// <summary>
    /// 在 <paramref name="ms"/> 处创建尺子的默认范围: 显示尺 (<paramref name="displayRuler"/>) 是母尺时是这里所在的小节
    /// (被截短的小节就是这个短小节), 默认每拍 3 等分 (三连音); 是派生尺子时是那把尺子的范围, 默认把它的每一格再分成两份。
    /// 不能创建时 <see cref="RulerDraft"/> 为 null: 要提示用户时带上原因 (BPM 为 0 的冻结里、范围为空、显示尺是自由尺), 否则原因也为 null。
    /// </summary>
    public static (RulerDraft? Draft, string? Problem) DefaultDraft(RulerGraph rulers, MeterMap meters, RulerId displayRuler, double ms)
    {
        TimeRef start, end;
        int n;
        if (displayRuler == RulerId.Beat)
        {
            double beat = TimePlacement.BeatAt(ms, rulers);
            if (!double.IsFinite(beat)) return (null, CannotCreateHere); // BPM 为 0 的冻结里
            var bar = meters.BarAt(beat);
            start = TimeRef.Beat(TimePlacement.Normalize(bar.Start));
            end = TimeRef.Beat(TimePlacement.Normalize(bar.End));
            // 默认每拍 3 等分 (三连音): 4/4 一小节 12 等分; 被截短的小节按它的拍数
            n = Math.Max(2, (int)Math.Round((bar.IsTruncated ? bar.Pulses : bar.Signature.Numerator) * 3));
        }
        else if (rulers.Find(displayRuler) is { } r)
        {
            if (r.IsFree) return (null, CannotCreateOnFree);
            start = new TimeRef(r.Id, 0);
            end = new TimeRef(r.Id, r.Segments);
            if (rulers.ToMs(end) < rulers.ToMs(start)) (start, end) = (end, start);
            // 默认把那把尺子的每一格再分成两份
            n = r.Segments * 2;
        }
        else return (null, null);
        if (!(rulers.ToMs(end) - rulers.ToMs(start) > 1e-6)) return (null, CannotCreateHere);
        return (new RulerDraft(start, end, Math.Clamp(n, MinDivisions, MaxDivisions)), null);
    }

    /// <summary>
    /// 按创建中的尺子 <paramref name="draft"/> 定义要加进 <paramref name="target"/> 的新尺子 (下一个空闲标识, 名称按等分方式和范围;
    /// <see cref="RulerDraft.Free"/> 时是自由尺;
    /// 名称和重复检查里的时间按 <paramref name="times"/> 换算, 平时就是 <paramref name="target"/>)。
    /// 返回新尺子, 或者不能加的原因 (定义不合法, 或者已经有一把范围和格数都相同的)。
    /// </summary>
    public static (Ruler? Ruler, string? Problem) Create(RulerGraph target, RulerGraph times, MeterMap meters, RulerDraft draft)
    {
        var ruler = new Ruler
        {
            Id = target.NextFreeId(),
            Domain = RulerDomain.Beat,
            Kind = draft.Free ? RulerKind.Free : RulerKind.Divided,
            Start = draft.Start,
            End = draft.End,
            DivisionsPerBeat = draft.Free ? 1 : draft.Divisions,
            Beats = 1,
        };
        ruler = ruler with { Name = RulerNames.NameFor(times, meters, ruler) };
        if (target.Validate(ruler) is { } error) return (null, error);
        double a = times.ToMs(draft.Start), b = times.ToMs(draft.End);
        if (target.Rulers.Any(r => !r.IsRoot && r.IsFree == draft.Free && (draft.Free || r.Segments == draft.Divisions)
                                   && Math.Abs(times.ToMs(r.Start) - a) < 1e-6 && Math.Abs(times.ToMs(r.End) - b) < 1e-6))
            return (null, "这里已经有一把同样的尺子");
        return (ruler, null);
    }

    // ================= 拖动 (尺子道) =================

    /// <summary>尺子道里能拖动 (整体移动落点、拖一端) 的尺子: 除母尺以外都能 (连音尺、Ctrl+R 建在别的尺子上的、自由尺)。</summary>
    public static bool CanMove(Ruler r) => !r.IsRoot;

    /// <summary>
    /// 尺子 <paramref name="moving"/> 的端点能不能落在尺子 <paramref name="target"/> 的刻度上: 不能是它自己、挂在它上面的 (会成环)、
    /// 自由尺 (DAG 的终点), 也不能是毫秒根 T0 (只在 BPM 为 0 的冻结里用到)。
    /// </summary>
    public static bool CanAttach(RulerGraph rulers, RulerId moving, RulerId target) =>
        target != RulerId.Time && target != moving && rulers.Find(target) is { IsFree: false } && !rulers.DependsOn(target, moving);

    /// <summary>
    /// 拖动尺子 <paramref name="moving"/> 的端点时能落的刻度: 显示尺 (看用户指定的 <paramref name="chosen"/>), 但当作它自己、挂在它上面的尺子
    /// 和自由尺都不存在 (见 <see cref="CanAttach"/>; 那些地方用盖在下面的尺子, 最后是母尺)。拖动期间不变 (变的只有被排除的那些)。
    /// </summary>
    public static DisplayRulerMap LandingTargets(RulerGraph rulers, RulerId moving, IReadOnlyCollection<RulerId>? chosen = null) =>
        DisplayRulerMap.Build(rulers, chosen, r => CanAttach(rulers, moving, r.Id));

    /// <summary>
    /// 离 <paramref name="ms"/> 最近的能落的刻度 (<paramref name="targets"/> 见 <see cref="LandingTargets"/>; 母尺的段里每拍 <paramref name="beatDivision"/> 份)。
    /// BPM 为 0 的冻结里的不算。没有时返回 null。
    /// </summary>
    public static TimeRef? Landing(DisplayRulerMap targets, double ms, int beatDivision)
    {
        if (!double.IsFinite(ms)) return null;
        TimeRef? best = null;
        double bestDist = double.PositiveInfinity;
        foreach (var t in targets.TicksAround(ms, Math.Max(1, beatDivision)))
        {
            if (t.Time.Ruler == RulerId.Time || TimePlacement.IsFrozen(t.Ms, targets.Rulers)) continue;
            double d = Math.Abs(t.Ms - ms);
            if (d < bestDist - 1e-9)
            {
                bestDist = d;
                best = t.Time.Ruler == RulerId.Beat ? TimeRef.Beat(TimePlacement.Normalize(t.Time.Local)) : t.Time;
            }
        }
        return best;
    }

    /// <summary>
    /// 把尺子的端点换成 <paramref name="changed"/> 的有什么问题 (没有问题返回 null): 换了的端点要落在能挂的尺子上 (<see cref="CanAttach"/>)、
    /// 不在 BPM 为 0 的冻结里; 它自己和挂在它上面的尺子 (跟着移动) 都要起点在终点之前、长度不为 0 (按拍等分的拍数也不为 0)。
    /// </summary>
    public static string? MoveProblem(RulerGraph rulers, Ruler changed)
    {
        if (rulers.Find(changed.Id) is not { IsRoot: false } original) return "母尺不能移动";
        foreach (var (now, before) in new[] { (changed.Start, original.Start), (changed.End, original.End) })
        {
            if (now == before) continue;
            if (now.Ruler == RulerId.Time) return "端点不能落在 BPM 为 0 的冻结里";
            if (!CanAttach(rulers, changed.Id, now.Ruler)) return $"端点不能落在尺子 {now.Ruler} 上 (它自己、挂在它上面的尺子或自由尺)";
        }
        if (rulers.Validate(changed) is { } error) return error;
        var trial = rulers.Snapshot();
        trial.Replace(changed);
        foreach (var id in rulers.GetDependents(changed.Id).Prepend(changed.Id))
        {
            var r = trial.Find(id)!;
            double a = trial.ToMs(r.Start), b = trial.ToMs(r.End);
            bool self = id == changed.Id;
            if (!(b - a > 1e-6)) return self ? "起点要在终点之前, 长度不能为 0" : $"挂在它上面的尺子 {id} 会变成反的或长度为 0";
            if (r.Domain == RulerDomain.Beat && !r.IsFree && !(trial.ToBeat(r.End) - trial.ToBeat(r.Start) > 1e-9))
                return self ? "不能落进 BPM 为 0 的冻结里 (拍数为 0)" : $"挂在它上面的尺子 {id} 会落进 BPM 为 0 的冻结里";
            if (self && (TimePlacement.IsFrozen(a, trial) || TimePlacement.IsFrozen(b, trial))) return "端点不能落在 BPM 为 0 的冻结里";
        }
        return null;
    }

    /// <summary>
    /// 拖尺子的一端 (<paramref name="start"/>: 起点) 到 <paramref name="ms"/> 附近: 落到最近的能落的刻度 (<see cref="Landing"/>), 等分数不变 (刻度跟着拉伸)。
    /// 落点和原来同一时刻时保持原来的写法。结果不合法 (<see cref="MoveProblem"/>) 或没有刻度时返回 null。
    /// </summary>
    public static Ruler? EndpointMoved(RulerGraph rulers, DisplayRulerMap targets, Ruler original, bool start, double ms, int beatDivision)
    {
        if (!CanMove(original) || Landing(targets, ms, beatDivision) is not { } to) return null;
        to = KeepIfSame(rulers, start ? original.Start : original.End, to);
        var changed = start ? original with { Start = to } : original with { End = to };
        return changed == original || MoveProblem(rulers, changed) is null ? changed : null;
    }

    /// <summary>
    /// 整体移动尺子的落点 <paramref name="deltaMs"/> 毫秒: 起点落到 (原来的起点 + 移动量) 附近最近的能落的刻度上,
    /// 终点再按起点实际移动的量落到它附近最近的刻度上 (两端在同一种刻度上时长度不变), 等分数不变。
    /// 挂在它刻度上的东西 (尺子、note、关键帧) 引用的是刻度, 跟着移动。落点和原来同一时刻时保持原来的写法。
    /// 结果不合法 (<see cref="MoveProblem"/>) 或没有刻度时返回 null。
    /// </summary>
    public static Ruler? Shifted(RulerGraph rulers, DisplayRulerMap targets, Ruler original, double deltaMs, int beatDivision)
    {
        if (!CanMove(original)) return null;
        double s = rulers.ToMs(original.Start), e = rulers.ToMs(original.End);
        if (Landing(targets, s + deltaMs, beatDivision) is not { } ns) return null;
        ns = KeepIfSame(rulers, original.Start, ns);
        double moved = rulers.ToMs(ns) - s;
        if (Landing(targets, e + moved, beatDivision) is not { } ne) return null;
        ne = KeepIfSame(rulers, original.End, ne);
        var changed = original with { Start = ns, End = ne };
        return changed == original || MoveProblem(rulers, changed) is null ? changed : null;
    }

    private static TimeRef KeepIfSame(RulerGraph rulers, TimeRef old, TimeRef to) =>
        Math.Abs(rulers.ToMs(to) - rulers.ToMs(old)) < 1e-6 ? old : to;

    /// <summary>
    /// 把尺子从 <paramref name="original"/> 移成 <paramref name="changed"/> 要换的定义 (第一项是它自己): 名字是按范围自动取的
    /// (和 <see cref="RulerNames.NameFor"/> 一样或为空) 就按新的范围重新取; 挂在它上面的尺子跟着移动, 自动取的名字也跟着改。
    /// </summary>
    public static IReadOnlyList<(Ruler Old, Ruler New)> MoveChanges(RulerGraph rulers, MeterMap meters, Ruler original, Ruler changed)
    {
        bool Auto(RulerGraph g, Ruler r) => string.IsNullOrEmpty(r.Name) || r.Name == RulerNames.NameFor(g, meters, r);
        var trial = rulers.Snapshot();
        trial.Replace(changed);
        var self = Auto(rulers, original) ? changed with { Name = RulerNames.NameFor(trial, meters, changed) } : changed;
        var list = new List<(Ruler, Ruler)> { (original, self) };
        foreach (var id in rulers.GetDependents(original.Id))
        {
            var d = rulers.Find(id)!;
            if (!Auto(rulers, d)) continue;
            string name = RulerNames.NameFor(trial, meters, d);
            if (name != d.Name) list.Add((d, d with { Name = name }));
        }
        return list;
    }
}
