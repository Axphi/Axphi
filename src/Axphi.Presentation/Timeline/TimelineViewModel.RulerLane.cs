using Axphi.Core.Editing;
using Axphi.Core.Timing;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.Timeline;

/// <summary>尺子道上一根横条命中的部位。</summary>
public enum RulerBarZone
{
    Body,
    StartEdge,
    EndEdge,
}

/// <summary>尺子道上命中的横条。</summary>
public readonly record struct RulerBarHit(Ruler Ruler, RulerBarZone Zone);

/// <summary>
/// 尺子道上的一根横条 (绘制用): 第 <see cref="Row"/> 排, 横向 [<see cref="X0"/>, <see cref="X1"/>] (视图 x),
/// <see cref="Label"/> 是条上写的字 (放得下才写)。<see cref="IsPreview"/>: 正在拖动端点, 画的是松开后的样子。
/// </summary>
public sealed record RulerLaneBar(Ruler Ruler, int Row, double X0, double X1, string Label, bool CanResize, bool IsPreview);

/// <summary>
/// 尺子道: 时间尺下面一条可以收起的窄道, 把每把派生尺子 (连音尺等) 画成一根橙色横条,
/// 重叠的往下一排落 (见 <see cref="RulerLanePacking"/>)。悬停显示范围和等分方式; 右键改等分数、删除; 拖两端改范围 (吸附到小节线)。
/// 修改都是一步撤销, 用到这把尺子的 note、关键帧保持原位 (见 <see cref="EditRulerCommand"/>)。
/// 展开 / 收起存在工程的编辑器元数据里 (<see cref="Core.Model.ProjectMetadata.RulerLaneExpanded"/>), 不进撤销栈。
/// </summary>
public sealed partial class TimelineViewModel
{
    /// <summary>尺子道里横条的高度 (像素)。</summary>
    public const double RulerLaneBarHeight = 12;

    /// <summary>尺子道里相邻两排的间距 (像素)。</summary>
    public const double RulerLaneRowPitch = 14;

    /// <summary>尺子道上下留白 (像素)。</summary>
    public const double RulerLanePadding = 3;

    /// <summary>收起时尺子道的高度 (像素): 所有横条压扁画在一排里。</summary>
    public const double RulerLaneCollapsedHeight = 12;

    /// <summary>横条两端多少像素内可以拖动改范围。</summary>
    public const double RulerLaneEdgePx = 5;

    /// <summary>右键菜单里列出的常用等分数。</summary>
    private static readonly int[] CommonDivisions = [2, 3, 4, 5, 6, 7, 8, 12, 16, 24, 32];

    private (long Version, int Count, Ruler[] Rulers, int[] Rows, int RowCount)? _laneCache;

    /// <summary>尺子道展开着。</summary>
    public bool RulerLaneExpanded
    {
        get => Session.Metadata.RulerLaneExpanded;
        set
        {
            if (value == RulerLaneExpanded) return;
            Session.Metadata.RulerLaneExpanded = value;
            Session.MarkViewStateDirty();
            OnPropertyChanged();
            Invalidate();
        }
    }

    [RelayCommand]
    private void ToggleRulerLane() => RulerLaneExpanded = !RulerLaneExpanded;

    /// <summary>所有派生尺子 (按添加顺序) 和各自所在的排 (重叠的往下落; 拖动端点期间不重排)。</summary>
    private (Ruler[] Rulers, int[] Rows, int RowCount) LaneLayout()
    {
        long v = Rulers.Version;
        int count = Rulers.Rulers.Count();
        if (_laneCache is { } c && (c.Version == v && c.Count == count || _laneDrag is not null)) return (c.Rulers, c.Rows, c.RowCount);
        var rulers = Rulers.Rulers.Where(r => !r.IsRoot).ToArray();
        var spans = rulers.Select(r => (Rulers.ToMs(r.Start), Rulers.ToMs(r.End))).ToArray();
        var rows = RulerLanePacking.Pack(spans);
        int rowCount = rows.Length == 0 ? 0 : rows.Max() + 1;
        _laneCache = (v, count, rulers, rows, rowCount);
        return (rulers, rows, rowCount);
    }

    /// <summary>派生尺子的把数。</summary>
    public int DerivedRulerCount => LaneLayout().Rulers.Length;

    /// <summary>
    /// 尺子道的高度 (像素): 收起时 <see cref="RulerLaneCollapsedHeight"/>; 展开时按排数, 至少一排
    /// (有 BPM 曲线时最下面多一排, 画生成的等分尺, 见 <see cref="GeneratedRulerBars"/>)。
    /// </summary>
    public double RulerLaneHeight
    {
        get
        {
            if (!RulerLaneExpanded) return RulerLaneCollapsedHeight;
            int rows = LaneLayout().RowCount;
            if (GeneratedRulerRow(rows) >= 0) rows++;
            return 2 * RulerLanePadding + Math.Max(1, rows) * RulerLaneRowPitch - (RulerLaneRowPitch - RulerLaneBarHeight);
        }
    }

    /// <summary>第 <paramref name="row"/> 排横条的顶边 (相对尺子道顶边)。</summary>
    public static double RulerLaneRowTop(int row) => RulerLanePadding + row * RulerLaneRowPitch;

    /// <summary>可见的横条 (拖动端点时被拖的那根画成松开后的样子)。</summary>
    public IReadOnlyList<RulerLaneBar> RulerLaneBars()
    {
        var (rulers, rows, _) = LaneLayout();
        var result = new List<RulerLaneBar>();
        double msL = XToMs(-2), msR = XToMs(ViewportWidth + 2);
        for (int i = 0; i < rulers.Length; i++)
        {
            if (Rulers.Find(rulers[i].Id) is not { } r) continue;
            bool preview = false;
            if (_laneDrag is { } d && d.Original.Id == r.Id)
            {
                r = d.Preview;
                preview = true;
            }
            double s = Rulers.ToMs(r.Start), e = Rulers.ToMs(r.End);
            if (!double.IsFinite(s) || !double.IsFinite(e)) continue;
            if (e < s) (s, e) = (e, s);
            if (e < msL || s > msR) continue;
            result.Add(new RulerLaneBar(r, rows[i], MsToX(s), MsToX(e), RulerBarLabel(r), CanResizeRuler(r), preview));
        }
        return result;
    }

    /// <summary>
    /// 尺子道上 (<paramref name="ly"/> 相对尺子道顶边) 命中的横条: 两端 ±<see cref="RulerLaneEdgePx"/> 像素是端点 (能改范围的尺子才有), 其余是条身。
    /// 收起时不命中。
    /// </summary>
    public RulerBarHit? HitTestRulerLane(double x, double ly)
    {
        if (!RulerLaneExpanded) return null;
        RulerBarHit? best = null;
        double bestDist = double.PositiveInfinity;
        foreach (var bar in RulerLaneBars())
        {
            double top = RulerLaneRowTop(bar.Row);
            if (ly < top - 1 || ly > top + RulerLaneBarHeight + 1) continue;
            if (bar.CanResize)
            {
                double ds = Math.Abs(x - bar.X0), de = Math.Abs(x - bar.X1);
                if (Math.Min(ds, de) <= RulerLaneEdgePx && Math.Min(ds, de) < bestDist)
                {
                    best = new RulerBarHit(bar.Ruler, ds <= de ? RulerBarZone.StartEdge : RulerBarZone.EndEdge);
                    bestDist = Math.Min(ds, de);
                    continue;
                }
            }
            if (x >= bar.X0 && x <= bar.X1 && best is null) best = new RulerBarHit(bar.Ruler, RulerBarZone.Body);
        }
        return best;
    }

    /// <summary>尺子道的悬停提示: 横条上是它的范围和等分方式 (和操作说明); 收起时列出指针处所有的尺子。</summary>
    public string? RulerLaneTooltip(double x, double ly)
    {
        if (_laneDrag is { } d) return DescribeRuler(d.Preview);
        if (!RulerLaneExpanded)
        {
            double ms = XToMs(x);
            var here = LaneLayout().Rulers.Select(r => Rulers.Find(r.Id)).OfType<Ruler>().Where(r => Covers(r, ms)).Select(DescribeRuler).ToList();
            here.AddRange(Chart.Tempo.Ramps.Where(r => ms >= r.StartMs && ms <= r.EndMs).Select(r => DescribeGeneratedRuler(r).Split('\n')[0]));
            return here.Count == 0 ? "尺子道 (收起): 点左边的 ▸ 展开" : string.Join("\n", here) + "\n点左边的 ▸ 展开后可以编辑";
        }
        if (HitTestRulerLane(x, ly) is not { } hit) return HitTestGeneratedRuler(x, ly) is { } g ? DescribeGeneratedRuler(g.Ramp) : null;
        string tip = DescribeRuler(hit.Ruler);
        tip += CanResizeRuler(hit.Ruler)
            ? "\n拖两端改范围 (吸附到小节线); 右键: 改等分数、删除"
            : "\n右键: 改等分数、删除 (这把尺子的端点不在拍子上, 不能拖动改范围)";
        return tip;
    }

    private bool Covers(Ruler r, double ms)
    {
        double a = Rulers.ToMs(r.Start), b = Rulers.ToMs(r.End);
        return ms >= Math.Min(a, b) && ms <= Math.Max(a, b);
    }

    /// <summary>尺子的描述, 例如 "第 41–44 小节, 三连音 (每拍 3 等分), 共 48 格"。</summary>
    public string DescribeRuler(Ruler r) => $"{RulerRangeName(r)}, {RulerDivisionName(r)}, 共 {r.Segments} 格";

    /// <summary>横条上写的字: 等分方式 (短)。</summary>
    private string RulerBarLabel(Ruler r) => RulerDivisionName(r);

    /// <summary>尺子的范围: 起止都在小节线上时是 "第 41–44 小节", 否则 "第 3 小节第 2 拍 – 第 5 小节第 1.5 拍"。</summary>
    public string RulerRangeName(Ruler r) => BeatRangeName(Rulers.ToBeat(r.Start), Rulers.ToBeat(r.End));

    /// <summary>第 <paramref name="sb"/> 拍到第 <paramref name="eb"/> 拍: 都在小节线上时是 "第 41–44 小节", 否则 "第 3 小节第 2 拍 – 第 5 小节第 1.5 拍"。</summary>
    public string BeatRangeName(double sb, double eb)
    {
        if (eb < sb) (sb, eb) = (eb, sb);
        if (!double.IsFinite(sb) || !double.IsFinite(eb)) return "?";
        if (IsBarLine(sb) && IsBarLine(eb) && eb > sb)
            return BarRangeName(Meters.BarAt(sb + 1e-9).Index, Meters.BarAt(eb + 1e-9).Index);
        return $"{BarPositionName(sb)} – {BarPositionName(eb)}";
    }

    private bool IsBarLine(double beat) => Math.Abs(Meters.NearestBarLine(beat) - beat) < 1e-6;

    /// <summary>"第 3 小节第 2 拍" (拍按拍号的分母音符数, 可以是小数)。</summary>
    private string BarPositionName(double beat)
    {
        var bar = Meters.BarAt(beat);
        double pulse = (beat - bar.Start) / bar.Signature.PulseBeats + 1;
        return $"第 {bar.Index + 1} 小节第 {TimeFormat.Number(Math.Round(pulse, 3))} 拍";
    }

    /// <summary>
    /// 等分方式: 按拍号能对上 "每拍 N 等分" (格数 = 拍数 × N) 或 "每小节 N 等分" 时用连音的说法 (同"变成连音"菜单),
    /// 否则是 "整段 N 等分" 或 "N × M 等分"。
    /// </summary>
    public string RulerDivisionName(Ruler r)
    {
        int n = r.DivisionsPerBeat;
        if (r.Domain == RulerDomain.Beat)
        {
            double sb = Rulers.ToBeat(r.Start), eb = Rulers.ToBeat(r.End);
            if (eb < sb) (sb, eb) = (eb, sb);
            if (double.IsFinite(sb) && double.IsFinite(eb) && IsBarLine(sb) && eb - sb < 1e6)
            {
                // 拍数按拍号拍 (分母音符) 数: 被截短的小节只算到它的结尾; 终点在拍线上 (不一定在小节线上) 也算每拍 N 等分
                long bars = 0;
                double pulses = 0;
                foreach (var bar in Meters.Bars(sb + 1e-9, eb - 1e-9))
                {
                    if (bar.Start >= eb - 1e-9) break;
                    bars++;
                    pulses += (Math.Min(bar.End, eb) - bar.Start) / bar.Signature.PulseBeats;
                }
                if (Math.Abs(r.Beats - pulses) < 1e-6) return TupletName(TupletMode.PerPulse, n);
                if (IsBarLine(eb) && r.Beats == bars) return TupletName(TupletMode.PerBar, n);
            }
        }
        return r.Beats == 1 ? $"整段 {n} 等分" : $"{n} × {r.Beats} 等分";
    }

    /// <summary>新定义的尺子名称: 等分方式 + 范围。</summary>
    private string RulerNameFor(Ruler r, Ruler? old = null) => $"{RulerDivisionName(r)} {RulerRangeName(r)}";

    /// <summary>能拖两端改范围: 拍域, 起止都直接在拍子 (B0) 上 (连音尺都是)。</summary>
    public static bool CanResizeRuler(Ruler r) =>
        !r.IsRoot && r.Domain == RulerDomain.Beat && r.Start.Ruler == RulerId.Beat && r.End.Ruler == RulerId.Beat;

    // ================= 修改 =================

    /// <summary>把尺子改成每份 <paramref name="divisions"/> 等分 (格数 = 等分数 × 拍数 / 小节数不变的那部分)。一步撤销; 返回是否改了。</summary>
    public bool SetRulerDivision(Ruler ruler, int divisions)
    {
        if (divisions < TempoCurve.MinSteps || divisions > TempoCurve.MaxSteps || Rulers.Find(ruler.Id) is not { } current) return false;
        if (current.DivisionsPerBeat == divisions) return false;
        var changed = current with { DivisionsPerBeat = divisions };
        changed = changed with { Name = RulerNameFor(changed, current) };
        Session.Execute(new EditRulerCommand(Chart, changed, $"连音尺改为{RulerDivisionName(changed)}"));
        return true;
    }

    /// <summary>尺子道上的右键菜单: 横条上是这把尺子的操作 (改等分数、删除); 空白处同时间尺的右键菜单 (拍号、变成连音)。</summary>
    public IReadOnlyList<TimelineAction> RulerLaneContextActions(double x, double ly)
    {
        if (HitTestRulerLane(x, ly) is not { } hit)
            return HitTestGeneratedRuler(x, ly) is { } g ? BpmRampActions(g.Ramp) : RulerContextActions(x);
        var r = hit.Ruler;
        var list = new List<TimelineAction>
        {
            new(DescribeRuler(r), () => { }, false),
            TimelineAction.Separator,
        };
        var divisions = CommonDivisions.Select(n =>
            new TimelineAction(n.ToString(System.Globalization.CultureInfo.InvariantCulture), () => SetRulerDivision(r, n), true,
                n == r.DivisionsPerBeat)).ToList();
        divisions.Add(TimelineAction.Separator);
        divisions.Add(new("自定义…", () => RequestPrompt(r.DivisionsPerBeat.ToString(System.Globalization.CultureInfo.InvariantCulture),
            $"等分数 ({TempoCurve.MinSteps}~{TempoCurve.MaxSteps})",
            t => { if (int.TryParse(t.Trim(), out int n)) SetRulerDivision(r, n); })));
        list.Add(TimelineAction.Submenu($"等分数 (当前 {r.DivisionsPerBeat})", divisions));
        list.Add(TimelineAction.Separator);
        var blocker = RulerRemovalBlocker(r);
        list.Add(new("删除这把尺子" + (blocker is null ? "" : $" ({blocker})"), () => RemoveRuler(r), blocker is null));
        return list;
    }

    // ================= 拖动端点 =================

    private sealed record LaneDrag(Ruler Original, RulerBarZone Zone, Ruler Preview);

    private LaneDrag? _laneDrag;

    /// <summary>正在拖动尺子道上横条的端点。</summary>
    public bool IsDraggingRulerLane => _laneDrag is not null;

    /// <summary>尺子道上按下: 在能改范围的横条端点上时开始拖动, 返回是否开始了。</summary>
    public bool RulerLanePointerPressed(double x, double ly)
    {
        _laneDrag = null;
        if (HitTestRulerLane(x, ly) is not { Zone: not RulerBarZone.Body } hit || !CanResizeRuler(hit.Ruler)) return false;
        _laneDrag = new LaneDrag(hit.Ruler, hit.Zone, hit.Ruler);
        Invalidate();
        return true;
    }

    /// <summary>拖动端点: 端点吸附到最近的、能让刻度保持均匀的小节线 (见 <see cref="ResizedRuler"/>); 松开前只是预览。</summary>
    public void RulerLanePointerMoved(double x)
    {
        if (_laneDrag is not { } d) return;
        double beat = Rulers.ToLocal(RulerId.Beat, XToMs(x));
        var preview = ResizedRuler(d.Original, d.Zone == RulerBarZone.StartEdge, beat) ?? d.Original;
        if (preview == d.Preview) return;
        _laneDrag = d with { Preview = preview };
        Invalidate();
    }

    /// <summary>松开: 范围变了就一步撤销地改掉。</summary>
    public void RulerLanePointerReleased()
    {
        if (_laneDrag is not { } d) return;
        _laneDrag = null;
        _laneCache = null;
        if (!d.Preview.Equals(d.Original) && Rulers.Contains(d.Original.Id))
            Session.Execute(new EditRulerCommand(Chart, d.Preview, "修改连音尺范围"));
        Invalidate();
    }

    /// <summary>取消拖动 (Esc、失去指针捕获)。</summary>
    public void CancelRulerLaneDrag()
    {
        if (_laneDrag is null) return;
        _laneDrag = null;
        _laneCache = null;
        Invalidate();
    }

    /// <summary>
    /// 把尺子的起点 (<paramref name="start"/>) 或终点拖到第 <paramref name="beat"/> 拍附近后的新定义: 吸附到离它最近的小节线,
    /// 但只取能让刻度保持原来间距的小节线 (新的格数要是整数; 同一个拍号下每条小节线都可以), 也可以回到原来的位置。
    /// 起点要在终点之前、不早于第 0 拍。没有合适的位置时返回 null。
    /// </summary>
    public Ruler? ResizedRuler(Ruler ruler, bool start, double beat)
    {
        if (!CanResizeRuler(ruler) || !double.IsFinite(beat)) return null;
        double sb = ruler.Start.Local, eb = ruler.End.Local;
        double span = eb - sb;
        if (!(span > 0)) return null;
        double fixedBeat = start ? eb : sb;

        var candidates = new List<double> { start ? sb : eb };
        long k0 = Meters.BarAt(Math.Max(0, beat)).Index;
        for (long k = Math.Max(0, k0 - 64); k <= k0 + 64; k++) candidates.Add(Meters.Bar(k).Start);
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
            return changed with { Name = RulerNameFor(changed, ruler) };
        }
        return null;
    }
}
