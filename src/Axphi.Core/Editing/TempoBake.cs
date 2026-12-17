using Axphi.Core.Animation;
using Axphi.Core.History;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Core.Editing;

/// <summary>烘焙的结果: 一步撤销的命令, 新生成的 BPM 关键帧 (不含两端), 以及加上的等分尺 (已有完全相同的尺子时为 null)。</summary>
public sealed record TempoBakeResult(IUndoableCommand Command, IReadOnlyList<TempoKeyframe> Created, TempoKeyframe End, Ruler? Ruler);

/// <summary>
/// BPM 曲线烘焙: BPM 关键帧只能是常值 (阶梯), 想要 BPM 按曲线渐变时, 把两个 BPM 关键帧之间按曲线采样成 N 段常值。
/// <list type="bullet">
/// <item>曲线从起点关键帧的 BPM 走到"终点 BPM" (默认是终点关键帧的 BPM), 横轴是两个关键帧之间的拍 (不是毫秒)。</item>
/// <item>这一段在拍上等分成 N 份, 第 i 份的 BPM 取曲线在这一份<b>开头</b>的值: 第 0 份就是起点关键帧原来的值 (起点关键帧不变),
/// 最后一份接近终点 BPM, 终点关键帧照旧接在后面。终点 BPM 等于终点关键帧的值时, 阶梯正好爬到它上面。</item>
/// <item>中间原有的 BPM 关键帧被替换掉; 终点关键帧不变 (在毫秒尺上的换成拍上的同一位置, 跟着拍子走)。</item>
/// <item>同时加一把 N 等分的尺子 (拍域, 起止在起点、终点的拍上), 新关键帧正好在它的刻度上。</item>
/// </list>
/// 关键帧都在拍上, 所以起点之前的一切不动; 之后按拍放置的东西 (note、关键帧、连音尺) 跟着拍子走, 毫秒随新的 BPM 变。
/// </summary>
public static class TempoBake
{
    /// <summary>等分数的范围。</summary>
    public const int MinSteps = 2, MaxSteps = 256;

    /// <summary>
    /// 每一份的 BPM: 第 i 份 (0 起) 取曲线在 i / <paramref name="steps"/> 处的值,
    /// <paramref name="fromBpm"/> + (<paramref name="toBpm"/> − <paramref name="fromBpm"/>) × 曲线(i / N), 限制在 0 ~ 100000。
    /// </summary>
    public static double[] Sample(double fromBpm, double toBpm, Easing curve, int steps)
    {
        steps = Math.Clamp(steps, MinSteps, MaxSteps);
        var result = new double[steps];
        for (int i = 0; i < steps; i++)
        {
            double p = i == 0 ? 0 : curve.Evaluate((double)i / steps);
            double v = fromBpm + (toBpm - fromBpm) * (double.IsFinite(p) ? p : 0);
            result[i] = double.IsFinite(v) ? Math.Clamp(v, 0, 100000) : fromBpm;
        }
        return result;
    }

    /// <summary>
    /// 生成烘焙命令 (不执行)。<paramref name="from"/> 要在 <paramref name="to"/> 之前 (按拍), 否则返回 null。
    /// <paramref name="rulerId"/> 是新尺子用的标识 (调用方保证没被占用), <paramref name="rulerName"/> 是它的名称。
    /// </summary>
    public static TempoBakeResult? Create(Chart chart, TempoKeyframe from, TempoKeyframe to, double targetBpm, Easing curve, int steps,
        RulerId rulerId, string rulerName)
    {
        var tempo = chart.Tempo;
        var rulers = chart.Rulers;
        if (tempo.IndexOf(from) < 0 || tempo.IndexOf(to) < 0 || !double.IsFinite(targetBpm)) return null;
        steps = Math.Clamp(steps, MinSteps, MaxSteps);
        double msA = rulers.ToMs(from.Time), msB = rulers.ToMs(to.Time);
        double beatA = rulers.ToBeat(from.Time), beatB = rulers.ToBeat(to.Time);
        if (!(beatB > beatA) || !double.IsFinite(beatA) || !double.IsFinite(beatB)) return null;

        var prop = chart.TempoProperty;
        var changes = new List<KeyframeChange>();
        // 中间原有的关键帧 (按毫秒在两者之间的) 替换掉
        foreach (var k in tempo.Keyframes)
        {
            if (ReferenceEquals(k, from) || ReferenceEquals(k, to)) continue;
            double ms = rulers.ToMs(k.Time);
            if (ms > msA && ms < msB) changes.Add(new KeyframeChange(prop, k, null));
        }
        // 终点在毫秒尺上: 换成拍上的同一位置 (之后跟着拍子走, 和新关键帧、尺子对得上)
        var end = to;
        if (to.Time.Ruler != RulerId.Beat)
        {
            end = new TempoKeyframe(TimeRef.Beat(beatB), to.Bpm);
            changes.Add(new KeyframeChange(prop, to, end));
        }

        var values = Sample(from.Bpm, targetBpm, curve, steps);
        var created = new List<TempoKeyframe>();
        for (int i = 1; i < steps; i++)
        {
            // 和尺子刻度同样的算法 (RulerGraph 按 起点 + (终点 − 起点) × i / N 求拍), 保证正好落在刻度上
            double beat = beatA + (beatB - beatA) * ((double)i / steps);
            var k = new TempoKeyframe(TimeRef.Beat(beat), values[i]);
            created.Add(k);
            changes.Add(new KeyframeChange(prop, null, k));
        }

        var commands = new List<IUndoableCommand> { new KeyframesCommand("烘焙 BPM 曲线", changes) };
        Ruler? ruler = null;
        var start = TimeRef.Beat(beatA);
        var stop = TimeRef.Beat(beatB);
        bool exists = rulers.Rulers.Any(r => !r.IsRoot && r.Domain == RulerDomain.Beat && r.Start == start && r.End == stop && r.Segments == steps);
        if (!exists)
        {
            ruler = new Ruler
            {
                Id = rulerId,
                Name = rulerName,
                Domain = RulerDomain.Beat,
                Start = start,
                End = stop,
                DivisionsPerBeat = steps,
                Beats = 1,
            };
            commands.Add(new AddRulersCommand(rulers, [ruler], "烘焙 BPM 曲线"));
        }
        return new TempoBakeResult(new CompositeCommand("烘焙 BPM 曲线", commands), created, end, ruler);
    }
}
