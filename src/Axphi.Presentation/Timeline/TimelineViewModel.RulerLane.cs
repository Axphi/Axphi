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

/// <summary>尺子道上命中的横条 (母尺那一排命中时 <see cref="Ruler"/> 是母尺 B0)。</summary>
public readonly record struct RulerBarHit(Ruler Ruler, RulerBarZone Zone);

/// <summary>
/// 尺子道上的一根横条 (绘制用): 第 <see cref="Row"/> 排, 横向 [<see cref="X0"/>, <see cref="X1"/>] (视图 x),
/// <see cref="Label"/> 是条上写的字 (放得下才写)。<see cref="IsPreview"/>: 正在拖动端点, 画的是松开后的样子。
/// <see cref="ColorIndex"/>: 这把尺子的颜色 (时间尺、网格上它的刻度和底色用同一个颜色)。
/// <see cref="IsChosen"/>: 用户把它指定为显示尺。<see cref="Shown"/>: 它是显示尺的那几段 (视图 x; 其余部分被别的尺子盖住, 画得暗一些)。
/// <see cref="Ticks"/>: 条上的小刻度 (视图 x, 太密时为空)。
/// </summary>
public sealed record RulerLaneBar(Ruler Ruler, int Row, double X0, double X1, string Label, bool CanResize, bool IsPreview,
    int ColorIndex = 0, bool IsChosen = false, IReadOnlyList<(double X0, double X1)>? Shown = null, IReadOnlyList<double>? Ticks = null);

/// <summary>
/// 尺子道最上面的母尺那一排 (绘制用): <see cref="Label"/> 例如 "1/4 分尺 (母尺)"; <see cref="IsChosen"/>: 用户把母尺指定为显示尺;
/// <see cref="Shown"/>: 母尺是显示尺的那几段 (视图 x); <see cref="Ticks"/>: 小节线 (视图 x)。
/// </summary>
public sealed record RulerLaneMother(string Label, bool IsChosen, IReadOnlyList<(double X0, double X1)> Shown, IReadOnlyList<double> Ticks);

/// <summary>
/// "悬空"的尺子脚: 第 <see cref="Row"/> 排的尺子 <see cref="Ruler"/> 的起点 (<see cref="IsStart"/>) 或终点在 x = <see cref="X"/> 处,
/// 落在尺子 <see cref="Target"/> 的第 <see cref="TargetLocal"/> 格上, 而那把尺子不在它正上方的一排
/// (<see cref="TargetRow"/>: 它所在的排, 母尺是 <see cref="TimelineViewModel.RulerLaneMotherRow"/>)。画一条细线 (带箭头) 从脚往上指到那把尺子。
/// </summary>
public sealed record RulerLaneFoot(RulerId Ruler, bool IsStart, double X, int Row, int TargetRow, RulerId Target, double TargetLocal, int ColorIndex);

/// <summary>
/// 尺子道: 时间尺下面一条可以收起的窄道, 是一张尺子的列表: 最上面一排是母尺 (节拍网格, 按吸附细分), 派生尺子 (连音尺、自己创建的尺子)
/// 画成彩色横条挂在它下面, 每把放在它的父尺子 (端点所在的尺子) 下面最高的、放得下的一排 (见 <see cref="RulerLanePacking"/>);
/// 端点不在正上方那把尺子上时画一条细线指到它实际落在的尺子和刻度。
/// 单击横条 (或母尺那一排) 把它设为显示尺 / 取消 (见 <see cref="DisplayRulerMap"/>, 可以有多把); 悬停显示范围和等分方式;
/// 右键改等分数、删除、设为显示尺; 拖两端改范围 (吸附到小节线)。
/// 修改都是一步撤销, 用到这把尺子的 note、关键帧保持原位 (见 <see cref="EditRulerCommand"/>)。
/// 展开 / 收起和指定的显示尺存在工程的编辑器元数据里 (<see cref="Core.Model.ProjectMetadata.RulerLaneExpanded"/>、
/// <see cref="Core.Model.ProjectMetadata.DisplayRulers"/>), 不进撤销栈。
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

    /// <summary>母尺所在的排 (派生尺子从第 0 排起排在它下面)。</summary>
    public const int RulerLaneMotherRow = -1;

    /// <summary>派生尺子颜色的个数 (视图里有同样多的颜色, 按尺子的创建顺序轮流用)。</summary>
    public const int RulerColorCount = 8;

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

    // ================= 显示尺 =================

    /// <summary>用户指定的显示尺 (存在工程里, 见 <see cref="DisplayRulerMap"/>); 已不存在的尺子忽略。</summary>
    public IReadOnlyCollection<RulerId> ChosenDisplayRulers =>
        Session.Metadata.DisplayRulers is { Count: > 0 } ids
            ? ids.Where(RulerId.IsValid).Select(v => new RulerId(v)).Where(id => id == RulerId.Beat || Rulers.Find(id) is { IsRoot: false }).Distinct().ToList()
            : [];

    /// <summary>这把尺子被用户指定为显示尺。</summary>
    public bool IsDisplayRulerChosen(RulerId id) => Session.Metadata.DisplayRulers?.Contains(id.Value) == true;

    /// <summary>把尺子设为显示尺 / 取消 (可以有多把; 母尺 B0 也可以)。只是视图状态: 不进撤销栈, 但要保存。</summary>
    public void SetDisplayRulerChosen(RulerId id, bool chosen)
    {
        if (id == RulerId.Time || IsDisplayRulerChosen(id) == chosen) return;
        var list = Session.Metadata.DisplayRulers ??= [];
        if (chosen) list.Add(id.Value);
        else list.RemoveAll(v => v == id.Value);
        if (list.Count == 0) Session.Metadata.DisplayRulers = null;
        Session.MarkViewStateDirty();
        Invalidate();
    }

    /// <summary>切换: 是显示尺就取消, 否则设为显示尺。</summary>
    public void ToggleDisplayRuler(RulerId id) => SetDisplayRulerChosen(id, !IsDisplayRulerChosen(id));

    /// <summary>现在的显示尺 (看用户指定的)。</summary>
    public DisplayRulerMap DisplayRulers => Snapper.DisplayMap(Rulers);

    /// <summary>尺子的颜色序号 (按派生尺子的创建顺序轮流, 0 ~ <see cref="RulerColorCount"/>-1; 母尺是 -1)。</summary>
    public int RulerColorIndex(RulerId id)
    {
        if (id.IsRoot) return -1;
        int i = 0;
        foreach (var r in Rulers.Rulers)
        {
            if (r.IsRoot) continue;
            if (r.Id == id) return i % RulerColorCount;
            i++;
        }
        return 0;
    }

    /// <summary>某把尺子是显示尺的那几段 (视图 x), 只取可见的。</summary>
    private List<(double X0, double X1)> ShownSpans(RulerId id)
    {
        var list = new List<(double, double)>();
        double msL = XToMs(-2), msR = XToMs(ViewportWidth + 2);
        foreach (var s in DisplayRulers.Spans)
        {
            if (s.Ruler != id || s.EndMs < msL || s.StartMs > msR) continue;
            list.Add((MsToX(Math.Max(s.StartMs, msL)), MsToX(Math.Min(s.EndMs, msR))));
        }
        return list;
    }

    /// <summary>母尺那一排的名字, 例如 "1/4 分尺 (母尺)" (按吸附细分)。</summary>
    public string MotherRulerLabel => $"1/{Math.Max(1, Snapper.BeatDivision)} 分尺 (母尺)";

    // ================= 摆放 =================

    /// <summary>所有派生尺子 (按添加顺序) 和各自所在的排 (挂在父尺子下面; 拖动端点期间不重排)。</summary>
    private (Ruler[] Rulers, int[] Rows, int RowCount) LaneLayout()
    {
        long v = Rulers.Version;
        int count = Rulers.Rulers.Count();
        if (_laneCache is { } c && (c.Version == v && c.Count == count || _laneDrag is not null)) return (c.Rulers, c.Rows, c.RowCount);
        var rulers = Rulers.Rulers.Where(r => !r.IsRoot).ToArray();
        var index = new Dictionary<RulerId, int>();
        for (int i = 0; i < rulers.Length; i++) index[rulers[i].Id] = i;
        var spans = rulers.Select(r => (Rulers.ToMs(r.Start), Rulers.ToMs(r.End))).ToArray();
        var parents = rulers.Select(r => (IReadOnlyList<int>)new[] { r.Start.Ruler, r.End.Ruler }
            .Select(id => index.GetValueOrDefault(id, -1)).Where(p => p >= 0).Distinct().ToArray()).ToArray();
        var rows = RulerLanePacking.Pack(spans, parents);
        int rowCount = rows.Length == 0 ? 0 : rows.Max() + 1;
        _laneCache = (v, count, rulers, rows, rowCount);
        return (rulers, rows, rowCount);
    }

    /// <summary>派生尺子的把数。</summary>
    public int DerivedRulerCount => LaneLayout().Rulers.Length;

    /// <summary>
    /// 尺子道的高度 (像素): 收起时 <see cref="RulerLaneCollapsedHeight"/>; 展开时按排数: 母尺一排, 派生尺子的排
    /// (有 BPM 曲线时最下面多一排, 画生成的等分尺, 见 <see cref="GeneratedRulerBars"/>)。
    /// </summary>
    public double RulerLaneHeight
    {
        get
        {
            if (!RulerLaneExpanded) return RulerLaneCollapsedHeight;
            int rows = LaneLayout().RowCount;
            if (GeneratedRulerRow(rows) >= 0) rows++;
            return 2 * RulerLanePadding + (rows + 1) * RulerLaneRowPitch - (RulerLaneRowPitch - RulerLaneBarHeight);
        }
    }

    /// <summary>第 <paramref name="row"/> 排横条的顶边 (相对尺子道顶边); 母尺是第 <see cref="RulerLaneMotherRow"/> 排 (最上面)。</summary>
    public static double RulerLaneRowTop(int row) => RulerLanePadding + (row + 1) * RulerLaneRowPitch;

    /// <summary>派生尺子所在的排 (不在尺子道里时为 null)。</summary>
    private int? LaneRowOf(RulerId id)
    {
        var (rulers, rows, _) = LaneLayout();
        for (int i = 0; i < rulers.Length; i++)
            if (rulers[i].Id == id) return rows[i];
        return null;
    }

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
            result.Add(new RulerLaneBar(r, rows[i], MsToX(s), MsToX(e), RulerBarLabel(r), CanResizeRuler(r), preview,
                RulerColorIndex(r.Id), IsDisplayRulerChosen(r.Id), preview ? [] : ShownSpans(r.Id), preview ? [] : LaneTicks(r, s, e)));
        }
        return result;
    }

    /// <summary>横条上的小刻度 (视图 x, 只取可见的): 刻度间距小于 4 像素时不画。</summary>
    private List<double> LaneTicks(Ruler r, double s, double e)
    {
        var list = new List<double>();
        int n = r.Segments;
        if (n < 1 || (MsToX(e) - MsToX(s)) / n < 4) return list;
        double msL = XToMs(-2), msR = XToMs(ViewportWidth + 2);
        double l0 = Rulers.ToLocal(r.Id, Math.Max(s, msL)), l1 = Rulers.ToLocal(r.Id, Math.Min(e, msR));
        int k0 = Math.Max(1, (int)Math.Floor(Math.Min(l0, l1))), k1 = Math.Min(n - 1, (int)Math.Ceiling(Math.Max(l0, l1)));
        for (int k = k0; k <= k1; k++) list.Add(MsToX(Rulers.ToMs(new TimeRef(r.Id, k))));
        return list;
    }

    /// <summary>母尺那一排 (绘制用)。</summary>
    public RulerLaneMother RulerLaneMotherView() =>
        new(MotherRulerLabel, IsDisplayRulerChosen(RulerId.Beat), ShownSpans(RulerId.Beat),
            BeatGrid().Where(g => g.Level >= 3).Select(g => g.X).ToList());

    /// <summary>
    /// "悬空"的尺子脚 (见 <see cref="RulerLaneFoot"/>): 端点所在的尺子不在正上方一排时, 从脚往上指到那把尺子。拖动端点时被拖的那根不画。
    /// </summary>
    public IReadOnlyList<RulerLaneFoot> RulerLaneFeet()
    {
        var result = new List<RulerLaneFoot>();
        if (!RulerLaneExpanded) return result;
        foreach (var bar in RulerLaneBars())
        {
            if (bar.IsPreview) continue;
            foreach (bool start in new[] { true, false })
            {
                var t = start ? bar.Ruler.Start : bar.Ruler.End;
                int target = t.Ruler.IsRoot ? RulerLaneMotherRow : LaneRowOf(t.Ruler) ?? RulerLaneMotherRow;
                if (target == bar.Row - 1) continue;
                double x = MsToX(Rulers.ToMs(t));
                if (!double.IsFinite(x) || x < -2 || x > ViewportWidth + 2) continue;
                result.Add(new RulerLaneFoot(bar.Ruler.Id, start, x, bar.Row, target, t.Ruler, t.Local, bar.ColorIndex));
            }
        }
        return result;
    }

    /// <summary>
    /// 尺子道上 (<paramref name="ly"/> 相对尺子道顶边) 命中的横条: 两端 ±<see cref="RulerLaneEdgePx"/> 像素是端点 (能改范围的尺子才有), 其余是条身。
    /// 最上面母尺那一排命中母尺 (条身)。收起时不命中。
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
        if (best is null)
        {
            double top = RulerLaneRowTop(RulerLaneMotherRow);
            if (ly >= top - 1 && ly <= top + RulerLaneBarHeight + 1 && Rulers.Find(RulerId.Beat) is { } mother)
                best = new RulerBarHit(mother, RulerBarZone.Body);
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
        if (hit.Ruler.IsRoot)
            return $"{MotherRulerLabel}: 节拍网格, 刻度是吸附细分 (工具条上的 1/N), 没有派生尺子的地方用它\n"
                   + (IsDisplayRulerChosen(RulerId.Beat)
                       ? "已设为显示尺: 只在设为显示尺的派生尺子的范围里让给它们。单击: 取消"
                       : "单击: 设为显示尺 (派生尺子的范围里也显示、吸附母尺的刻度)");
        string tip = DescribeRuler(hit.Ruler);
        tip += IsDisplayRulerChosen(hit.Ruler.Id)
            ? "\n已设为显示尺 (它的范围里显示、吸附它的刻度)。单击: 取消"
            : "\n单击: 设为显示尺 (它的范围里显示、吸附它的刻度, 盖过别的尺子)";
        tip += CanResizeRuler(hit.Ruler)
            ? "\n拖两端改范围 (吸附到小节线); 右键: 改等分数、删除"
            : "\n右键: 改等分数、删除 (这把尺子的端点不直接在拍子上, 不能拖动改范围)";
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
        bool chosen = IsDisplayRulerChosen(r.Id);
        var display = new TimelineAction(chosen ? "取消显示尺" : "设为显示尺", () => SetDisplayRulerChosen(r.Id, !chosen), true, chosen);
        if (r.IsRoot) return [new(MotherRulerLabel, () => { }, false), TimelineAction.Separator, display];
        var list = new List<TimelineAction>
        {
            new(DescribeRuler(r), () => { }, false),
            TimelineAction.Separator,
            display,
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

    /// <summary>
    /// 尺子道上按下: 在能改范围的横条端点上时开始拖动, 返回是否开始了; 在条身 (或母尺那一排) 上时把它设为显示尺 / 取消 (见 <see cref="ToggleDisplayRuler"/>)。
    /// </summary>
    public bool RulerLanePointerPressed(double x, double ly)
    {
        _laneDrag = null;
        var at = HitTestRulerLane(x, ly);
        if (at is { Zone: RulerBarZone.Body } body)
        {
            ToggleDisplayRuler(body.Ruler.Id);
            return false;
        }
        if (at is not { } hit || !CanResizeRuler(hit.Ruler)) return false;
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
