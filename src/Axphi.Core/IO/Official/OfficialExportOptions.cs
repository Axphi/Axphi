namespace Axphi.Core.IO.Official;

/// <summary>假 note 的导出方式 (官谱没有假 note)。</summary>
public enum FakeNoteMode
{
    /// <summary>当作真 note 导出 (外观不变, 但会被判定)。</summary>
    ExportAsReal,

    /// <summary>丢弃 (判定不变, 但看不到它)。</summary>
    Omit,
}

/// <summary>导出官谱的选项。容差决定事件的压缩程度。</summary>
public sealed record OfficialExportOptions
{
    /// <summary>音频偏移 (毫秒, 正数表示音频推后), 换算成官谱的 offset。</summary>
    public double AudioOffsetMs { get; init; }

    /// <summary>导出用的 BPM (所有判定线共用); null 取谱面的初始 BPM。只影响时间单位, 不影响画面。</summary>
    public double? Bpm { get; init; }

    /// <summary>
    /// BPM 倍数: 官谱 note 的时间只能是整数 T (1/32 拍), 三连音等需要更细的刻度。
    /// null 时自动选择能让所有 note 时间误差不超过 <see cref="MaxNoteTimeErrorMs"/> 的最小倍数。
    /// </summary>
    public int? BpmMultiplier { get; init; }

    /// <summary>自动选择 BPM 倍数时允许的 note 时间误差 (毫秒)。</summary>
    public double MaxNoteTimeErrorMs { get; init; } = 1;

    /// <summary>导出的结束时间 (毫秒); null 取合成长度与最后一个 note 结束时间中较大者。</summary>
    public double? EndMs { get; init; }

    /// <summary>判定线位置的容差 (屏幕比例)。</summary>
    public double PositionTolerance { get; init; } = 0.0005;

    /// <summary>旋转的容差 (度)。</summary>
    public double RotationTolerance { get; init; } = 0.05;

    /// <summary>不透明度的容差。</summary>
    public double AlphaTolerance { get; init; } = 0.004;

    /// <summary>floorPosition 的容差 (速度 × 秒)。</summary>
    public double FloorPositionTolerance { get; init; } = 0.0005;

    /// <summary>判断 note 能否直接放在线上时, 官谱回放与预览的位置允许相差多少 (世界单位, 画面宽 16)。</summary>
    public double InlineTolerance { get; init; } = 0.05;

    public FakeNoteMode FakeNotes { get; init; } = FakeNoteMode.ExportAsReal;

    /// <summary>
    /// 载体线优化: 运动完全相同的载体合并, 显示时间不重叠的载体轮流使用同一条线。
    /// 关闭时每个需要载体的 note 各占一条线 (用于对比)。
    /// </summary>
    public bool OptimizeCarriers { get; init; } = true;
}

/// <summary>导出进度 (0~1) 与当前步骤。</summary>
public readonly record struct OfficialExportProgress(double Fraction, string Message);

/// <summary>导出统计。</summary>
public sealed record OfficialExportStats
{
    /// <summary>实际使用的 BPM (含倍数)。</summary>
    public double Bpm { get; init; }
    public int BpmMultiplier { get; init; }
    public int SourceLines { get; init; }
    public int InlineNotes { get; init; }
    public int CarriedNotes { get; init; }
    public int OmittedNotes { get; init; }

    /// <summary>"Hold 尾部 = 变化"的线上, 按"不变"导出后与预览不同的 Hold 数 (下面两级之和)。</summary>
    public int BakedHoldTails { get; init; }

    /// <summary>其中画面上看得出来的 (露在画面里的部分位置或长短不同)。</summary>
    public int VisiblyDifferentHoldTails { get; init; }

    /// <summary>其中只有贴图拉伸不同的 (露在画面里的部分一样, 整条长度不同)。</summary>
    public int StretchOnlyHoldTails { get; init; }

    /// <summary>不做优化时需要的载体线数 (每个载体 note 一条)。</summary>
    public int CarriersBeforeOptimization { get; init; }

    /// <summary>合并运动相同的载体之后的载体数。</summary>
    public int CarriersAfterGrouping { get; init; }

    /// <summary>最终的载体线数 (再按显示时间轮流复用之后)。</summary>
    public int CarrierLines { get; init; }

    public int TotalLines { get; init; }
    public int EventCount { get; init; }
}

public sealed class OfficialExportResult(OfficialChart chart, IReadOnlyList<string> warnings, OfficialExportStats stats)
{
    public OfficialChart Chart { get; } = chart;

    /// <summary>无法精确表达的内容 (中文, 可直接显示给用户)。</summary>
    public IReadOnlyList<string> Warnings { get; } = warnings;

    public OfficialExportStats Stats { get; } = stats;
}
