using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.Timing;

namespace Axphi.Presentation.Timeline;

/// <summary>
/// 请求视图显示"烘焙 BPM 曲线"对话框: 从 <see cref="From"/> 到 <see cref="To"/> 之间 (<see cref="RangeText"/>),
/// 终点 BPM 默认 <see cref="DefaultTargetBpm"/> (终点关键帧的值), 等分数默认 <see cref="DefaultSteps"/>;
/// <see cref="ReplacedCount"/> 是中间会被替换掉的原有 BPM 关键帧个数。
/// </summary>
public sealed record BpmBakeRequest(TempoKeyframe From, TempoKeyframe To, double DefaultTargetBpm, int DefaultSteps, string RangeText,
    int ReplacedCount);

/// <summary>
/// 时间线: BPM 曲线烘焙 (见 <see cref="TempoBake"/>)。BPM 关键帧只能是常值; 在 BPM 关键帧上右键 → "烘焙 BPM 曲线…",
/// 在它和下一个 BPM 关键帧之间 (选中了两个 BPM 关键帧时是它们之间) 按曲线生成 N 个常值关键帧, 并加一把 N 等分的尺子。一步撤销。
/// </summary>
public sealed partial class TimelineViewModel
{
    /// <summary>BPM 烘焙加的尺子的名称前缀。</summary>
    public const string BpmBakeRulerPrefix = "BPM 烘焙 · ";

    /// <summary>烘焙对话框里等分数的默认值。</summary>
    public const int DefaultBpmBakeSteps = 16;

    /// <summary>请求视图显示烘焙对话框 (确定后视图调用 <see cref="BakeBpm"/>)。</summary>
    public event EventHandler<BpmBakeRequest>? BpmBakeRequested;

    /// <summary>
    /// 烘焙的范围: 选中了正好两个 BPM 关键帧且其中一个是 <paramref name="clicked"/> 时是它们之间;
    /// 否则是 <paramref name="clicked"/> 和它后面的下一个 BPM 关键帧之间。后面没有关键帧时为 null。
    /// </summary>
    public (TempoKeyframe From, TempoKeyframe To)? BpmBakeSpan(TempoKeyframe clicked)
    {
        var (kfs, times) = Chart.TempoProperty.ResolveSorted(Rulers);
        int at = -1;
        for (int i = 0; i < kfs.Count; i++)
            if (ReferenceEquals(kfs[i], clicked)) at = i;
        if (at < 0) return null;
        var selected = _selectedKeyframes.Where(k => ReferenceEquals(k.Property, Chart.TempoProperty)).Select(k => k.Keyframe).ToList();
        if (selected.Count == 2 && selected.Any(k => ReferenceEquals(k, clicked)))
        {
            var pair = selected.Select(k => (Keyframe: (TempoKeyframe)k, Ms: Rulers.ToMs(k.Time))).OrderBy(p => p.Ms).ToList();
            if (pair[1].Ms > pair[0].Ms) return (pair[0].Keyframe, pair[1].Keyframe);
        }
        for (int j = at + 1; j < kfs.Count; j++)
            if (times[j] > times[at]) return ((TempoKeyframe)kfs[at], (TempoKeyframe)kfs[j]);
        return null;
    }

    /// <summary>右键 BPM 关键帧时显示的烘焙请求 (不能烘焙时为 null)。</summary>
    public BpmBakeRequest? CreateBpmBakeRequest(TempoKeyframe clicked)
    {
        if (BpmBakeSpan(clicked) is not var (from, to)) return null;
        double msA = Rulers.ToMs(from.Time), msB = Rulers.ToMs(to.Time);
        int replaced = Chart.Tempo.Keyframes.Count(k =>
            !ReferenceEquals(k, from) && !ReferenceEquals(k, to) && Rulers.ToMs(k.Time) is var ms && ms > msA && ms < msB);
        string range = BeatRangeName(Rulers.ToBeat(from.Time), Rulers.ToBeat(to.Time));
        return new BpmBakeRequest(from, to, to.Bpm, DefaultBpmBakeSteps, range, replaced);
    }

    /// <summary>BPM 关键帧右键菜单里的 "烘焙 BPM 曲线…"。</summary>
    private TimelineAction BpmBakeAction(TempoKeyframe clicked)
    {
        var request = CreateBpmBakeRequest(clicked);
        return request is null
            ? new("烘焙 BPM 曲线… (后面没有 BPM 关键帧)", () => { }, false)
            : new("烘焙 BPM 曲线…", () => BpmBakeRequested?.Invoke(this, request));
    }

    /// <summary>
    /// 烘焙: <paramref name="from"/> 到 <paramref name="to"/> 之间按曲线 <paramref name="curve"/> (从 from 的 BPM 到 <paramref name="targetBpm"/>)
    /// 生成 <paramref name="steps"/> 段常值 BPM, 加一把同样等分的尺子。一步撤销; 之后选中这一段的 BPM 关键帧。返回是否烘焙了。
    /// </summary>
    public bool BakeBpm(TempoKeyframe from, TempoKeyframe to, double targetBpm, Easing curve, int steps)
    {
        steps = Math.Clamp(steps, TempoBake.MinSteps, TempoBake.MaxSteps);
        double sb = Rulers.ToBeat(from.Time), eb = Rulers.ToBeat(to.Time);
        var id = FreeRulerId([]);
        var probe = new Ruler { Id = id, Start = TimeRef.Beat(sb), End = TimeRef.Beat(eb), DivisionsPerBeat = steps, Beats = 1 };
        string name = $"{BpmBakeRulerPrefix}{RulerDivisionName(probe)} {RulerRangeName(probe)}";
        if (TempoBake.Create(Chart, from, to, targetBpm, curve, steps, id, name) is not { } result) return false;
        Session.Execute(result.Command);
        _selectedKeyframes.Clear();
        _selectedMeterBeats.Clear();
        foreach (var k in new[] { from }.Concat(result.Created).Append(result.End))
            _selectedKeyframes.Add(new KeyframeRef(Chart.TempoProperty, k));
        RaiseSelectionChanged();
        return true;
    }
}
