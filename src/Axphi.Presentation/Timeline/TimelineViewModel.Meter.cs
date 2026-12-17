using Axphi.Core.Editing;
using Axphi.Core.Timing;

namespace Axphi.Presentation.Timeline;

/// <summary>"变成 N 连音" 的等分方式。</summary>
public enum TupletMode
{
    /// <summary>每拍 (拍号的分母音符) N 等分, 例如 4/4 每拍 3 等分 = 八分音符三连音。</summary>
    PerPulse,

    /// <summary>每小节 N 等分。</summary>
    PerBar,
}

/// <summary>拍号行里一个拍号点的绘制数据。</summary>
public readonly record struct MeterMarker(int Index, double X, string Text, bool AtPlayhead, bool Selected = false);

/// <summary>一把可见的派生尺子在视图里的样子 (绘制用): 起止 x、名称、可见的内部刻度 x (太密时为空)。</summary>
public sealed record DerivedRulerView(double X0, double X1, string Label, IReadOnlyList<double> Ticks);

/// <summary>请求视图在 <see cref="Row"/> 的数值位置显示输入框; <see cref="Hint"/> 是提示文字。</summary>
public sealed record TimelinePrompt(TimelineRow Row, string Text, string Hint, Action<string> Commit);

/// <summary>
/// 时间线: 拍号 (拍号行、拍尺右键菜单) 和"把这段变成 N 连音" (按拍号生成派生尺子)。
/// 拍号不改变任何毫秒时间, 只决定小节怎么分组; 所有修改都走撤销栈。
/// </summary>
public sealed partial class TimelineViewModel
{
    /// <summary>菜单里列出的常用拍号。</summary>
    public static IReadOnlyList<TimeSignature> CommonSignatures { get; } =
    [
        new(4, 4), new(3, 4), new(2, 4), new(5, 4), new(2, 2), new(3, 8), new(6, 8), new(7, 8), new(9, 8), new(12, 8),
    ];

    private static readonly int[] PulseTuplets = [3, 5, 6, 7];
    private static readonly int[] BarTuplets = [2, 3, 4, 5, 6];

    public MeterMap Meters => Chart.Meters;

    /// <summary>请求视图显示输入框 (输入拍号、连音的等分数)。</summary>
    public event EventHandler<TimelinePrompt>? PromptRequested;

    private double PlayheadBeatValue => Rulers.ToLocal(RulerId.Beat, Playhead.Ms);

    /// <summary>游标处的拍号。</summary>
    public TimeSignature SignatureAtPlayhead => Meters.SignatureAt(PlayheadBeatValue);

    // ================= 拍号点 =================

    /// <summary>选中的拍号点 (按所在的拍记; 拍号点整理后总在最小单位上, 可以精确比较)。与关键帧一起选择、一起删除。</summary>
    private readonly HashSet<double> _selectedMeterBeats = [];

    private HashSet<double> _marqueeMeterBase = [];

    /// <summary>选中的拍号点所在的拍。</summary>
    public IReadOnlyCollection<double> SelectedMeterBeats => _selectedMeterBeats;

    public bool IsMeterPointSelected(int index) =>
        index >= 0 && index < Meters.Points.Count && _selectedMeterBeats.Contains(Meters.Points[index].Beat);

    /// <summary>能删除的选中拍号点的下标 (第 0 拍的是全曲的基础拍号, 不能删除, 同轨道头的 ◆)。</summary>
    private List<int> DeletableSelectedMeters()
    {
        var list = new List<int>();
        var points = Meters.Points;
        for (int i = 1; i < points.Count; i++)
            if (_selectedMeterBeats.Contains(points[i].Beat)) list.Add(i);
        return list;
    }

    /// <summary>删掉已不存在的拍号点的选择, 返回是否有变化。</summary>
    private bool PruneMeterSelection() => _selectedMeterBeats.RemoveWhere(b => Meters.IndexOfPointAt(b) < 0) > 0;

    /// <summary>按下拍号点: 同关键帧 (Ctrl 切换, Shift 加选, 否则只选它); 不加修饰键时游标移到它上面 (轨道头的数值就改它)。</summary>
    private void PressMeterPoint(int index, bool toggle, bool add, int clickCount)
    {
        double beat = Meters.Points[index].Beat;
        if (toggle)
        {
            if (!_selectedMeterBeats.Remove(beat)) _selectedMeterBeats.Add(beat);
            RaiseSelectionChanged();
            return;
        }
        if (!add && (_selectedKeyframes.Count > 0 || _selectedMeterBeats.Count != 1 || !_selectedMeterBeats.Contains(beat)))
        {
            _selectedKeyframes.Clear();
            _selectedMeterBeats.Clear();
        }
        _selectedMeterBeats.Add(beat);
        RaiseSelectionChanged();
        if (add) return;
        Playhead.Ms = ClampTime(Rulers.ToMs(TimeRef.Beat(beat)));
        if (clickCount >= 2) RequestMeterEdit();
    }

    /// <summary>框选时把范围内的拍号点也选上 (拍号行在框选的纵向范围内时)。</summary>
    private void UpdateMarqueeMeters(double msA, double msB, double top, double bottom)
    {
        _selectedMeterBeats.Clear();
        _selectedMeterBeats.UnionWith(_marqueeMeterBase);
        if (Rows.OfType<MeterRow>().FirstOrDefault() is not { } row || row.Bottom < top || row.Top > bottom) return;
        foreach (var p in Meters.Points)
        {
            double ms = Rulers.ToMs(TimeRef.Beat(p.Beat));
            if (ms >= msA && ms <= msB) _selectedMeterBeats.Add(p.Beat);
        }
    }

    /// <summary>
    /// 拍号点的右键菜单 (指针在拍号行的拍号点上时; 否则返回 null, 用 <see cref="GraphContextActions"/>):
    /// 选中这个拍号点 (没选中时只选它), 只列出拍号相关的项: 删除选中的拍号点、拍号、连音 (没有图层菜单)。
    /// 删除只删拍号点, 不会删掉同时选中的图层; 第 0 拍的拍号点不能删除 (菜单项禁用)。
    /// </summary>
    public IReadOnlyList<TimelineAction>? MeterPointContextActions(double x, double y)
    {
        if (RowAtY(y) is not MeterRow || MeterMarkerAt(x) is not (>= 0 and var index)) return null;
        double beat = Meters.Points[index].Beat;
        if (!_selectedMeterBeats.Contains(beat))
        {
            _selectedKeyframes.Clear();
            _selectedMeterBeats.Clear();
            _selectedMeterBeats.Add(beat);
            RaiseSelectionChanged();
        }
        int deletable = DeletableSelectedMeters().Count;
        string header = deletable > 1 ? $"删除 {deletable} 个拍号点"
            : deletable == 0 && index == 0 ? "删除拍号点 (第 0 拍的基础拍号不能删除)"
            : "删除拍号点";
        var list = new List<TimelineAction>
        {
            new(header, () => DeleteSelectedMeters(), deletable > 0),
            TimelineAction.Separator,
        };
        list.AddRange(MeterActions(beat, includeRemovePoint: false));
        return list;
    }

    /// <summary>
    /// 删除选中的拍号点 (第 0 拍的除外; 一步撤销), 不动关键帧和图层。返回是否删除了。
    /// </summary>
    public bool DeleteSelectedMeters()
    {
        var meters = DeletableSelectedMeters();
        if (meters.Count == 0) return false;
        Session.Execute(new SetMetersCommand(Meters, Meters.Points.Where((_, i) => !meters.Contains(i)).ToList(), "删除拍号点"));
        _selectedMeterBeats.Clear();
        RaiseSelectionChanged();
        return true;
    }

    /// <summary>
    /// 轨道头拍号行的右键菜单: 只有拍号相关的项 (游标处添加 / 删除拍号点, 游标所在小节的拍号、连音), 没有图层菜单。
    /// </summary>
    public IReadOnlyList<TimelineAction> MeterRowContextActions()
    {
        var list = new List<TimelineAction>();
        // 同 ◇。游标在 (第 0 拍以外的) 拍号点上时, 下面的"删除第 N 小节的拍号点"就是删它
        int at = MeterPointAtPlayhead();
        if (at <= 0)
        {
            list.Add(new(at == 0 ? "在下一小节添加拍号点" : "在游标处 (最近的小节线) 添加拍号点", ToggleMeterAtPlayhead));
            list.Add(TimelineAction.Separator);
        }
        list.AddRange(MeterActions(PlayheadBeatValue));
        return list;
    }

    /// <summary>游标处 (容差为时间线上 1 像素) 的拍号点下标, 没有返回 -1。</summary>
    public int MeterPointAtPlayhead()
    {
        double tol = Math.Max(0.5, 1 / PxPerMs);
        var points = Meters.Points;
        for (int i = 0; i < points.Count; i++)
            if (Math.Abs(Rulers.ToMs(TimeRef.Beat(points[i].Beat)) - Playhead.Ms) <= tol) return i;
        return -1;
    }

    /// <summary>
    /// 在游标处设置拍号 (同 BPM 图层改数值): 还没有别的拍号点时改第 0 拍的 (全曲); 游标在拍号点上时改它;
    /// 否则在离游标最近的小节线上加一个拍号点。
    /// </summary>
    public bool SetMeterAtPlayhead(TimeSignature signature)
    {
        int idx = MeterPointAtPlayhead();
        double beat = idx >= 0 ? Meters.Points[idx].Beat
            : !Meters.HasChanges ? 0
            : Meters.NearestBarLine(PlayheadBeatValue);
        if (beat < 0) beat = 0;
        return ApplyMeters(Meters.With(beat, signature), "设置拍号");
    }

    /// <summary>从第 <paramref name="bar"/> 小节 (0 起) 起使用 <paramref name="signature"/>。</summary>
    public bool SetMeterAtBar(long bar, TimeSignature signature)
    {
        if (bar < 0) return false;
        return ApplyMeters(Meters.With(Meters.Bar(bar).Start, signature), $"设置拍号 ({BarRangeName(bar, bar + 1)}起)");
    }

    /// <summary>删除第 <paramref name="index"/> 个拍号点 (第 0 拍的恢复成 4/4)。</summary>
    public bool RemoveMeterPoint(int index)
    {
        if (index < 0 || index >= Meters.Points.Count) return false;
        return ApplyMeters(Meters.Without(index), "删除拍号点");
    }

    /// <summary>
    /// 轨道头的 ◇ (同 BPM 行的 ◇ 添加 / 删除关键帧): 游标在拍号点上时删掉它;
    /// 否则在最近的小节线上加一个拍号点, 沿用那里生效的拍号 (加上之后再改拍号)。
    /// 第 0 拍的基础拍号不能删除: 游标在它上面, 或最近的小节线是第 0 拍 (第 1 小节前半) 时, 加在下一条小节线上。
    /// 拍号点只能在小节线上, 所以游标随后移到这个拍号点上 (并选中它): 再按一次 ◇ 就删掉它, 轨道头的数值改的也是它。
    /// 那条小节线上已经有拍号点时不再添加, 只把游标移过去。
    /// </summary>
    public void ToggleMeterAtPlayhead()
    {
        int idx = MeterPointAtPlayhead();
        if (idx > 0)
        {
            RemoveMeterPoint(idx);
            return;
        }
        double current = PlayheadBeatValue;
        if (!double.IsFinite(current)) return;
        // 第 0 拍的基础拍号不能删除: 游标在它上面 (或离它最近) 时加在下一条小节线上
        double beat = idx == 0 ? 0 : Meters.NearestBarLine(current);
        if (beat <= 0) beat = Meters.BarAt(Math.Max(0, current)).End;
        beat = MeterMap.RoundToUnit(beat);
        if (beat <= 0) return;
        if (Meters.IndexOfPointAt(beat) < 0) ApplyMeters(Meters.With(beat, Meters.SignatureAt(beat)), "添加拍号点");
        _selectedKeyframes.Clear();
        _selectedMeterBeats.Clear();
        _selectedMeterBeats.Add(beat);
        RaiseSelectionChanged();
        Playhead.Ms = ClampTime(Rulers.ToMs(TimeRef.Beat(beat)));
        EnsurePlayheadVisible();
    }

    public bool TrySetMeterFromText(string text) =>
        TimeSignature.TryParse(text, out var sig) && SetMeterAtPlayhead(sig);

    /// <summary>跳到上/下一个拍号点。</summary>
    public void JumpMeter(int dir)
    {
        double cur = Playhead.Ms;
        var times = Meters.Points.Select(p => Rulers.ToMs(TimeRef.Beat(p.Beat))).Where(double.IsFinite).ToList();
        double? target = dir > 0
            ? times.Where(t => t > cur + 0.5).Cast<double?>().FirstOrDefault()
            : times.Where(t => t < cur - 0.5).Cast<double?>().LastOrDefault();
        if (target is { } t2)
        {
            Playhead.Ms = ClampTime(t2);
            EnsurePlayheadVisible();
        }
    }

    private bool ApplyMeters(IEnumerable<MeterPoint> points, string description)
    {
        var cmd = new SetMetersCommand(Meters, points, description);
        if (!cmd.ChangesAnything) return false;
        Session.Execute(cmd);
        return true;
    }

    /// <summary>可见的拍号点 (拍号行的关键帧区域)。</summary>
    public IReadOnlyList<MeterMarker> MeterMarkers()
    {
        var result = new List<MeterMarker>();
        int at = MeterPointAtPlayhead();
        var points = Meters.Points;
        for (int i = 0; i < points.Count; i++)
        {
            double x = MsToX(Rulers.ToMs(TimeRef.Beat(points[i].Beat)));
            if (!double.IsFinite(x) || x > ViewportWidth + 4) continue;
            // 左边看不见的点: 它的拍号一直到下一个点, 仍画文字 (贴在左边缘)
            if (x < -4 && i + 1 < points.Count && MsToX(Rulers.ToMs(TimeRef.Beat(points[i + 1].Beat))) < 40) continue;
            result.Add(new MeterMarker(i, x, points[i].Signature.ToString(), i == at, _selectedMeterBeats.Contains(points[i].Beat)));
        }
        return result;
    }

    /// <summary>拍号行上 <paramref name="x"/> 附近 (6 像素内) 的拍号点下标, 没有返回 -1。</summary>
    public int MeterMarkerAt(double x)
    {
        foreach (var m in MeterMarkers())
            if (Math.Abs(m.X - x) <= 6) return m.Index;
        return -1;
    }

    /// <summary>在拍号行上输入游标处的拍号。</summary>
    public void RequestMeterEdit() =>
        RequestPrompt(SignatureAtPlayhead.ToString(), "拍号 p/q (分母 1、2、4、8、16、32), 例如 3/4、6/8", t => TrySetMeterFromText(t));

    private void RequestPrompt(string text, string hint, Action<string> commit)
    {
        // 拍号行在音频行里: 折叠着时先展开 (输入框要盖在拍号行上)
        ExpandAudio();
        if (Rows.OfType<MeterRow>().FirstOrDefault() is not { } row) return;
        if (row.Top < ScrollY) ScrollTo(y: row.Top);
        else if (row.Bottom > ScrollY + ViewportHeight) ScrollTo(y: row.Bottom - ViewportHeight);
        PromptRequested?.Invoke(this, new TimelinePrompt(row, text, hint, commit));
    }

    // ================= N 连音 =================

    /// <summary>
    /// 把第 [<paramref name="firstBar"/>, <paramref name="endBar"/>) 小节变成 N 连音: 按拍号生成派生尺子 (拍号相同的连续小节一把),
    /// 每拍 (分母音符) 或每小节 <paramref name="n"/> 等分, 格数按拍号算好。已有完全相同的尺子时不重复生成。
    /// 生成的尺子参与吸附 (吸附时就能落在连音上)。可撤销。
    /// </summary>
    public bool MakeTuplet(long firstBar, long endBar, TupletMode mode, int n)
    {
        var rulers = BuildTupletRulers(firstBar, endBar, mode, n);
        if (rulers.Count == 0) return false;
        Session.Execute(new AddRulersCommand(Rulers, rulers, $"变成{TupletName(mode, n)}"));
        return true;
    }

    /// <summary>"变成 N 连音" 要生成的派生尺子 (不修改谱面)。</summary>
    public IReadOnlyList<Ruler> BuildTupletRulers(long firstBar, long endBar, TupletMode mode, int n)
    {
        var list = new List<Ruler>();
        if (n < 2 || n > 64 || firstBar < 0 || endBar <= firstBar || endBar - firstBar > 10_000) return list;
        var used = new HashSet<RulerId>();
        for (long i = firstBar; i < endBar;)
        {
            var bar = Meters.Bar(i);
            long j = i + 1;
            while (j < endBar && Meters.Bar(j).Signature == bar.Signature) j++;
            int bars = (int)(j - i);
            int beats = mode == TupletMode.PerPulse ? bars * bar.Signature.Numerator : bars;
            var start = TimeRef.Beat(bar.Start);
            var end = TimeRef.Beat(Meters.Bar(j).Start);
            bool exists = Rulers.Rulers.Any(r => !r.IsRoot && r.Domain == RulerDomain.Beat && r.Start == start && r.End == end
                                                 && r.Segments == n * beats);
            if (!exists)
            {
                list.Add(new Ruler
                {
                    Id = FreeRulerId(used),
                    Name = $"{TupletName(mode, n)} {BarRangeName(i, j)}",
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
    public long TupletSegments(long firstBar, long endBar, TupletMode mode, int n)
    {
        long total = 0;
        for (long i = Math.Max(0, firstBar); i < endBar && i - firstBar < 10_000; i++)
            total += mode == TupletMode.PerPulse ? (long)Meters.Bar(i).Signature.Numerator * n : n;
        return total;
    }

    private RulerId FreeRulerId(HashSet<RulerId> used)
    {
        for (int k = 1; ; k++)
        {
            var id = new RulerId("R" + k);
            if (!Rulers.Contains(id) && used.Add(id)) return id;
        }
    }

    private static string TupletName(TupletMode mode, int n) => mode == TupletMode.PerBar
        ? $"每小节 {n} 等分"
        : n switch { 3 => "三连音", 5 => "五连音", 6 => "六连音", 7 => "七连音", _ => $"{n} 连音" } + $" (每拍 {n} 等分)";

    private static string BarRangeName(long first, long end) =>
        end - first <= 1 ? $"第 {first + 1} 小节" : $"第 {first + 1}–{end} 小节";

    /// <summary>工作区覆盖的小节 [起, 止): 两端各取最近的小节线; 不足一小节返回 null。</summary>
    public (long First, long End)? WorkAreaBars()
    {
        var (ws, we) = WorkAreaMs;
        double bs = Meters.NearestBarLine(Rulers.ToLocal(RulerId.Beat, ws));
        double be = Meters.NearestBarLine(Rulers.ToLocal(RulerId.Beat, we));
        long first = Math.Max(0, Meters.BarAt(bs).Index), end = Meters.BarAt(be).Index;
        return end > first ? (first, end) : null;
    }

    /// <summary>包含第 <paramref name="beat"/> 拍的派生尺子 (拍域)。</summary>
    public IEnumerable<Ruler> DerivedRulersAt(double beat) =>
        Rulers.Rulers.Where(r => !r.IsRoot && r.Domain == RulerDomain.Beat
                                 && Math.Min(Rulers.ToBeat(r.Start), Rulers.ToBeat(r.End)) <= beat + 1e-9
                                 && Math.Max(Rulers.ToBeat(r.Start), Rulers.ToBeat(r.End)) >= beat - 1e-9);

    /// <summary>尺子不能删除的原因 (仍被使用), 能删除返回 null。</summary>
    public string? RulerRemovalBlocker(Ruler ruler)
    {
        if (Chart.ReferencedRulers().Contains(ruler.Id)) return "仍被关键帧或 note 使用";
        if (Rulers.GetDependents(ruler.Id).Count > 0) return "被其他尺子引用";
        return null;
    }

    public bool RemoveRuler(Ruler ruler)
    {
        if (ruler.IsRoot || !Rulers.Contains(ruler.Id) || RulerRemovalBlocker(ruler) is not null) return false;
        Session.Execute(new RemoveRulerCommand(Rulers, ruler, "删除连音尺"));
        return true;
    }

    /// <summary>可见的派生尺子 (时间尺和网格上画出来)。内部刻度间距小于 <see cref="MinGridPx"/> 时不给刻度。</summary>
    public IReadOnlyList<DerivedRulerView> DerivedRulerViews()
    {
        var result = new List<DerivedRulerView>();
        double msL = XToMs(-1), msR = XToMs(ViewportWidth + 1);
        foreach (var r in Rulers.Rulers)
        {
            if (r.IsRoot || !r.Visible) continue;
            double s = Rulers.ToMs(r.Start), e = Rulers.ToMs(r.End);
            if (!double.IsFinite(s) || !double.IsFinite(e)) continue;
            if (e < s) (s, e) = (e, s);
            if (e < msL || s > msR) continue;
            double x0 = MsToX(s), x1 = MsToX(e);
            var ticks = new List<double>();
            int n = r.Segments;
            if (n > 1 && (x1 - x0) / n >= MinGridPx)
            {
                double l0 = Rulers.ToLocal(r.Id, msL), l1 = Rulers.ToLocal(r.Id, msR);
                int k0 = Math.Max(1, (int)Math.Floor(Math.Min(l0, l1))), k1 = Math.Min(n - 1, (int)Math.Ceiling(Math.Max(l0, l1)));
                for (int k = k0; k <= k1; k++) ticks.Add(MsToX(Rulers.ToMs(new TimeRef(r.Id, k))));
            }
            result.Add(new DerivedRulerView(x0, x1, string.IsNullOrEmpty(r.Name) ? r.Id.Value : r.Name, ticks));
        }
        return result;
    }

    // ================= 菜单 =================

    /// <summary>拍尺 (时间尺下半) 右键: 针对指针处的小节。</summary>
    public IReadOnlyList<TimelineAction> RulerContextActions(double x) =>
        MeterActions(Rulers.ToLocal(RulerId.Beat, XToMs(x)));

    /// <summary>
    /// 拍号和连音的菜单项: 针对第 <paramref name="beat"/> 拍所在的小节 (拍尺右键处, 或拍号行右键时的游标处)。
    /// <paramref name="includeRemovePoint"/>: 列出"删除第 N 小节的拍号点" (拍号点自己的右键菜单已经有删除, 不重复)。
    /// </summary>
    public IReadOnlyList<TimelineAction> MeterActions(double beat, bool includeRemovePoint = true)
    {
        var list = new List<TimelineAction>();
        if (!double.IsFinite(beat)) return list;
        var bar = Meters.BarAt(beat);
        long index = bar.Index;
        bool valid = index >= 0;
        string barName = BarRangeName(index, index + 1);
        var current = bar.Signature;

        var signatures = CommonSignatures
            .Select(sig => new TimelineAction(sig.ToString(), () => SetMeterAtBar(index, sig), valid, sig == current))
            .ToList();
        signatures.Add(TimelineAction.Separator);
        signatures.Add(new("自定义…", () => RequestPrompt(current.ToString(), $"{barName}起的拍号 p/q (分母 1、2、4、8、16、32)",
            t => { if (TimeSignature.TryParse(t, out var s)) SetMeterAtBar(index, s); }), valid));
        list.Add(TimelineAction.Submenu($"{barName}起的拍号 (当前 {current})", signatures, valid));

        int pointIdx = Meters.IndexOfPointAt(bar.Start);
        if (includeRemovePoint) list.Add(new($"删除{barName}的拍号点", () => RemoveMeterPoint(pointIdx), pointIdx > 0));
        list.Add(TimelineAction.Separator);

        list.Add(TimelineAction.Submenu($"{barName}变成连音", TupletActions(index, index + 1), valid));
        if (WorkAreaBars() is var (a, b))
            list.Add(TimelineAction.Submenu($"工作区 ({BarRangeName(a, b)}) 变成连音", TupletActions(a, b)));
        else
            list.Add(new("工作区变成连音 (工作区不足一小节)", () => { }, false));

        foreach (var r in DerivedRulersAt(beat).ToList())
        {
            var blocker = RulerRemovalBlocker(r);
            list.Add(new($"删除连音尺「{(string.IsNullOrEmpty(r.Name) ? r.Id.Value : r.Name)}」" + (blocker is null ? "" : $" ({blocker})"),
                () => RemoveRuler(r), blocker is null));
        }
        return list;
    }

    /// <summary>"变成连音" 子菜单: 每拍 / 每小节 N 等分, 显示按拍号算好的格数。</summary>
    private List<TimelineAction> TupletActions(long first, long end)
    {
        var items = new List<TimelineAction>();
        foreach (int n in PulseTuplets)
            items.Add(new($"{TupletName(TupletMode.PerPulse, n)}, 共 {TupletSegments(first, end, TupletMode.PerPulse, n)} 格",
                () => MakeTuplet(first, end, TupletMode.PerPulse, n)));
        items.Add(new("每拍 N 等分…", () => RequestPrompt("3", "每拍 (拍号的分母音符) 几等分 (2~64)",
            t => { if (int.TryParse(t.Trim(), out int n)) MakeTuplet(first, end, TupletMode.PerPulse, n); })));
        items.Add(TimelineAction.Separator);
        foreach (int n in BarTuplets)
            items.Add(new($"{TupletName(TupletMode.PerBar, n)}, 共 {TupletSegments(first, end, TupletMode.PerBar, n)} 格",
                () => MakeTuplet(first, end, TupletMode.PerBar, n)));
        items.Add(new("每小节 N 等分…", () => RequestPrompt("3", "每小节几等分 (2~64)",
            t => { if (int.TryParse(t.Trim(), out int n)) MakeTuplet(first, end, TupletMode.PerBar, n); })));
        return items;
    }
}
