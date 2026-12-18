using Axphi.Core.Editing;
using Axphi.Core.Timing;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.Timeline;

/// <summary>尺子道上一把尺子命中的部位。</summary>
public enum RulerBarZone
{
    /// <summary>尺子本身 (横线和脚): 单击选中。</summary>
    Body,
    StartEdge,
    EndEdge,

    /// <summary>左边的等分数 (母尺是左端的 "1/N"): 单击设为显示尺 / 取消。</summary>
    Label,
}

/// <summary>尺子道上命中的尺子 (母尺那一排命中时 <see cref="Ruler"/> 是母尺 B0)。</summary>
public readonly record struct RulerBarHit(Ruler Ruler, RulerBarZone Zone);

/// <summary>
/// 尺子道上的一把尺子 (绘制用), 画成梯子 / 刻度的样子: 第 <see cref="Row"/> 排的一条横线 [<see cref="X0"/>, <see cref="X1"/>] (视图 x),
/// 两端各一只向上的脚, 中间向上的小刻度 <see cref="Ticks"/> (太密时为空)。
/// <see cref="Label"/>: 唯一的字, 等分数 N, 写在左脚左边 (<see cref="LabelInside"/>: 左边紧挨着同一排的另一把尺子, 改写在左脚右边)。
/// <see cref="IsPreview"/>: 正在拖动端点, 画的是松开后的样子。<see cref="ColorIndex"/>: 这把尺子的颜色 (时间尺、网格上它的刻度和底色用同一个颜色)。
/// <see cref="IsChosen"/>: 用户把它指定为显示尺 (等分数画亮, 否则暗)。<see cref="Shown"/>: 它是显示尺的那几段 (视图 x; 画亮, 其余画暗)。
/// <see cref="IsSelected"/>: 选中了它 (白色高亮); <see cref="IsAffected"/>: 选中的尺子改了它会跟着变 (它直接或间接挂在选中的尺子上, 淡一些的高亮)。
/// </summary>
public sealed record RulerLaneBar(Ruler Ruler, int Row, double X0, double X1, string Label, bool CanResize, bool IsPreview,
    int ColorIndex = 0, bool IsChosen = false, IReadOnlyList<(double X0, double X1)>? Shown = null, IReadOnlyList<double>? Ticks = null,
    bool IsSelected = false, bool IsAffected = false, bool LabelInside = false);

/// <summary>
/// 尺子道最上面的母尺那一排 (绘制用): 一条横线和它自己的小刻度。<see cref="Label"/> 是左端的短名字, 例如 "1/4" (每拍几分);
/// <see cref="IsChosen"/>: 用户把母尺指定为显示尺; <see cref="Shown"/>: 母尺是显示尺的那几段 (视图 x);
/// <see cref="Ticks"/>: 小节线, <see cref="MinorTicks"/>: 拍线 (视图 x, 太密时不给)。<see cref="IsSelected"/>: 选中了母尺。
/// </summary>
public sealed record RulerLaneMother(string Label, bool IsChosen, IReadOnlyList<(double X0, double X1)> Shown, IReadOnlyList<double> Ticks,
    IReadOnlyList<double>? MinorTicks = null, bool IsSelected = false);

/// <summary>
/// "悬空"的尺子脚: 第 <see cref="Row"/> 排的尺子 <see cref="Ruler"/> 的起点 (<see cref="IsStart"/>) 或终点在 x = <see cref="X"/> 处,
/// 落在尺子 <see cref="Target"/> 的第 <see cref="TargetLocal"/> 格上, 而那把尺子不在它正上方的一排
/// (<see cref="TargetRow"/>: 它所在的排, 母尺是 <see cref="TimelineViewModel.RulerLaneMotherRow"/>)。从脚往上画一条细线 (带箭头) 指到那把尺子。
/// </summary>
public sealed record RulerLaneFoot(RulerId Ruler, bool IsStart, double X, int Row, int TargetRow, RulerId Target, double TargetLocal, int ColorIndex);

/// <summary>
/// 尺子道: 时间尺下面一条可以收起的窄道, 是一张尺子的列表: 最上面一排是母尺 (节拍网格, 按吸附细分), 派生尺子 (连音尺、自己创建的尺子)
/// 画成彩色的梯子挂在它下面, 每把放在它的父尺子 (端点所在的尺子) 下面最高的、放得下的一排 (见 <see cref="RulerLanePacking"/>);
/// 端点落在正上方一排的尺子上时脚正好碰到它, 落在更上面的尺子上时画一条细线指过去。
/// <para>
/// 单击左边的等分数 (母尺是 "1/N") 把它设为显示尺 / 取消 (见 <see cref="DisplayRulerMap"/>, 可以有多把); 显示尺画亮, 其余画暗。
/// 单击尺子选中它 (白色高亮, 直接或间接挂在它上面的尺子淡一些地高亮: 改它会影响它们), 单击空白处或 Esc 取消选中,
/// Delete / X 删除选中的尺子 (母尺只能选中, 不能删)。悬停显示范围和等分方式; 右键改等分数、删除、设为显示尺; 拖两端改范围 (吸附到小节线)。
/// </para>
/// 修改都是一步撤销, 用到这把尺子的 note、关键帧保持原位 (见 <see cref="EditRulerCommand"/>)。
/// 展开 / 收起和指定的显示尺存在工程的编辑器元数据里 (<see cref="Core.Model.ProjectMetadata.RulerLaneExpanded"/>、
/// <see cref="Core.Model.ProjectMetadata.DisplayRulers"/>), 不进撤销栈。
/// </summary>
public sealed partial class TimelineViewModel
{
    /// <summary>尺子道里相邻两排的间距 (像素): 尺子的脚正好这么高, 挂在正上方一排的尺子上时碰到它。</summary>
    public const double RulerLaneRowPitch = 13;

    /// <summary>一排能点中的高度 (像素): 从 <see cref="RulerLaneRowTop"/> 到这一排的横线。</summary>
    public const double RulerLaneBarHeight = RulerLaneRowPitch - 1;

    /// <summary>尺子道上下留白 (像素)。</summary>
    public const double RulerLanePadding = 3;

    /// <summary>收起时尺子道的高度 (像素): 所有尺子压扁画在一排里。</summary>
    public const double RulerLaneCollapsedHeight = 12;

    /// <summary>尺子两端多少像素内可以拖动改范围。</summary>
    public const double RulerLaneEdgePx = 5;

    /// <summary>等分数 / 母尺名字的字号 (像素) 和估计的每个字符宽度 (点中范围用)。</summary>
    public const double RulerLaneLabelFontSize = 9, RulerLaneLabelCharPx = 5.5;

    /// <summary>等分数和左脚之间的空隙 (像素)。</summary>
    public const double RulerLaneLabelGap = 2;

    /// <summary>母尺所在的排 (派生尺子从第 0 排起排在它下面)。</summary>
    public const int RulerLaneMotherRow = -1;

    /// <summary>派生尺子颜色的个数 (视图里有同样多的颜色, 见 <see cref="RulerColorIndex"/>)。</summary>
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

    /// <summary>
    /// 尺子的颜色序号 (0 ~ <see cref="RulerColorCount"/>-1; 母尺是 -1): 按标识 R1, R2, ... 的编号轮流, 删掉别的尺子时不会变色;
    /// 别的标识按字符算一个固定的序号。
    /// </summary>
    public static int RulerColorIndex(RulerId id)
    {
        if (id.IsRoot) return -1;
        string v = id.Value;
        if (v.Length > 1 && v[0] == 'R' && int.TryParse(v.AsSpan(1), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out int k) && k > 0)
            return (k - 1) % RulerColorCount;
        int h = 0;
        foreach (char c in v) h = (h * 31 + c) & 0x7FFFFFFF;
        return h % RulerColorCount;
    }

    /// <summary>某把尺子是显示尺的那几段 (视图 x), 只取可见的。</summary>
    private List<(double X0, double X1)> ShownSpans(DisplayRulerMap display, RulerId id)
    {
        var list = new List<(double, double)>();
        double msL = XToMs(-2), msR = XToMs(ViewportWidth + 2);
        foreach (var s in display.Spans)
        {
            if (s.Ruler != id || s.EndMs < msL || s.StartMs > msR) continue;
            list.Add((MsToX(Math.Max(s.StartMs, msL)), MsToX(Math.Min(s.EndMs, msR))));
        }
        return list;
    }

    /// <summary>母尺的名字, 例如 "1/4 分尺 (母尺)" (按吸附细分; 悬停提示、菜单里用)。</summary>
    public string MotherRulerLabel => $"1/{Math.Max(1, Snapper.BeatDivision)} 分尺 (母尺)";

    /// <summary>尺子道里母尺左端的短名字, 例如 "1/4"。</summary>
    public string MotherRulerShortLabel => $"1/{Math.Max(1, Snapper.BeatDivision)}";

    // ================= 选中 =================

    private RulerId? _selectedRuler;

    /// <summary>尺子道里选中的尺子 (可以是母尺; 没有时为 null)。</summary>
    public RulerId? SelectedRuler => _selectedRuler is { } id && Rulers.Contains(id) ? id : null;

    /// <summary>选中的尺子变了 (快捷键 "删除选中的尺子" 据此刷新)。</summary>
    public event EventHandler? SelectedRulerChanged;

    /// <summary>选中一把尺子 (null 取消选中)。只是视图状态。</summary>
    public void SelectRuler(RulerId? id)
    {
        if (id == RulerId.Time) id = null;
        if (_selectedRuler == id) return;
        _selectedRuler = id;
        DeleteSelectedRulerCommand.NotifyCanExecuteChanged();
        SelectedRulerChanged?.Invoke(this, EventArgs.Empty);
        Invalidate();
    }

    /// <summary>选中的尺子改了会跟着变的尺子: 直接或间接挂在它上面的 (选中母尺时是所有挂在母尺上的)。</summary>
    public IReadOnlySet<RulerId> RulersAffectedBySelection() =>
        SelectedRuler is { } sel ? Rulers.GetDependents(sel).ToHashSet() : new HashSet<RulerId>();

    /// <summary>删除选中的尺子 (快捷键 Delete / X): 母尺不能删; 仍被使用的提示原因。</summary>
    [RelayCommand(CanExecute = nameof(CanDeleteSelectedRuler))]
    private void DeleteSelectedRuler()
    {
        if (SelectedRuler is not { } id || Rulers.Find(id) is not { } r) return;
        if (r.IsRoot)
        {
            RaiseRulerNotice("母尺不能删除");
            return;
        }
        if (RulerRemovalBlocker(r) is { } blocker)
        {
            RaiseRulerNotice($"不能删除这把尺子: {blocker}");
            return;
        }
        RemoveRuler(r);
        SelectRuler(null);
    }

    private bool CanDeleteSelectedRuler() => SelectedRuler is not null;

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
            return RulerLaneLineY(rows - 1) + RulerLanePadding + 1;
        }
    }

    /// <summary>第 <paramref name="row"/> 排的横线的 y (相对尺子道顶边); 母尺是第 <see cref="RulerLaneMotherRow"/> 排 (最上面)。</summary>
    public static double RulerLaneLineY(int row) => RulerLanePadding + (row + 2) * RulerLaneRowPitch;

    /// <summary>第 <paramref name="row"/> 排能点中的范围的顶边 (相对尺子道顶边), 到这一排的横线为止 (高 <see cref="RulerLaneBarHeight"/>)。</summary>
    public static double RulerLaneRowTop(int row) => RulerLaneLineY(row) - RulerLaneBarHeight;

    /// <summary>派生尺子所在的排 (不在尺子道里时为 null)。</summary>
    private int? LaneRowOf(RulerId id)
    {
        var (rulers, rows, _) = LaneLayout();
        for (int i = 0; i < rulers.Length; i++)
            if (rulers[i].Id == id) return rows[i];
        return null;
    }

    /// <summary>可见的尺子 (拖动端点时被拖的那把画成松开后的样子)。</summary>
    public IReadOnlyList<RulerLaneBar> RulerLaneBars()
    {
        var (rulers, rows, _) = LaneLayout();
        var result = new List<RulerLaneBar>();
        double msL = XToMs(-2), msR = XToMs(ViewportWidth + 2);
        var display = DisplayRulers;
        var selected = SelectedRuler;
        var affected = RulersAffectedBySelection();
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
                RulerColorIndex(r.Id), IsDisplayRulerChosen(r.Id), preview ? [] : ShownSpans(display, r.Id), preview ? [] : LaneTicks(r, s, e),
                r.Id == selected, affected.Contains(r.Id)));
        }
        // 等分数写在左脚左边; 同一排左边紧挨着另一把尺子 (首尾相接) 时写不下, 改写在左脚右边
        for (int i = 0; i < result.Count; i++)
        {
            var b = result[i];
            double left = b.X0 - RulerLaneLabelGap - LabelWidth(b.Label);
            if (result.Any(o => o.Row == b.Row && !ReferenceEquals(o, b) && o.X0 < b.X0 && o.X1 > left))
                result[i] = b with { LabelInside = true };
        }
        return result;
    }

    /// <summary>等分数 / 母尺名字估计的宽度 (像素)。</summary>
    private static double LabelWidth(string text) => text.Length * RulerLaneLabelCharPx + 1;

    /// <summary>尺子左边等分数的范围 (视图 x; 能点中的范围, 和画的位置一致)。</summary>
    public static (double X0, double X1) RulerLabelSpan(RulerLaneBar bar)
    {
        double w = LabelWidth(bar.Label);
        // 尺子的左端在视图左边外面时, 数字贴着视图左边 (不跟着出去)
        double x0 = bar.LabelInside ? Math.Max(bar.X0, 0) + RulerLaneLabelGap + 1 : Math.Max(bar.X0 - RulerLaneLabelGap - w, 1);
        return (x0, x0 + w);
    }

    /// <summary>母尺左端名字的范围 (视图 x)。</summary>
    public (double X0, double X1) MotherLabelSpan() => (2, 2 + LabelWidth(MotherRulerShortLabel));

    /// <summary>尺子上的小刻度 (视图 x, 只取可见的): 刻度间距小于 4 像素时不画。</summary>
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
    public RulerLaneMother RulerLaneMotherView()
    {
        var grid = BeatGrid();
        return new(MotherRulerShortLabel, IsDisplayRulerChosen(RulerId.Beat), ShownSpans(DisplayRulers, RulerId.Beat),
            grid.Where(g => g.Level >= 3).Select(g => g.X).ToList(), grid.Where(g => g.Level == 2).Select(g => g.X).ToList(),
            SelectedRuler == RulerId.Beat);
    }

    /// <summary>
    /// "悬空"的尺子脚 (见 <see cref="RulerLaneFoot"/>): 端点所在的尺子不在正上方一排时, 从脚往上指到那把尺子。拖动端点时被拖的那把不画。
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
    /// 尺子道上 (<paramref name="ly"/> 相对尺子道顶边) 命中的尺子: 左边的等分数是 <see cref="RulerBarZone.Label"/>;
    /// 两端 ±<see cref="RulerLaneEdgePx"/> 像素是端点 (能改范围的尺子才有); 其余是尺子本身。
    /// 最上面母尺那一排命中母尺 (左端的名字是 <see cref="RulerBarZone.Label"/>)。收起时不命中。
    /// </summary>
    public RulerBarHit? HitTestRulerLane(double x, double ly)
    {
        if (!RulerLaneExpanded) return null;
        RulerBarHit? best = null;
        double bestDist = double.PositiveInfinity;
        var bars = RulerLaneBars();
        bool InRow(int row)
        {
            double top = RulerLaneRowTop(row);
            return ly >= top - 1 && ly <= top + RulerLaneBarHeight + 1;
        }
        // 等分数优先 (它在尺子外面, 不和别的部位重叠; 写在里面时也优先)
        foreach (var bar in bars)
        {
            if (!InRow(bar.Row)) continue;
            var (l0, l1) = RulerLabelSpan(bar);
            if (x >= l0 - 1 && x <= l1 + 1) return new RulerBarHit(bar.Ruler, RulerBarZone.Label);
        }
        foreach (var bar in bars)
        {
            if (!InRow(bar.Row)) continue;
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
        if (best is null && InRow(RulerLaneMotherRow) && Rulers.Find(RulerId.Beat) is { } mother)
        {
            var (m0, m1) = MotherLabelSpan();
            best = new RulerBarHit(mother, x >= m0 - 1 && x <= m1 + 1 ? RulerBarZone.Label : RulerBarZone.Body);
        }
        return best;
    }

    /// <summary>尺子道的悬停提示: 尺子上是它的范围和等分方式 (和操作说明); 收起时列出指针处所有的尺子。</summary>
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
        bool chosen = IsDisplayRulerChosen(hit.Ruler.Id);
        if (hit.Ruler.IsRoot)
        {
            string tip = $"{MotherRulerLabel}: 节拍网格, 刻度是吸附细分 (工具条上的 1/N), 没有派生尺子的地方用它";
            return hit.Zone == RulerBarZone.Label
                ? tip + (chosen
                    ? "\n已设为显示尺: 只在设为显示尺的派生尺子的范围里让给它们。单击: 取消"
                    : "\n单击: 设为显示尺 (派生尺子的范围里也显示、吸附母尺的刻度)")
                : tip + "\n单击: 选中 (高亮挂在它上面的尺子); 单击左端的 " + MotherRulerShortLabel + ": 设为显示尺";
        }
        string text = DescribeRuler(hit.Ruler);
        if (hit.Zone == RulerBarZone.Label)
            return text + (chosen
                ? "\n已设为显示尺 (它的范围里显示、吸附它的刻度)。单击: 取消"
                : "\n单击: 设为显示尺 (它的范围里显示、吸附它的刻度, 盖过别的尺子)");
        text += "\n单击: 选中 (高亮挂在它上面、改它会受影响的尺子), Delete / X 删除; 单击左边的数字: " + (chosen ? "取消显示尺" : "设为显示尺");
        text += CanResizeRuler(hit.Ruler)
            ? "\n拖两端改范围 (吸附到小节线); 右键: 改等分数、删除"
            : "\n右键: 改等分数、删除 (这把尺子的端点不直接在拍子上, 不能拖动改范围)";
        return text;
    }

    private bool Covers(Ruler r, double ms)
    {
        double a = Rulers.ToMs(r.Start), b = Rulers.ToMs(r.End);
        return ms >= Math.Min(a, b) && ms <= Math.Max(a, b);
    }

    /// <summary>尺子的描述, 例如 "第 41–44 小节, 三连音 (每拍 3 等分), 共 48 格"。</summary>
    public string DescribeRuler(Ruler r) => $"{RulerRangeName(r)}, {RulerDivisionName(r)}, 共 {r.Segments} 格";

    /// <summary>尺子道里尺子左边写的字: 等分数 (一共几格)。</summary>
    private static string RulerBarLabel(Ruler r) => r.Segments.ToString(System.Globalization.CultureInfo.InvariantCulture);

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
        Session.Execute(new EditRulerCommand(Chart, changed, $"连音尺改为{RulerDivisionName(changed)}", Session.Metadata));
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
    /// 尺子道上按下: 在左边的等分数 (母尺左端的名字) 上时把它设为显示尺 / 取消 (见 <see cref="ToggleDisplayRuler"/>);
    /// 在尺子 (或母尺那一排) 上时选中它, 在空白处取消选中; 在能改范围的尺子端点上时开始拖动 (同时选中), 返回是否开始了拖动。
    /// </summary>
    public bool RulerLanePointerPressed(double x, double ly)
    {
        _laneDrag = null;
        var at = HitTestRulerLane(x, ly);
        switch (at)
        {
            case null:
                SelectRuler(null);
                return false;
            case { Zone: RulerBarZone.Label } label:
                ToggleDisplayRuler(label.Ruler.Id);
                return false;
            case { Zone: RulerBarZone.Body } body:
                SelectRuler(body.Ruler.Id);
                return false;
        }
        if (at is not { } hit || !CanResizeRuler(hit.Ruler)) return false;
        SelectRuler(hit.Ruler.Id);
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
            Session.Execute(new EditRulerCommand(Chart, d.Preview, "修改连音尺范围", Session.Metadata));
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
