using System.Globalization;
using Axphi.Core.Animation;
using Axphi.Core.Animation.Expressions;
using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.Timing;
using Axphi.Presentation.Easings;
using Axphi.Presentation.Input;
using Axphi.Presentation.Timeline.Gestures;

namespace Axphi.Presentation.Timeline;

/// <summary>BPM 行连接条上命中的部位: 条身, 或中间写着等分数 N 的数字。</summary>
public enum BpmRampZone
{
    Body,
    Number,
}

/// <summary>BPM 行连接条的命中结果。</summary>
public readonly record struct BpmRampHit(TempoRamp Ramp, BpmRampZone Zone);

/// <summary>
/// BPM 行上一根连接条 (绘制用, 视图坐标): 横向 [<see cref="X0"/>, <see cref="X1"/>] (两个关键帧之间), 竖向 [<see cref="Top"/>, Top + <see cref="Height"/>]。
/// 中间的数字 <see cref="Label"/> (等分数 N) 占 [<see cref="LabelX"/>, LabelX + <see cref="LabelWidth"/>], 放不下时 <see cref="ShowLabel"/> 为 false。
/// <see cref="Ticks"/> 是生成的等分尺在条上的刻度 (等分点, 不含两端; 太密时为空)。
/// </summary>
public sealed record BpmRampBar(TempoRamp Ramp, double X0, double X1, double Top, double Height, string Label, double LabelX, double LabelWidth,
    bool ShowLabel, IReadOnlyList<double> Ticks, bool Hovered, bool Active);

/// <summary>
/// 悬停在连接条上 (或正在改采样方式) 时浮出的小图: 矩形 (<see cref="X"/>, <see cref="Y"/>, <see cref="Width"/>, <see cref="Height"/>, 视图坐标),
/// 里面两条曲线, 横轴是这一段的进度 (按拍或按秒, 0~1), 纵轴 BPM (范围 [<see cref="MinBpm"/>, <see cref="MaxBpm"/>]):
/// <see cref="Curve"/> 是精确的缓动曲线, <see cref="Steps"/> 是实际生效的阶梯 (每份一个值, 画在上层)。
/// 顶上一行: 左边 <see cref="StepsText"/> ("16 等分"), 右边 <see cref="SamplingText"/> (采样方式, 如 "积分相等")。
/// </summary>
public sealed record BpmRampPopup(TempoRamp Ramp, double X, double Y, double Width, double Height, double MinBpm, double MaxBpm,
    IReadOnlyList<(double U, double Bpm)> Curve, IReadOnlyList<double> Steps, string StepsText, string SamplingText);

/// <summary>请求视图在连接条的数字上显示输入框 (改等分数 N): 数字的位置 (视图坐标) 和当前值。</summary>
public sealed record BpmStepsEdit(TempoKeyframe From, double X, double Y, double Width, double Height, string Text);

/// <summary>
/// 时间线: BPM 曲线 (见 <see cref="TempoCurve"/>)。缓动不是定格的 BPM 关键帧和下一个 BPM 关键帧之间, BPM 行上画一根连接条,
/// 中间的数字是等分数 N (单击数字输入; 输入框里数字键输入、上下方向键 ±1)。悬停在条上时上方浮出小图: 精确曲线和实际生效的阶梯。
/// 右键条: 采样方式 (积分相等 / 下和 ↔ 上和…)、等分数、去掉曲线; "下和 ↔ 上和…" 和双击条身打开采样方式编辑框 (视图里的滑条),
/// 拖动滑条时小图跟着变, 松开是一步撤销。每次修改都是一步撤销。
/// <para>生成的等分尺 (等分点) 由 BPM 曲线直接得出, 不是独立的尺子对象: 画在 BPM 连接条上和尺子道最下面一排 (淡色),
/// 显示优先级最低 (关键帧区域的网格里不画, 被母尺盖住), 也不是吸附目标。</para>
/// </summary>
public sealed partial class TimelineViewModel
{
    /// <summary>连接条的高度 (像素)。</summary>
    public const double BpmRampBarHeight = 10;

    /// <summary>浮出小图的大小 (像素)。</summary>
    public const double BpmRampPopupWidth = 280, BpmRampPopupHeight = 280; // 正方形

    /// <summary>
    /// 关键帧区域上方还能画浮出小图的高度 (像素, 时间尺和尺子道): 小图画在盖住这些区域的一层上, BPM 行靠近顶部时也能放在它上方。
    /// 视图按布局设置; 默认 0 (只用关键帧区域)。
    /// </summary>
    public double PopupHeadroom { get; set; }

    /// <summary>条上生成的等分尺刻度的最小间距 (像素), 再密就不画刻度。</summary>
    public const double BpmRampMinTickPx = 3;

    private TempoKeyframe? _rampHover;
    private TempoKeyframe? _rampEditor;

    private PropertyRow? BpmRow => Rows.OfType<PropertyRow>().FirstOrDefault(r => ReferenceEquals(r.Property, Chart.TempoProperty));

    /// <summary>从 <paramref name="key"/> 开始的曲线段 (关键帧已不在了、或已不是曲线时为 null)。</summary>
    private TempoRamp? RampOf(TempoKeyframe? key) => key is null ? null : Chart.Tempo.RampFrom(key);

    // ================= 绘制 =================

    /// <summary>BPM 行里可见的连接条 (BPM 行不可见时为空)。</summary>
    public IReadOnlyList<BpmRampBar> BpmRampBars()
    {
        var result = new List<BpmRampBar>();
        if (BpmRow is not { } row) return result;
        double cy = row.Top - ScrollY + row.Height / 2;
        if (cy < -row.Height || cy > ViewportHeight + row.Height) return result;
        var active = RampOf(BlendDrag?.Key) ?? RampOf(_rampEditor);
        foreach (var ramp in Chart.Tempo.Ramps)
        {
            double x0 = MsToX(RampBoundaryMs(ramp, 0)), x1 = MsToX(RampBoundaryMs(ramp, ramp.Steps));
            if (!double.IsFinite(x0) || !double.IsFinite(x1) || x1 < -2 || x0 > ViewportWidth + 2) continue;
            string label = ramp.Steps.ToString(CultureInfo.InvariantCulture);
            double lw = MeasureText(label, 10) + 8;
            double lx = (x0 + x1) / 2 - lw / 2;
            bool show = x1 - x0 >= lw + 16;
            result.Add(new BpmRampBar(ramp, x0, x1, cy - BpmRampBarHeight / 2, BpmRampBarHeight, label, lx, lw, show, RampTicks(ramp),
                ReferenceEquals(ramp.From, _rampHover), active is not null && ReferenceEquals(ramp.From, active.From)));
        }
        return result;
    }

    /// <summary>生成的等分尺在视图里的刻度 (等分点, 不含两端, 只取可见的); 任意两格相距不到 <see cref="BpmRampMinTickPx"/> 时不画 (为空)。</summary>
    private List<double> RampTicks(TempoRamp ramp)
    {
        var ticks = new List<double>();
        var bounds = Enumerable.Range(0, ramp.Steps + 1).Select(i => RampBoundaryMs(ramp, i)).ToArray();
        for (int i = 0; i < ramp.Steps; i++)
            if (!((bounds[i + 1] - bounds[i]) * PxPerMs >= BpmRampMinTickPx)) return ticks;
        for (int i = 1; i < ramp.Steps; i++)
        {
            double tx = MsToX(bounds[i]);
            if (tx >= -1 && tx <= ViewportWidth + 1) ticks.Add(tx);
        }
        return ticks;
    }

    /// <summary>
    /// 曲线段第 <paramref name="i"/> 个等分点 (0 和 N 是两端) 在时间线上的毫秒。
    /// 拖动 BPM 关键帧时 (网格冻结, 见 <see cref="TimeGrid.UseSnapshot"/>) 按冻结的网格换算: 两端在两个关键帧画出来的位置上,
    /// 等分点在它的拍在冻结网格上的位置 (和拍线对得上), 这样连接条跟着被拖的关键帧伸缩, 别处不动。
    /// </summary>
    private double RampBoundaryMs(TempoRamp ramp, int i)
    {
        if (!IsTempoFrozen) return ramp.BoundaryMs[i];
        if (i == 0) return Rulers.ToMs(ramp.From.Time);
        if (i == ramp.Steps) return Rulers.ToMs(ramp.To.Time);
        double beat = ramp.BoundaryBeat(i);
        double a = Rulers.ToMs(ramp.From.Time), b = Rulers.ToMs(ramp.To.Time);
        if (ramp.Basis == TempoBasis.Seconds) return a + (b - a) * i / ramp.Steps;
        return Math.Clamp(Rulers.ToMs(TimeRef.Beat(beat)), Math.Min(a, b), Math.Max(a, b));
    }

    /// <summary>命中的连接条: 在数字上是 <see cref="BpmRampZone.Number"/>, 否则条身。关键帧优先 (调用方先判断关键帧)。</summary>
    public BpmRampHit? HitTestBpmRamp(double x, double y)
    {
        foreach (var bar in BpmRampBars())
        {
            if (y < bar.Top - 2 || y > bar.Top + bar.Height + 2 || x < bar.X0 || x > bar.X1) continue;
            bool number = bar.ShowLabel && x >= bar.LabelX && x <= bar.LabelX + bar.LabelWidth;
            return new BpmRampHit(bar.Ramp, number ? BpmRampZone.Number : BpmRampZone.Body);
        }
        return null;
    }

    /// <summary>指针移动 (没有在拖动时): 更新悬停的连接条, 变了就重绘 (浮出小图)。</summary>
    public void UpdateBpmRampHover(double x, double y)
    {
        var hit = HitTestKeyframe(x, y) is null ? HitTestBpmRamp(x, y) : null;
        var key = hit?.Ramp.From;
        if (ReferenceEquals(key, _rampHover)) return;
        _rampHover = key;
        Invalidate();
    }

    /// <summary>指针离开关键帧区域。</summary>
    public void ClearBpmRampHover()
    {
        if (_rampHover is null) return;
        _rampHover = null;
        Invalidate();
    }

    /// <summary>正在悬停的连接条 (起点关键帧); 没有时为 null。</summary>
    public TempoKeyframe? HoveredBpmRamp => RampOf(_rampHover)?.From;

    /// <summary>连接条的悬停提示。</summary>
    public string? BpmRampTooltip(double x, double y)
    {
        if (HitTestBpmRamp(x, y) is not { } hit) return null;
        var r = hit.Ramp;
        double ms = XToMs(x);
        var info = $"{BasisName(r)} · 曲线 {BpmText(Chart.Tempo.CurveAtMs(ms))} · 实际 {BpmText(Chart.Tempo.BpmAtMs(ms))} BPM";
        if (r.Warning != null) info = "⚠ " + r.Warning + "\n" + info;
        return info + "\n" + (hit.Zone == BpmRampZone.Number
            ? $"等分数 {r.Steps}: 单击输入 ({TempoCurve.MinSteps}~{TempoCurve.MaxSteps}), 输入框里上下方向键 ±1"
            : $"BPM 曲线 {BpmText(r.From.Bpm)} → {BpmText(r.To.Bpm)}, {r.Steps} 等分, {SamplingName(r.From.Blend)}\n右键选择按拍或按秒、采样方式、等分数，双击修改采样方式");
    }

    private static string BasisName(TempoRamp r) => r.Warning != null ? "暂按秒" : r.Basis == TempoBasis.Seconds ? "按秒" : "按拍";

    private static string BpmText(double bpm) => TimeFormat.Number(Math.Round(bpm, 3));

    /// <summary>采样方式的名称: "积分相等" 或 "下和 ↔ 上和 35%"。</summary>
    public static string SamplingName(double? blend) =>
        blend is { } b ? $"下和 ↔ 上和 {Math.Round(b * 100).ToString(CultureInfo.InvariantCulture)}%" : "积分相等";

    /// <summary>
    /// 浮出的小图: 正在拖动采样滑条或编辑框开着时是那一段, 否则是悬停的连接条。居中在两个关键帧中间, 放在 BPM 行上方
    /// (可以伸到时间尺、尺子道上, 见 <see cref="PopupHeadroom"/>; 还放不下时放在下方), 左右不超出视口。没有时为 null。
    /// 坐标相对关键帧区域 (Y 可以是负的)。
    /// </summary>
    public BpmRampPopup? BpmRampPopupView()
    {
        var ramp = RampOf(BlendDrag?.Key) ?? RampOf(_rampEditor) ?? RampOf(_rampHover);
        if (ramp is null || BpmRow is not { } row) return null;
        double w = BpmRampPopupWidth, h = BpmRampPopupHeight;
        double cx = (MsToX(RampBoundaryMs(ramp, 0)) + MsToX(RampBoundaryMs(ramp, ramp.Steps))) / 2;
        double x = Math.Clamp(cx - w / 2, 2, Math.Max(2, ViewportWidth - w - 2));
        double rowTop = row.Top - ScrollY;
        double y = rowTop - 4 - h;
        if (y < 2 - PopupHeadroom) y = rowTop + row.Height + 4;

        const int samples = 160;
        var curve = new (double U, double Bpm)[samples + 1];
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        for (int i = 0; i <= samples; i++)
        {
            double u = (double)i / samples;
            double v = ramp.CurveBpm(u);
            curve[i] = (u, v);
            min = Math.Min(min, v);
            max = Math.Max(max, v);
        }
        // 阶梯和关键帧共用纵轴
        foreach (double v in ramp.Values.Append(ramp.From.Bpm).Append(ramp.To.Bpm))
        {
            min = Math.Min(min, v);
            max = Math.Max(max, v);
        }
        if (max - min < 1e-9)
        {
            min -= 1;
            max += 1;
        }
        return new BpmRampPopup(ramp, x, y, w, h, min, max, curve, ramp.Values,
            $"{BasisName(ramp)} · {ramp.Steps} 等分", SamplingName(ramp.From.Blend));
    }

    // ================= 修改 =================

    /// <summary>把起点关键帧 <paramref name="start"/> 换成 <paramref name="changed"/> (一步撤销), 跟踪悬停、编辑中的引用 (选择自动跟着换, 见 SelectionService)。返回新关键帧。</summary>
    internal TempoKeyframe? ReplaceTempoKeyframe(TempoKeyframe start, TempoKeyframe changed, string description, string? mergeKey = null)
    {
        if (Chart.Tempo.IndexOf(start) < 0) return null;
        if (changed.SameCurve(start) && changed.Bpm == start.Bpm && changed.Time == start.Time) return start;
        // 先把引用换成新关键帧再执行
        if (ReferenceEquals(_rampHover, start)) _rampHover = changed;
        if (ReferenceEquals(_rampEditor, start)) _rampEditor = changed;
        if (BlendDrag is { } blend && ReferenceEquals(blend.Key, start)) blend.Key = changed;
        bool selected = Selection.IsSelected(new KeyframeRef(Chart.TempoProperty, start));
        Session.Execute(new KeyframesCommand(description, [new KeyframeChange(Chart.TempoProperty, start, changed)], mergeKey));
        if (selected) Selection.NotifyChanged();
        Invalidate();
        return changed;
    }

    /// <summary>改等分数 (限制在 2~256)。一步撤销; 返回新的起点关键帧 (没有变化时是原来的, 关键帧不在了时为 null)。</summary>
    public TempoKeyframe? SetBpmRampSteps(TempoKeyframe start, int steps) =>
        ReplaceTempoKeyframe(start, start with { Steps = steps }, "修改 BPM 曲线等分数");

    /// <summary>输入的等分数 (整数, 超出范围的限制到 2~256)。返回是否是有效的数。</summary>
    public bool TrySetBpmRampStepsFromText(TempoKeyframe start, string text)
    {
        if (!MathExpressionCompiler.TryNumber(text, out double n) || n != Math.Truncate(n)) return false;
        SetBpmRampSteps(start, (int)Math.Clamp(n, TempoCurve.MinSteps, TempoCurve.MaxSteps));
        return true;
    }

    /// <summary>采样方式: null 积分相等, 否则下和 → 上和的比例 (0~1)。一步撤销; 返回新的起点关键帧。</summary>
    public TempoKeyframe? SetBpmRampBlend(TempoKeyframe start, double? blend) =>
        ReplaceTempoKeyframe(start, start with { Blend = blend }, "修改 BPM 曲线采样方式");

    /// <summary>去掉曲线 (缓动改回定格)。一步撤销。</summary>
    public TempoKeyframe? RemoveBpmRampCurve(TempoKeyframe start) =>
        ReplaceTempoKeyframe(start, start with { Easing = Easing.Hold }, "去掉 BPM 曲线");

    // ---------------- 采样滑条 (见 BpmBlendGesture) ----------------

    private BpmBlendGesture? BlendDrag => Gesture as BpmBlendGesture;

    /// <summary>正在拖动采样滑条 (浮出小图一直显示那一段)。</summary>
    public bool IsDraggingBpmBlend => BlendDrag is not null;

    /// <summary>开始拖动采样滑条: 之后的 <see cref="UpdateBpmBlendDrag"/> 合成一步撤销, 到 <see cref="EndBpmBlendDrag"/> 为止。</summary>
    public void BeginBpmBlendDrag(TempoKeyframe start)
    {
        if (BlendDrag is not null || Chart.Tempo.IndexOf(start) < 0) return;
        StartGesture(new BpmBlendGesture(this, start));
        Invalidate();
    }

    /// <summary>拖动中: 实时改成下和 → 上和的比例 <paramref name="blend"/>。</summary>
    public void UpdateBpmBlendDrag(double blend) => BlendDrag?.SetBlend(blend);

    /// <summary>松开滑条: 拖动期间的修改成为一步撤销。</summary>
    public void EndBpmBlendDrag()
    {
        if (BlendDrag is not null) _gestures.Release(0, 0, InputModifiers.None);
    }

    /// <summary>取消拖动: 回到拖动前。</summary>
    public void CancelBpmBlendDrag()
    {
        if (BlendDrag is not null) CancelInteraction();
    }

    /// <summary>采样滑条的拖动取消了 (已回滚): 编辑框指向的关键帧换回原来的那个。</summary>
    internal void AfterBpmBlendCancelled(TempoKeyframe key)
    {
        if (_rampEditor is not null && Chart.Tempo.IndexOf(_rampEditor) < 0)
            _rampEditor = Chart.Tempo.Ramps.FirstOrDefault(r => r.From.Time == key.Time)?.From;
        Invalidate();
    }

    // ---------------- 采样方式编辑框 ----------------

    /// <summary>采样方式编辑框正在编辑的曲线段 (关键帧已不在时为 null)。</summary>
    public TempoRamp? BpmRampEditorRamp => RampOf(_rampEditor);

    /// <summary>打开采样方式编辑框 (视图在连接条下方显示, 见 <see cref="BpmRampEditorAnchor"/>)。</summary>
    public void OpenBpmRampEditor(TempoKeyframe start)
    {
        if (RampOf(start) is not { } ramp) return;
        _rampEditor = start;
        Invalidate();
        Host?.ShowBpmRampEditor(ramp);
    }

    /// <summary>关闭采样方式编辑框。</summary>
    public void CloseBpmRampEditor()
    {
        EndBpmBlendDrag();
        if (_rampEditor is null) return;
        _rampEditor = null;
        Invalidate();
        Host?.ShowBpmRampEditor(null);
    }

    /// <summary>
    /// 编辑框的锚点 (视图坐标): 两个关键帧中间、BPM 行的下边缘 (浮出小图放在下方时是小图的下边缘, 不挡住它)。
    /// BPM 行不可见时为 null。
    /// </summary>
    public (double X, double Y)? BpmRampEditorAnchor()
    {
        if (BpmRampEditorRamp is not { } ramp || BpmRow is not { } row) return null;
        double y = row.Top - ScrollY + row.Height;
        if (BpmRampPopupView() is { } popup && popup.Y > y - row.Height) y = popup.Y + popup.Height;
        return ((MsToX(RampBoundaryMs(ramp, 0)) + MsToX(RampBoundaryMs(ramp, ramp.Steps))) / 2, y + 2);
    }

    // ---------------- 等分数输入框 ----------------

    /// <summary>请求在 <paramref name="ramp"/> 的数字上显示输入框。</summary>
    public void RequestBpmStepsEdit(TempoRamp ramp)
    {
        var bar = BpmRampBars().FirstOrDefault(b => ReferenceEquals(b.Ramp.From, ramp.From));
        if (bar is null) return;
        double w = Math.Max(bar.LabelWidth, 36);
        Host?.EditBpmSteps(new BpmStepsEdit(ramp.From, (bar.X0 + bar.X1) / 2 - w / 2, bar.Top + bar.Height / 2, w, bar.Height,
            ramp.Steps.ToString(CultureInfo.InvariantCulture)));
    }

    /// <summary>左键按在连接条上: 数字上打开输入框, 双击条身打开采样方式编辑框。返回是否处理了。</summary>
    private bool PressBpmRamp(double x, double y, InputModifiers mods, int clickCount)
    {
        if (mods != InputModifiers.None || HitTestBpmRamp(x, y) is not { } hit) return false;
        if (hit.Zone == BpmRampZone.Number)
        {
            RequestBpmStepsEdit(hit.Ramp);
            return true;
        }
        if (clickCount >= 2)
        {
            OpenBpmRampEditor(hit.Ramp.From);
            return true;
        }
        return false;
    }

    // ---------------- 菜单 ----------------

    /// <summary>右键连接条的菜单 (不在条上时为 null)。</summary>
    public IReadOnlyList<TimelineAction>? BpmRampContextActions(double x, double y) =>
        HitTestBpmRamp(x, y) is { } hit ? BpmRampActions(hit.Ramp) : null;

    /// <summary>一段 BPM 曲线的菜单: 采样方式、等分数、去掉曲线。</summary>
    public IReadOnlyList<TimelineAction> BpmRampActions(TempoRamp ramp)
    {
        var start = ramp.From;
        var steps = new List<TimelineAction>();
        foreach (int n in new[] { 2, 4, 8, 12, 16, 24, 32, 48, 64, 128, 256 })
            steps.Add(new(n.ToString(CultureInfo.InvariantCulture), () => SetBpmRampSteps(start, n), true, n == ramp.Steps));
        steps.Add(TimelineAction.Separator);
        steps.Add(new("输入…", () => RequestBpmStepsEdit(ramp)));
        return
        [
            new($"BPM 曲线 {BpmText(start.Bpm)} → {BpmText(ramp.To.Bpm)} ({EasingPresets.DisplayName(start.Easing)})", () => { }, false),
            TimelineAction.Separator,
            new("按拍缓动", () => ReplaceTempoKeyframe(start, start with { Basis = TempoBasis.Beat }, "改为按拍缓动"), true, start.Basis == TempoBasis.Beat),
            new("按秒缓动", () => ReplaceTempoKeyframe(start, start with { Basis = TempoBasis.Seconds }, "改为按秒缓动"), true, start.Basis == TempoBasis.Seconds),
            TimelineAction.Separator,
            new("积分相等 (保留等分点的时间与拍数)", () => SetBpmRampBlend(start, null), true, start.Blend is null),
            new(start.Blend is { } b ? $"下和 ↔ 上和 ({Math.Round(b * 100).ToString(CultureInfo.InvariantCulture)}%)…" : "下和 ↔ 上和…",
                () => OpenBpmRampEditor(start), true, start.Blend is not null),
            TimelineAction.Separator,
            TimelineAction.Submenu($"等分数 (当前 {ramp.Steps})", steps),
            TimelineAction.Separator,
            new("去掉曲线 (改为定格)", () => RemoveBpmRampCurve(start)),
        ];
    }

    // ================= 生成的等分尺 (尺子道) =================

    /// <summary>
    /// 尺子道里生成的等分尺 (每段 BPM 曲线一根): 画在最下面一排 (在所有派生尺子之下), 淡色, 不能编辑、不能吸附。
    /// <see cref="Label"/> 是等分数 (同派生尺子, 写在左脚左边)。
    /// </summary>
    public sealed record GeneratedRulerBar(TempoRamp Ramp, int Row, double X0, double X1, string Label, IReadOnlyList<double> Ticks);

    /// <summary>有 BPM 曲线时尺子道多出的一排 (生成的等分尺) 的排号; 没有时为 -1。</summary>
    private int GeneratedRulerRow(int userRows) => Chart.Tempo.Ramps.Count > 0 ? userRows : -1;

    /// <summary>可见的生成等分尺。</summary>
    public IReadOnlyList<GeneratedRulerBar> GeneratedRulerBars()
    {
        var result = new List<GeneratedRulerBar>();
        int row = GeneratedRulerRow(LaneLayout().RowCount);
        if (row < 0) return result;
        foreach (var ramp in Chart.Tempo.Ramps)
        {
            double x0 = MsToX(RampBoundaryMs(ramp, 0)), x1 = MsToX(RampBoundaryMs(ramp, ramp.Steps));
            if (!double.IsFinite(x0) || !double.IsFinite(x1) || x1 < -2 || x0 > ViewportWidth + 2) continue;
            result.Add(new GeneratedRulerBar(ramp, row, x0, x1, ramp.Steps.ToString(CultureInfo.InvariantCulture), RampTicks(ramp)));
        }
        return result;
    }

    /// <summary>尺子道上 (<paramref name="ly"/> 相对尺子道顶边) 命中的生成等分尺 (展开时)。</summary>
    public GeneratedRulerBar? HitTestGeneratedRuler(double x, double ly)
    {
        if (!RulerLaneExpanded) return null;
        foreach (var bar in GeneratedRulerBars())
        {
            double top = RulerLaneRowTop(bar.Row);
            if (ly >= top - 1 && ly <= top + RulerLaneBarHeight + 1 && x >= bar.X0 && x <= bar.X1) return bar;
        }
        return null;
    }

    /// <summary>生成等分尺的描述 (悬停提示)。</summary>
    public string DescribeGeneratedRuler(TempoRamp ramp) =>
        $"BPM 曲线生成的等分尺: {RulerService.BeatRangeName(ramp.StartBeat, ramp.EndBeat)}, {ramp.Steps} 等分 ({BasisName(ramp)}，{SamplingName(ramp.From.Blend)})\n"
        + "每一格是一个常值 BPM; 只用来显示, 不能吸附。在 BPM 行的连接条上修改";

    /// <summary>文档换了 / 状态失效: 清掉 BPM 曲线的悬停和编辑状态。</summary>
    private void ResetBpmRampState()
    {
        CancelBpmBlendDrag();
        _rampHover = null;
        if (_rampEditor is not null)
        {
            _rampEditor = null;
            Host?.ShowBpmRampEditor(null);
        }
    }
}
