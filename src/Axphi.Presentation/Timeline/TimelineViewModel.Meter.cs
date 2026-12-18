using Axphi.Core.Editing;
using Axphi.Core.Timing;
using Axphi.Presentation.Timeline.Gestures;

namespace Axphi.Presentation.Timeline;

/// <summary>拍号行里一个拍号点的绘制数据。</summary>
public readonly record struct MeterMarker(int Index, double X, string Text, bool AtPlayhead, bool Selected = false);

/// <summary>
/// 一把派生尺子是显示尺的一段在视图里的样子 (绘制用): 这一段的起止 x、名称、这一段里可见的刻度 x (太密时为空)、颜色序号 (<see cref="RulerColors"/>)、
/// 尺子、这把尺子本身的两端 x (这一段的两端正好是尺子的端点时画成端点)。
/// </summary>
public sealed record DerivedRulerView(double X0, double X1, string Label, IReadOnlyList<double> Ticks, int ColorIndex = 0, RulerId Ruler = default,
    double RulerX0 = double.NaN, double RulerX1 = double.NaN);

/// <summary>请求视图在 <see cref="Row"/> 的数值位置显示输入框; <see cref="Hint"/> 是提示文字。</summary>
public sealed record TimelinePrompt(TimelineRow Row, string Text, string Hint, Action<string> Commit);

/// <summary>
/// 时间线: 拍号 (拍号行、拍尺右键菜单) 和"把这段变成 N 连音"的菜单 (生成派生尺子见 <see cref="RulerService.MakeTuplet"/>)。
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

    /// <summary>时间线用的拍号表: 平时是谱面的; 拖动 BPM 关键帧时是按冻结的尺子 (<see cref="Rulers"/>) 解析的副本。</summary>
    public MeterMap Meters => Grid.Meters;

    private double PlayheadBeatValue => Rulers.ToLocal(RulerId.Beat, Playhead.Ms);

    /// <summary>游标处的拍号。</summary>
    public TimeSignature SignatureAtPlayhead => Meters.SignatureAt(PlayheadBeatValue);

    // ================= 拍号点 =================


    /// <summary>选中的拍号点 (见 <see cref="SelectionService.MeterPoints"/>) 所在的拍, 按拍排序。</summary>
    public IReadOnlyCollection<double> SelectedMeterBeats =>
        Meters.Points.Select((p, i) => (p, i)).Where(x => Selection.MeterPoints.Contains(x.p.Time)).Select(x => Meters.BeatOf(x.i)).ToList();

    /// <summary>能删除的选中拍号点的下标 (第 0 拍的是全曲的基础拍号, 不能删除, 同轨道头的 ◆)。</summary>
    private List<int> DeletableSelectedMeters()
    {
        var list = new List<int>();
        var points = Meters.Points;
        for (int i = 1; i < points.Count; i++)
            if (Selection.MeterPoints.Contains(points[i].Time)) list.Add(i);
        return list;
    }

    /// <summary>拍号点在时间线上的时刻 (毫秒)。</summary>
    internal double MeterMs(int index) => Rulers.ToMs(Meters.Points[index].Time);

    /// <summary>
    /// 按下拍号点: 同关键帧 (Ctrl 切换, Shift 加选; 否则没选中时只选它, 已选中时保持, 松开时没拖动才只选它);
    /// 不加修饰键时游标移到它上面 (轨道头的数值就改它); 双击输入拍号。之后可以拖动 (第 0 拍的不能拖, 见 <see cref="MeterDragGesture"/>)。
    /// </summary>
    private void PressMeterPoint(int index, double x, double y, bool toggle, bool add, int clickCount)
    {
        var time = Meters.Points[index].Time;
        if (toggle)
        {
            if (!Selection.MeterSet.Remove(time)) Selection.MeterSet.Add(time);
            Selection.NotifyChanged();
            return;
        }
        bool wasSelected = Selection.MeterPoints.Contains(time);
        if (!add && !wasSelected)
        {
            Selection.KeyframeSet.Clear();
            Selection.MeterSet.Clear();
        }
        Selection.MeterSet.Add(time);
        Selection.NotifyChanged();
        if (!add)
        {
            Playhead.Ms = Grid.ClampTime(MeterMs(index));
            if (clickCount >= 2)
            {
                SelectOnlyMeter(time);
                RequestMeterEdit();
                return;
            }
        }
        StartGesture(new MeterDragGesture(this, index, collapseOnClick: !add && wasSelected, movePlayhead: !add, x, y));
    }

    /// <summary>只选中时刻为 <paramref name="time"/> 的拍号点。</summary>
    internal void SelectOnlyMeter(TimeRef time)
    {
        if (Selection.Keyframes.Count == 0 && Selection.MeterPoints.Count == 1 && Selection.MeterPoints.Contains(time)) return;
        Selection.KeyframeSet.Clear();
        Selection.MeterSet.Clear();
        Selection.MeterSet.Add(time);
        Selection.NotifyChanged();
    }

    // ---------------- 拖动拍号点 (见 MeterDragGesture) ----------------

    /// <summary>
    /// 不在最小单位 (1/32 拍) 上的小节线 (第 0 拍到合成结尾, 最多 4096 条)。拍号点放在连音尺的刻度或自由位置上之后, 后面的小节线不在网格上,
    /// 把它们加进吸附目标, 关键帧、note 才吸得上小节的开头。拍号点本身已经是吸附目标, 不重复。
    /// </summary>
    internal List<TimeRef> OffGridBarLines()
    {
        var list = new List<TimeRef>();
        if (!Meters.HasChanges) return list;
        double end = Rulers.ToBeat(Chart.Duration);
        if (!double.IsFinite(end)) return list;
        int scanned = 0;
        foreach (var bar in Meters.Bars(0, end))
        {
            if (list.Count >= 4096 || ++scanned > 100_000) break;
            double units = bar.Start * MeterMap.UnitsPerBeat;
            if (bar.Start > 0 && Math.Abs(units - Math.Round(units)) > 1e-6 && Meters.IndexOfPointAt(bar.Start) < 0)
                list.Add(TimeRef.Beat(bar.Start));
        }
        return list;
    }

    /// <summary>
    /// 拍号点的右键菜单 (指针在拍号行的拍号点上时; 否则返回 null, 用 <see cref="GraphContextActions"/>):
    /// 选中这个拍号点 (没选中时只选它), 只列出拍号相关的项: 删除选中的拍号点、拍号、连音 (没有图层菜单)。
    /// 删除只删拍号点, 不会删掉同时选中的图层; 第 0 拍的拍号点不能删除 (菜单项禁用)。
    /// </summary>
    public IReadOnlyList<TimelineAction>? MeterPointContextActions(double x, double y)
    {
        if (RowAtY(y) is not MeterRow || MeterMarkerAt(x) is not (>= 0 and var index)) return null;
        var time = Meters.Points[index].Time;
        if (!Selection.MeterPoints.Contains(time)) SelectOnlyMeter(time);
        int deletable = DeletableSelectedMeters().Count;
        string header = deletable > 1 ? $"删除 {deletable} 个拍号点"
            : deletable == 0 && index == 0 ? "删除拍号点 (第 0 拍的基础拍号不能删除)"
            : "删除拍号点";
        var list = new List<TimelineAction>
        {
            new(header, () => DeleteSelectedMeters(), deletable > 0),
            TimelineAction.Separator,
        };
        list.AddRange(MeterActions(Meters.BeatOf(index), includeRemovePoint: false));
        return list;
    }

    /// <summary>
    /// 删除选中的拍号点 (第 0 拍的除外; 一步撤销), 不动关键帧和图层。返回是否删除了。
    /// 删掉的拍号点前面那个拍号一直延续下去; 后面的拍号点保持小节号和小节内的位置 (跟着小节移动)。
    /// </summary>
    public bool DeleteSelectedMeters()
    {
        var meters = DeletableSelectedMeters();
        if (meters.Count == 0) return false;
        Session.Execute(new SetMetersCommand(Meters, Meters.Without(meters), "删除拍号点"));
        Selection.MeterSet.Clear();
        Selection.NotifyChanged();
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
            list.Add(new(at == 0 ? "在下一小节添加拍号点" : "在游标处添加拍号点", ToggleMeterAtPlayhead));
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
            if (Math.Abs(MeterMs(i) - Playhead.Ms) <= tol) return i;
        return -1;
    }

    /// <summary>
    /// 在游标处设置拍号 (同 BPM 图层改数值): 还没有别的拍号点时改第 0 拍的 (全曲); 游标在拍号点上时改它;
    /// 否则在游标处 (同关键帧, 见 <see cref="TimeGrid.PlayheadTimeRef"/>) 加一个拍号点 —— 游标在小节中间时, 这一小节在这里被截短。
    /// </summary>
    public bool SetMeterAtPlayhead(TimeSignature signature)
    {
        int idx = MeterPointAtPlayhead();
        var time = idx >= 0 ? Meters.Points[idx].Time
            : !Meters.HasChanges ? TimeRef.Beat(0)
            : Grid.PlayheadTimeRef();
        if (!(Rulers.ToBeat(time) > MeterMap.Epsilon)) time = TimeRef.Beat(0);
        var moved = new Dictionary<MeterPoint, MeterPoint>();
        return ApplyMeters(Meters.With(time, signature, moved), "设置拍号", moved);
    }

    /// <summary>从第 <paramref name="bar"/> 小节 (0 起) 的小节线起使用 <paramref name="signature"/>。</summary>
    public bool SetMeterAtBar(long bar, TimeSignature signature)
    {
        if (bar < 0) return false;
        var moved = new Dictionary<MeterPoint, MeterPoint>();
        return ApplyMeters(Meters.With(Meters.Bar(bar).Start, signature, moved), $"设置拍号 ({RulerNames.BarRange(bar, bar + 1)}起)", moved);
    }

    /// <summary>删除第 <paramref name="index"/> 个拍号点 (第 0 拍的恢复成 4/4)。</summary>
    public bool RemoveMeterPoint(int index)
    {
        if (index < 0 || index >= Meters.Points.Count) return false;
        var moved = new Dictionary<MeterPoint, MeterPoint>();
        return ApplyMeters(Meters.Without(index, moved), "删除拍号点", moved);
    }

    /// <summary>
    /// 轨道头的 ◇ (同 BPM 行的 ◇ 添加 / 删除关键帧): 游标在拍号点上时删掉它;
    /// 否则在游标处 (同关键帧, 落在游标所在的尺子刻度上, 不再取到小节线) 加一个拍号点, 沿用那里生效的拍号 (加上之后再改拍号);
    /// 游标在小节中间时, 这一小节在这里被截短。
    /// 第 0 拍的基础拍号不能删除: 游标在它上面时加在下一条小节线上。新的拍号点被选中, 游标移到它上面: 再按一次 ◇ 就删掉它。
    /// </summary>
    public void ToggleMeterAtPlayhead()
    {
        int idx = MeterPointAtPlayhead();
        if (idx > 0)
        {
            RemoveMeterPoint(idx);
            return;
        }
        if (!double.IsFinite(PlayheadBeatValue)) return;
        // 第 0 拍的基础拍号不能删除: 游标在它上面时加在下一条小节线上
        var time = idx == 0 ? TimeRef.Beat(Meters.BarAt(0).End) : Grid.PlayheadTimeRef();
        double beat = Rulers.ToBeat(time);
        if (!(beat > MeterMap.Epsilon))
        {
            time = TimeRef.Beat(Meters.BarAt(0).End);
            beat = Rulers.ToBeat(time);
        }
        int existing = Meters.IndexOfPointAt(beat);
        if (existing < 0) ApplyMeters(Meters.With(time, Meters.SignatureAt(beat)), "添加拍号点"); // 新的拍号点被选中 (只选它), 不用跟踪别的
        else time = Meters.Points[existing].Time;
        SelectOnlyMeter(time);
        Playhead.Ms = Grid.ClampTime(Rulers.ToMs(time));
        EnsurePlayheadVisible();
    }

    public bool TrySetMeterFromText(string text) =>
        TimeSignature.TryParse(text, out var sig) && SetMeterAtPlayhead(sig);

    /// <summary>跳到上/下一个拍号点。</summary>
    public void JumpMeter(int dir)
    {
        double cur = Playhead.Ms;
        var times = Enumerable.Range(0, Meters.Points.Count).Select(MeterMs).Where(double.IsFinite).Order().ToList();
        double? target = dir > 0
            ? times.Where(t => t > cur + 0.5).Cast<double?>().FirstOrDefault()
            : times.Where(t => t < cur - 0.5).Cast<double?>().LastOrDefault();
        if (target is { } t2)
        {
            Playhead.Ms = Grid.ClampTime(t2);
            EnsurePlayheadVisible();
        }
    }

    /// <summary>修改拍号表 (一步撤销); 选中的拍号点跟着移动时选择也跟着 (<paramref name="moved"/>: 旧 → 新)。</summary>
    private bool ApplyMeters(IEnumerable<MeterPoint> points, string description, IReadOnlyDictionary<MeterPoint, MeterPoint>? moved = null)
    {
        var cmd = new SetMetersCommand(Meters, points, description);
        if (!cmd.ChangesAnything) return false;
        // 先记下 (执行后会清掉指向已不存在的拍号点的选择)
        var follow = moved?.Where(m => Selection.MeterPoints.Contains(m.Key.Time)).ToList() ?? [];
        Session.Execute(cmd);
        if (follow.Count > 0)
        {
            foreach (var (from, _) in follow) Selection.MeterSet.Remove(from.Time);
            foreach (var (_, to) in follow) Selection.MeterSet.Add(to.Time);
            Selection.NotifyChanged();
        }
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
            double x = MsToX(MeterMs(i));
            if (!double.IsFinite(x) || x > ViewportWidth + 4) continue;
            // 左边看不见的点: 它的拍号一直到下一个点, 仍画文字 (贴在左边缘)
            if (x < -4 && i + 1 < points.Count && MsToX(MeterMs(i + 1)) < 40) continue;
            result.Add(new MeterMarker(i, x, points[i].Signature.ToString(), i == at, Selection.MeterPoints.Contains(points[i].Time)));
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

    // ---------------- 悬停提示 ----------------

    /// <summary>
    /// 一个小节的说明, 例如 "第 5 小节 · 4/4 · 4 拍"; 被截短的: "第 5 小节 · 4/4 · 被截短, 只有 2.5 拍 (完整一小节 4 拍; 第 6 小节起是新的拍号点)"。
    /// </summary>
    public string DescribeBar(MeterBar bar)
    {
        string head = $"{RulerNames.BarRange(bar.Index, bar.Index + 1)} · {bar.Signature}";
        if (!bar.IsTruncated) return $"{head} · {BarLength(bar.Signature.BarBeats, bar.Signature)}";
        return $"{head} · 被截短, 只有 {BarLength(bar.Length, bar.Signature)} (完整一小节 {TimeFormat.Number(bar.Signature.BarBeats)} 拍; "
               + $"{RulerNames.BarRange(bar.Index + 1, bar.Index + 2)}起是新的拍号点)";
    }

    /// <summary>
    /// 小节长度的说法: 按拍 (四分音符, 同时间线上其他地方的"拍"), 分母不是 4 时再按分母音符数一遍,
    /// 例如 "2.5 拍"、"1.5 拍 (3 个 8 分音符)"。
    /// </summary>
    private static string BarLength(double beats, TimeSignature sig) => sig.Denominator == 4
        ? $"{TimeFormat.Number(beats)} 拍"
        : $"{TimeFormat.Number(beats)} 拍 ({TimeFormat.Number(beats / sig.PulseBeats)} 个 {sig.Denominator} 分音符)";

    /// <summary>拍尺 (时间尺下半) 的悬停提示: 指针处的小节 (被截短的小节写出它有几拍)。</summary>
    public string? BeatRulerTooltip(double x)
    {
        double beat = Rulers.ToLocal(RulerId.Beat, XToMs(x));
        if (!double.IsFinite(beat)) return null;
        return DescribeBar(Meters.BarAt(beat)) + "\n右键: 这一小节起的拍号、变成连音";
    }

    /// <summary>
    /// 拍号行的悬停提示: 拍号点上是它从第几小节起 (前一小节被它截短时写出来) 和操作说明; 空白处是指针处的小节。
    /// </summary>
    public string? MeterRowTooltip(double x)
    {
        if (MeterMarkerAt(x) is >= 0 and var index)
        {
            var p = Meters.Points[index];
            long bar = Meters.StartBarOf(index);
            string tip = $"{RulerNames.BarRange(bar, bar + 1)}起 {p.Signature} (位置 {TimeFormat.Number(Math.Round(Meters.BeatOf(index), 4))} 拍)";
            if (index > 0 && Meters.Bar(bar - 1) is { IsTruncated: true } prev)
                tip += $"\n前一小节 ({RulerNames.BarRange(prev.Index, prev.Index + 1)}) 被截短, 只有 {BarLength(prev.Length, prev.Signature)}";
            return tip + (index == 0 ? "\n全曲的基础拍号 (不能移动、删除); 双击输入拍号" : "\n拖动移动 (同关键帧, 吸附看工具条的\"吸附\"); 双击输入拍号");
        }
        double beat = Rulers.ToLocal(RulerId.Beat, XToMs(x));
        return double.IsFinite(beat) ? DescribeBar(Meters.BarAt(beat)) : null;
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
        Host?.ShowPrompt(new TimelinePrompt(row, text, hint, commit));
    }

    // ================= N 连音 =================

    /// <summary>工作区覆盖的小节 [起, 止): 两端各取最近的小节线; 不足一小节返回 null。</summary>
    public (long First, long End)? WorkAreaBars()
    {
        var (ws, we) = WorkAreaMs;
        double bs = Meters.NearestBarLine(Rulers.ToLocal(RulerId.Beat, ws));
        double be = Meters.NearestBarLine(Rulers.ToLocal(RulerId.Beat, we));
        long first = Math.Max(0, Meters.BarAt(bs).Index), end = Meters.BarAt(be).Index;
        return end > first ? (first, end) : null;
    }

    /// <summary>
    /// 可见的派生尺子的显示段 (时间尺和网格上画出来): 一把尺子是显示尺的每一段一项 (见 <see cref="DisplayRulerMap"/>; 被盖住的部分不画),
    /// 起止 x 是这一段的两端。刻度只取这一段里的 (不含尺子本身的两端, 它们画成端点); 刻度间距小于 <see cref="MinGridPx"/> 时不给刻度。
    /// </summary>
    public IReadOnlyList<DerivedRulerView> DerivedRulerViews()
    {
        var result = new List<DerivedRulerView>();
        double msL = XToMs(-1), msR = XToMs(ViewportWidth + 1);
        var display = Grid.DisplayRulers;
        foreach (var span in display.Spans)
        {
            if (span.Ruler.IsRoot || span.EndMs < msL || span.StartMs > msR || Rulers.Find(span.Ruler) is not { } r) continue;
            double s = Rulers.ToMs(r.Start), e = Rulers.ToMs(r.End);
            if (e < s) (s, e) = (e, s);
            var ticks = new List<double>();
            double n = Rulers.MaxLocal(r.Id); // 自由尺: 整毫秒
            if (n > 0 && (MsToX(e) - MsToX(s)) / n >= MinGridPx && display.TicksIn(span, msL, msR, 1) is { } list)
                ticks.AddRange(list.Where(t => t.Time.Local > 0 && t.Time.Local < n).Select(t => MsToX(t.Ms))); // 尺子的两端画成端点
            result.Add(new DerivedRulerView(MsToX(span.StartMs), MsToX(span.EndMs), RulerNames.Display(r), ticks,
                RulerColors.IndexOf(r.Id), r.Id, MsToX(s), MsToX(e)));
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
        string barName = RulerNames.BarRange(index, index + 1);
        var current = bar.Signature;
        // 被截短的小节: 先说明一下 (拍号、连音都针对这个短小节)
        if (bar.IsTruncated)
        {
            list.Add(new($"{barName}被截短, 只有 {BarLength(bar.Length, bar.Signature)} (下一个拍号点在小节中间)", () => { }, false));
            list.Add(TimelineAction.Separator);
        }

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
            list.Add(TimelineAction.Submenu($"工作区 ({RulerNames.BarRange(a, b)}) 变成连音", TupletActions(a, b)));
        else
            list.Add(new("工作区变成连音 (工作区不足一小节)", () => { }, false));

        foreach (var r in RulerService.DerivedRulersAt(beat).ToList())
        {
            var plan = RulerService.PlanDelete(r);
            int others = plan is null ? 0 : plan.Rulers.Count - 1;
            list.Add(new($"删除连音尺「{RulerNames.Display(r)}」" + (others > 0 ? $" (连同挂在它上面的 {others} 把, 先确认)" : ""), () =>
            {
                Selection.SelectRuler(r.Id);
                RulerService.RequestDelete(r);
            }, plan is not null));
        }
        return list;
    }

    /// <summary>"变成连音" 子菜单: 每拍 / 每小节 N 等分, 显示按拍号算好的格数。</summary>
    private List<TimelineAction> TupletActions(long first, long end)
    {
        var items = new List<TimelineAction>();
        foreach (int n in PulseTuplets)
            items.Add(new($"{RulerNames.Tuplet(TupletMode.PerPulse, n)}, 共 {RulerService.TupletSegments(first, end, TupletMode.PerPulse, n)} 格",
                () => RulerService.MakeTuplet(first, end, TupletMode.PerPulse, n)));
        items.Add(new("每拍 N 等分…", () => RequestPrompt("3", "每拍 (拍号的分母音符) 几等分 (2~64)",
            t => { if (int.TryParse(t.Trim(), out int n)) RulerService.MakeTuplet(first, end, TupletMode.PerPulse, n); })));
        items.Add(TimelineAction.Separator);
        foreach (int n in BarTuplets)
            items.Add(new($"{RulerNames.Tuplet(TupletMode.PerBar, n)}, 共 {RulerService.TupletSegments(first, end, TupletMode.PerBar, n)} 格",
                () => RulerService.MakeTuplet(first, end, TupletMode.PerBar, n)));
        items.Add(new("每小节 N 等分…", () => RequestPrompt("3", "每小节几等分 (2~64)",
            t => { if (int.TryParse(t.Trim(), out int n)) RulerService.MakeTuplet(first, end, TupletMode.PerBar, n); })));
        return items;
    }
}
