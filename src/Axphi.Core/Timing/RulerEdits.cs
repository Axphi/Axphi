namespace Axphi.Core.Timing;

/// <summary>"变成 N 连音" 的等分方式。</summary>
public enum TupletMode
{
    /// <summary>每拍 (拍号的分母音符) N 等分, 例如 4/4 每拍 3 等分 = 八分音符三连音。</summary>
    PerPulse,

    /// <summary>每小节 N 等分。</summary>
    PerBar,
}

/// <summary>正在创建的尺子: 两个把手的位置 (<see cref="Start"/> 在左, <see cref="End"/> 在右) 和等分数 <see cref="Divisions"/>。</summary>
public sealed record RulerDraft(TimeRef Start, TimeRef End, int Divisions);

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
/// 编辑尺子的纯计算 (不修改谱面, 由调用方放进撤销栈): "变成 N 连音" 生成的尺子、拖两端改范围、改等分数、
/// 创建尺子的默认范围和检查。拍号用 <see cref="MeterMap"/>, 尺子端点按 <see cref="RulerGraph"/> 换算。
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

    // ================= 改范围、等分数 =================

    /// <summary>能拖两端改范围: 拍域, 起止都直接在拍子 (B0) 上 (连音尺都是)。</summary>
    public static bool CanResize(Ruler r) =>
        !r.IsRoot && r.Domain == RulerDomain.Beat && r.Start.Ruler == RulerId.Beat && r.End.Ruler == RulerId.Beat;

    /// <summary>
    /// 把尺子的起点 (<paramref name="start"/>) 或终点拖到第 <paramref name="beat"/> 拍附近后的新定义: 吸附到离它最近的小节线,
    /// 但只取能让刻度保持原来间距的小节线 (新的格数要是整数; 同一个拍号下每条小节线都可以), 也可以回到原来的位置。
    /// 起点要在终点之前、不早于第 0 拍。没有合适的位置时返回 null。名称按新的范围重新取。
    /// </summary>
    public static Ruler? Resized(RulerGraph rulers, MeterMap meters, Ruler ruler, bool start, double beat)
    {
        if (!CanResize(ruler) || !double.IsFinite(beat)) return null;
        double sb = ruler.Start.Local, eb = ruler.End.Local;
        double span = eb - sb;
        if (!(span > 0)) return null;
        double fixedBeat = start ? eb : sb;

        var candidates = new List<double> { start ? sb : eb };
        long k0 = meters.BarAt(Math.Max(0, beat)).Index;
        for (long k = Math.Max(0, k0 - 64); k <= k0 + 64; k++) candidates.Add(meters.Bar(k).Start);
        foreach (double c in candidates.Distinct().OrderBy(c => Math.Abs(c - beat)))
        {
            if (c < 0) continue;
            if (c == (start ? sb : eb)) return ruler; // 回到原来的位置
            double newSpan = start ? fixedBeat - c : c - fixedBeat;
            if (newSpan <= 1e-9) continue;
            double beats = ruler.Beats * newSpan / span;
            double rounded = Math.Round(beats);
            if (rounded < 1 || Math.Abs(beats - rounded) > 1e-6) continue;
            var changed = ruler with
            {
                Start = start ? TimeRef.Beat(c) : ruler.Start,
                End = start ? ruler.End : TimeRef.Beat(c),
                Beats = (int)rounded,
            };
            return changed with { Name = RulerNames.NameFor(rulers, meters, changed) };
        }
        return null;
    }

    /// <summary>
    /// 把尺子改成每份 <paramref name="divisions"/> 等分后的新定义 (格数 = 等分数 × 拍数 / 小节数不变的那部分), 名称跟着改。
    /// 等分数超出 <see cref="TempoCurve.MinSteps"/> ~ <see cref="TempoCurve.MaxSteps"/> 或没有变化时返回 null。
    /// </summary>
    public static Ruler? WithDivisions(RulerGraph rulers, MeterMap meters, Ruler current, int divisions)
    {
        if (divisions < TempoCurve.MinSteps || divisions > TempoCurve.MaxSteps || current.DivisionsPerBeat == divisions) return null;
        var changed = current with { DivisionsPerBeat = divisions };
        return changed with { Name = RulerNames.NameFor(rulers, meters, changed) };
    }

    // ================= 创建 =================

    /// <summary>不能在这里创建尺子时的提示。</summary>
    public const string CannotCreateHere = "此处不允许创建尺子";

    /// <summary>
    /// 在 <paramref name="ms"/> 处创建尺子的默认范围: 显示尺 (<paramref name="displayRuler"/>) 是母尺时是这里所在的小节
    /// (被截短的小节就是这个短小节), 默认每拍 3 等分 (三连音); 是派生尺子时是那把尺子的范围, 默认把它的每一格再分成两份。
    /// 不能创建时 <see cref="RulerDraft"/> 为 null: 要提示用户时带上原因 (BPM 为 0 的冻结里、范围为空), 否则原因也为 null。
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
    /// 名称和重复检查里的时间按 <paramref name="times"/> 换算, 平时就是 <paramref name="target"/>)。
    /// 返回新尺子, 或者不能加的原因 (定义不合法, 或者已经有一把范围和格数都相同的)。
    /// </summary>
    public static (Ruler? Ruler, string? Problem) Create(RulerGraph target, RulerGraph times, MeterMap meters, RulerDraft draft)
    {
        var ruler = new Ruler
        {
            Id = target.NextFreeId(),
            Domain = RulerDomain.Beat,
            Start = draft.Start,
            End = draft.End,
            DivisionsPerBeat = draft.Divisions,
            Beats = 1,
        };
        ruler = ruler with { Name = RulerNames.NameFor(times, meters, ruler) };
        if (target.Validate(ruler) is { } error) return (null, error);
        double a = times.ToMs(draft.Start), b = times.ToMs(draft.End);
        if (target.Rulers.Any(r => !r.IsRoot && r.Segments == draft.Divisions
                                   && Math.Abs(times.ToMs(r.Start) - a) < 1e-6 && Math.Abs(times.ToMs(r.End) - b) < 1e-6))
            return (null, "这里已经有一把同样的尺子");
        return (ruler, null);
    }
}
