using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Audio;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Timeline;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Axphi.Presentation.ViewModels;

/// <summary>
/// 应用 BPM 建议时对工程的修改: 初始 BPM、BPM 关键帧 (替换原有的全部), 音频偏移。
/// <para>谱面的拍 0 固定在 0 毫秒, 所以靠音频偏移让音乐的拍落到整拍上: 第一拍落在谱面第 <see cref="FirstBeat"/> 拍,
/// 偏移取 0 到一拍之间 (音频总是从谱面开头或之后开始, 不会切掉音频开头)。</para>
/// </summary>
public sealed record BpmApplyPlan(double InitialBpm, IReadOnlyList<TempoKeyframe> Keyframes, double AudioOffsetMs, int FirstBeat)
{
    public static BpmApplyPlan For(BpmProposal p)
    {
        double period = 60000 / p.Bpm;
        int n = Math.Max(0, (int)Math.Ceiling(p.FirstBeatMs / period - 1e-9));
        double offset = Math.Round(n * period - p.FirstBeatMs, 3) + 0.0;
        var keys = p.Segments.Skip(1).Select(s => new TempoKeyframe(TimeRef.Beat(n + s.StartBeat), s.Bpm)).ToList();
        return new(p.Bpm, keys, offset, n);
    }

    /// <summary>一步撤销地应用到工程。</summary>
    public void Apply(DocumentSession session)
    {
        var meta = session.Metadata;
        using var tx = session.BeginTransaction("应用 BPM 分析");
        session.Execute(new SetTempoCommand(session.Chart.Tempo, InitialBpm, Keyframes, "应用 BPM 分析"));
        if (meta.AudioOffsetMs != AudioOffsetMs)
            session.Execute(new SetValueCommand<double>("修改音频偏移", meta, nameof(meta.AudioOffsetMs),
                v => meta.AudioOffsetMs = v, meta.AudioOffsetMs, AudioOffsetMs));
        tx.Commit();
    }
}

/// <summary>对话框里的一种建议。</summary>
public sealed record BpmOption(string Title, string Detail, BpmProposal Proposal);

/// <summary>
/// "分析 BPM" 对话框: 列出主建议和其他可能 (一半、两倍、忽略变速), 选中的那个应用后会怎样修改工程。
/// 点 "应用" 才修改 (一步撤销), 见 <see cref="BpmApplyPlan"/>。
/// </summary>
public sealed partial class BpmAnalysisViewModel : ObservableObject
{
    private readonly Chart _chart;
    private readonly double _currentOffsetMs;

    public BpmAnalysisViewModel(BpmAnalysisResult result, Chart chart, double currentOffsetMs, string? fileName = null)
    {
        Result = result;
        _chart = chart;
        _currentOffsetMs = currentOffsetMs;
        FileName = fileName ?? string.Empty;
        var options = new List<BpmOption> { Describe(result.Primary, primary: true) };
        options.AddRange(result.Alternatives.Select(a => Describe(a, primary: false)));
        Options = options;
        _selectedOption = options[0];
    }

    public BpmAnalysisResult Result { get; }

    public string FileName { get; }

    public IReadOnlyList<BpmOption> Options { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Plan), nameof(PlanText))]
    private BpmOption? _selectedOption;

    /// <summary>"可信度 高 (92%) · 检测到 360 拍 · 恒定速度"。</summary>
    public string Summary
    {
        get
        {
            double c = Result.Confidence;
            string level = c >= 0.75 ? "高" : c >= 0.5 ? "中" : "低";
            string kind = Result.Primary.IsConstant ? "恒定速度" : $"变速 (BPM 变化 {Result.Primary.ChangeCount} 次)";
            return $"可信度 {level} ({c:P0}) · 检测到 {Result.BeatCount} 拍 · {kind}";
        }
    }

    /// <summary>可信度低时的提示。</summary>
    public string? Warning => Result.Confidence < 0.5
        ? "节拍不太明显 (例如没有鼓点、有大段自由节奏), 结果可能不对, 应用后请对着节拍器听一遍。"
        : null;

    public bool HasWarning => Warning is not null;

    /// <summary>选中的建议应用后的修改。</summary>
    public BpmApplyPlan? Plan => SelectedOption is { } o ? BpmApplyPlan.For(o.Proposal) : null;

    /// <summary>应用后会怎样 (几行文字)。</summary>
    public string PlanText
    {
        get
        {
            if (SelectedOption is not { } o || Plan is not { } plan) return string.Empty;
            var lines = new List<string>
            {
                $"第一拍在音频 {TimeFormat.Number(Math.Round(o.Proposal.FirstBeatMs / 1000, 3))} 秒处, 对齐到谱面第 {plan.FirstBeat} 拍",
                $"音频偏移: {Signed(_currentOffsetMs)} ms → {Signed(plan.AudioOffsetMs)} ms",
                plan.Keyframes.Count == 0
                    ? $"BPM: {TimeFormat.Number(plan.InitialBpm)} (不加 BPM 关键帧)"
                    : $"BPM: 从 {TimeFormat.Number(plan.InitialBpm)} 开始, 加 {plan.Keyframes.Count} 个 BPM 关键帧",
            };
            int existing = _chart.Tempo.Keyframes.Count;
            if (existing > 0) lines.Add($"现有的 {existing} 个 BPM 关键帧会被替换");
            bool hasContent = _chart.Lines.Any(l => l.Notes.Count > 0 || l.Properties.Position.IsAnimated || l.Properties.Rotation.IsAnimated);
            if (hasContent) lines.Add("已有的 note 和关键帧如果按拍记录, 会跟着新的 BPM 移动");
            return string.Join("\n", lines);
        }
    }

    private static string Signed(double v) => (v >= 0 ? "+" : "") + TimeFormat.Number(Math.Round(v, 1));

    private static BpmOption Describe(BpmProposal p, bool primary)
    {
        string bpm = p.IsConstant
            ? $"{TimeFormat.Number(p.Bpm)} BPM"
            : $"{TimeFormat.Number(p.Bpm)} → {TimeFormat.Number(p.Segments[^1].Bpm)} BPM";
        string title = primary ? bpm : $"{bpm} ({p.Note})";
        string detail = p.IsConstant
            ? primary ? "恒定速度" : p.Note == "忽略变速" ? "整首歌用一个 BPM 近似" : "节拍网格隔拍取 / 每拍再分一半"
            : $"变速: BPM 变化 {p.ChangeCount} 次, 范围 {TimeFormat.Number(p.MinBpm)} ~ {TimeFormat.Number(p.MaxBpm)}";
        return new BpmOption(title, detail, p);
    }
}
