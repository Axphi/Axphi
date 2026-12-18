using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Audio;
using Axphi.Presentation.Documents;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Axphi.Presentation.Timeline;

/// <summary>一条节拍网格线: 毫秒、层级 (同 <see cref="MeterGrid"/>: 3 小节, 2 拍, 1 吸附细分, 0 更细)、标签、被别的显示尺盖住 (不画线, 小节线只写小节号)。</summary>
public readonly record struct BeatLine(double Ms, int Level, string? Label, bool Covered);

/// <summary>
/// 节拍网格的画法: 最细到每拍 <see cref="FinestDivision"/> 份 (null 为最小单位)、线和标签的最小间距 (像素)、
/// 视图两边各多算一拍 (<see cref="Pad"/>)、冻结结束处再画一条冻结那一拍的线 (<see cref="FreezeEnds"/>)。
/// </summary>
public readonly record struct BeatGridStyle(int? FinestDivision, double MinPx, double LabelPx, bool Pad, bool FreezeEnds);

/// <summary>
/// 时间网格 (单例服务; 时间线、判定线编辑区、属性面板、剪贴板共用): 时间落在哪里、游标停在哪里。
/// <list type="bullet">
/// <item>吸附 (<see cref="Snapper"/>: 开关、细分) 和用户指定的显示尺 (<see cref="DisplayRulers"/>, 存在工程里)。</item>
/// <item>时间换算用的尺子 (<see cref="Rulers"/>): 平时是谱面的; 拖动 BPM 关键帧 (冻结网格) 时是拖动开始时的副本 (<see cref="UseSnapshot"/>)。</item>
/// <item>游标: 能停在哪里 (<see cref="QuantizeTime"/>, 自由游标 <see cref="FreePlayhead"/>)、游标处的时刻 (<see cref="PlayheadTimeRef"/>)、
/// 按刻度移动 (<see cref="StepTick"/>)、限制在合成范围里 (<see cref="ClampTime"/>)。</item>
/// <item>节拍网格线 (<see cref="BeatLines"/>)。</item>
/// </list>
/// 落点规则本身 (纯计算) 在 Core 的 <see cref="TimePlacement"/>。
/// </summary>
public sealed partial class TimeGrid : ObservableObject
{
    private readonly DocumentSession _session;
    private readonly Playhead _playhead;
    private readonly PlaybackController _playback;
    private (RulerGraph Rulers, MeterMap Meters)? _snapshot;

    public TimeGrid(DocumentSession session, Playhead playhead, PlaybackController playback)
    {
        _session = session;
        _playhead = playhead;
        _playback = playback;
        // 尺子道里指定的显示尺 (存在工程里) 决定吸附和落点
        Snapper.DisplayChoice = () => ChosenDisplayRulers;
        // 暂停时游标落到最近的最小单位上 (播放时连续走)
        playback.QuantizeOnPause = ms => ClampTime(QuantizeTime(ms));
    }

    private Chart Chart => _session.Chart;

    /// <summary>吸附器 (时间线工具条上的吸附开关和细分; 判定线编辑区、属性面板共用这一份)。</summary>
    public Snapper Snapper { get; } = new();

    // ================= 尺子 =================

    /// <summary>
    /// 换算时间、画网格、放置用的尺子。平时就是谱面的尺子; 拖动 BPM 关键帧 (冻结网格) 时是拖动开始时的副本 (见 <see cref="UseSnapshot"/>),
    /// 网格和画出来的东西都不动。
    /// </summary>
    public RulerGraph Rulers => _snapshot?.Rulers ?? Chart.Rulers;

    /// <summary>拍号表 (同 <see cref="Rulers"/>: 冻结网格时是副本)。</summary>
    public MeterMap Meters => _snapshot?.Meters ?? Chart.Meters;

    /// <summary>正在按副本换算 (<see cref="UseSnapshot"/>)。</summary>
    public bool HasSnapshot => _snapshot is not null;

    /// <summary>
    /// 换算改用 <paramref name="rulers"/> (<see cref="RulerGraph.Snapshot"/> 得到的副本) 和按它排的拍号表副本, 直到 <see cref="ClearSnapshot"/>。
    /// 期间谱面照常修改 (预览、播放用的是新的), 只有时间网格不动。
    /// </summary>
    public void UseSnapshot(RulerGraph rulers)
    {
        var meters = new MeterMap(rulers);
        meters.SetPoints(Chart.Meters.Points);
        _snapshot = (rulers, meters);
    }

    /// <summary>换算回到谱面的尺子。</summary>
    public void ClearSnapshot() => _snapshot = null;

    /// <summary>合成时长 (毫秒)。</summary>
    public double DurationMs => Rulers.ToMs(Chart.Duration);

    /// <summary>游标限制在合成范围内。</summary>
    public double ClampTime(double ms) => Math.Clamp(ms, 0, Math.Max(0, DurationMs));

    // ================= 显示尺 =================

    /// <summary>用户指定的显示尺 (存在工程里, 见 <see cref="DisplayRulerMap"/>); 已不存在的尺子忽略。</summary>
    public IReadOnlyCollection<RulerId> ChosenDisplayRulers =>
        _session.Metadata.DisplayRulers is { Count: > 0 } ids
            ? ids.Where(RulerId.IsValid).Select(v => new RulerId(v)).Where(id => id == RulerId.Beat || Rulers.Find(id) is { IsRoot: false }).Distinct().ToList()
            : [];

    /// <summary>这把尺子被用户指定为显示尺。</summary>
    public bool IsDisplayRulerChosen(RulerId id) => _session.Metadata.DisplayRulers?.Contains(id.Value) == true;

    /// <summary>把尺子设为显示尺 / 取消 (可以有多把; 母尺 B0 也可以)。只是视图状态: 不进撤销栈, 但要保存。</summary>
    public void SetDisplayRulerChosen(RulerId id, bool chosen)
    {
        if (id == RulerId.Time || IsDisplayRulerChosen(id) == chosen) return;
        var list = _session.Metadata.DisplayRulers ??= [];
        if (chosen) list.Add(id.Value);
        else list.RemoveAll(v => v == id.Value);
        if (list.Count == 0) _session.Metadata.DisplayRulers = null;
        _session.MarkViewStateDirty();
        DisplayRulersChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>切换: 是显示尺就取消, 否则设为显示尺。</summary>
    public void ToggleDisplayRuler(RulerId id) => SetDisplayRulerChosen(id, !IsDisplayRulerChosen(id));

    /// <summary>用户指定的显示尺变了 (要重画)。</summary>
    public event EventHandler? DisplayRulersChanged;

    /// <summary>现在的显示尺 (看用户指定的; 按 <see cref="Rulers"/>)。</summary>
    public DisplayRulerMap DisplayRulers => Snapper.DisplayMap(Rulers);

    // ================= 游标 =================

    /// <summary>自由游标: 游标按毫秒移动, 可以停在拍尺的最小单位之间 (只影响游标, 不影响物体的位置)。</summary>
    [ObservableProperty] private bool _freePlayhead;

    partial void OnFreePlayheadChanged(bool value)
    {
        if (!value && !_playback.IsPlaying) _playhead.Ms = ClampTime(QuantizeTime(_playhead.Ms));
    }

    /// <summary>
    /// 时间线的缩放 (像素/毫秒; 时间线设置)。游标处取时刻 (<see cref="PlayheadTimeRef"/>) 时游标不在刻度上, 吸附到时间线上半个像素内的刻度。
    /// </summary>
    public double PxPerMs { get; set; } = 0.1;

    /// <summary>
    /// 把时刻落到游标能停的位置: 默认取拍尺上最近的最小单位; 自由游标时取整毫秒。
    /// BPM 为 0 的冻结区间里拍子分不出时刻, 也取整毫秒。
    /// </summary>
    public double QuantizeTime(double ms) => Snapper.PlaceMs(ms, Rulers, FreePlayhead);

    /// <summary>游标处的时刻 (加关键帧、粘贴用): 游标在最小单位上时精确地取那个拍; 否则吸附到 (时间线上) 半像素内的刻度。</summary>
    public TimeRef PlayheadTimeRef()
    {
        if (!FreePlayhead)
        {
            // 游标停在生效尺子 (母尺单位或连音尺) 的刻度上时, 精确地取那个刻度
            var t = Snapper.Place(_playhead.Ms, Rulers);
            if (Math.Abs(Rulers.ToMs(t) - _playhead.Ms) < 0.01) return t;
        }
        return Snapper.Snap(_playhead.Ms, Rulers, PxPerMs, thresholdPx: 0.5);
    }

    /// <summary>
    /// 游标移动 <paramref name="steps"/> 个网格刻度: 不在刻度上时第一步先落到前/后一个刻度上。不超出合成 (0 ~ 合成结尾)。
    /// 刻度是显示尺的刻度 (母尺是吸附的节拍细分, 连音尺等的范围里是它们的刻度, 见 <see cref="TimePlacement.Step"/>)。
    /// 时间线的 ← / →、判定线编辑区的滚轮和 ↑ / ↓ 都按它移动; 移动后 <see cref="PlayheadStepped"/> (时间线据此让游标可见)。
    /// 播放中先暂停 (同 AE: 逐帧移动时不再播放), 从暂停处移动。
    /// </summary>
    public void StepTick(int steps)
    {
        if (steps == 0) return;
        if (_playback.IsPlaying) _playback.Pause();
        double ms = TimePlacement.Step(_playhead.Ms, steps, DisplayRulers, Snapper.BeatDivision);
        if (double.IsFinite(ms)) _playhead.Ms = ClampTime(ms);
        PlayheadStepped?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>游标按刻度移动了 (<see cref="StepTick"/>)。</summary>
    public event EventHandler? PlayheadStepped;

    // ================= 节拍网格 =================

    /// <summary>
    /// [<paramref name="fromMs"/>, <paramref name="toMs"/>] 里的节拍网格线 (按拍号分组, 见 <see cref="MeterGrid"/>; 按 <paramref name="rulers"/> 和 <paramref name="meters"/> 换算)。
    /// 密度按 <paramref name="msToPx"/> (毫秒 → 视图坐标) 算出的每拍像素: 放大时加细, 间距小于 <see cref="BeatGridStyle.MinPx"/> 的层级不画。
    /// 母尺不是显示尺的地方的线标为 <see cref="BeatLine.Covered"/>。
    /// <para>BPM 为 0 的冻结里拍子不走, 没有网格线; 最后是无限冻结时, 网格画到冻结的那一拍为止。<see cref="BeatGridStyle.FreezeEnds"/>:
    /// 冻结结束 (拍子接着走) 的地方再画一条冻结那一拍的线 (不写标签; 那一拍不在线上时按吸附细分画),
    /// 那里是冻结 (只有毫秒) 和拍子的交界, 也是吸附目标 (见 <see cref="TimePlacement"/>)。</para>
    /// 按毫秒排序; 范围两边可能多出几条 (调用方按视图裁掉)。
    /// </summary>
    public List<BeatLine> BeatLines(RulerGraph rulers, MeterMap meters, double fromMs, double toMs, Func<double, double> msToPx, BeatGridStyle style)
    {
        var result = new List<BeatLine>();
        double leftBeat = rulers.ToLocal(RulerId.Beat, fromMs), rightBeat = rulers.ToLocal(RulerId.Beat, toMs);
        if (!double.IsFinite(leftBeat) || !double.IsFinite(rightBeat)) return result;
        int pad = style.Pad ? 1 : 0;
        double b0 = Math.Floor(leftBeat) - pad, b1 = Math.Min(Math.Ceiling(rightBeat) + pad, rulers.Tempo.MaxReachableBeat);
        if (b1 <= b0) return result;

        double beatPx = Math.Abs(msToPx(rulers.ToMs(TimeRef.Beat(b1))) - msToPx(rulers.ToMs(TimeRef.Beat(b0)))) / (b1 - b0);
        if (!double.IsFinite(beatPx) || beatPx <= 0) return result;

        var display = Snapper.DisplayMap(rulers);
        int division = Math.Max(1, Snapper.BeatDivision);
        var lines = MeterGrid.Build(meters, b0, b1, beatPx, division, style.FinestDivision ?? TimePlacement.UnitsPerBeat, style.MinPx, style.LabelPx);
        foreach (var g in lines)
        {
            double ms = rulers.ToMs(TimeRef.Beat(g.Beat));
            result.Add(new BeatLine(ms, g.Level, g.Label, !IsMotherShown(display, ms)));
        }
        if (!style.FreezeEnds) return result;

        // 冻结结束的地方: 冻结那一拍的线再画一次
        bool added = false;
        foreach (var f in rulers.Tempo.Freezes)
        {
            if (f.IsEndless) continue;
            int level = 1;
            foreach (var g in lines)
                if (Math.Abs(g.Beat - f.Beat) < 1e-9) level = Math.Max(level, g.Level);
            result.Add(new BeatLine(f.EndMs, level, null, !IsMotherShown(display, f.EndMs)));
            added = true;
        }
        if (added) result.Sort((a, b) => a.Ms.CompareTo(b.Ms));
        return result;
    }

    /// <summary>母尺在 <paramref name="ms"/> 处是显示尺 (或正好在母尺那一段的边上)。</summary>
    private static bool IsMotherShown(DisplayRulerMap display, double ms)
    {
        const double eps = 1e-6;
        return display.At(ms + eps) == RulerId.Beat || display.At(ms - eps) == RulerId.Beat;
    }
}
