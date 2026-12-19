using System.Text.Json.Serialization;
using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Core.IO;

// 文件格式 (chart.json / metadata.json) 的数据传输对象。
// 与运行时模型分开: 运行时模型可以自由重构, 文件格式只在这里演进并做版本迁移。

internal sealed class ChartDto
{
    public int FormatVersion { get; set; }
    public ChartInfoDto Info { get; set; } = new();
    public bool IllegalMode { get; set; }
    public Axphi.Core.Animation.EasingDirection EasingDirection { get; set; }
    public TimeRef Duration { get; set; }
    public TempoDto Tempo { get; set; } = new();

    /// <summary>拍号点; 省略 (旧文件, 或只有默认的 4/4) 表示全曲 4/4。</summary>
    public List<MeterDto>? Meters { get; set; }
    public List<RulerDto> Rulers { get; set; } = [];

    /// <summary>
    /// 新尺子的下一个编号 (<see cref="RulerGraph.NextIdNumber"/>; 删掉的尺子的标识不再用)。只在比现有尺子的最大编号 + 1 大时写出;
    /// 省略 (旧文件, 或没有删过尺子) 表示现有尺子的最大编号 + 1。
    /// </summary>
    public int? NextRulerId { get; set; }
    public List<LineDto> Lines { get; set; } = [];
    public List<LayoutNodeDto> Layout { get; set; } = [];
}

internal sealed class ChartInfoDto
{
    public string SongName { get; set; } = string.Empty;
    public Difficulty Difficulty { get; set; }
    public string? CustomDifficulty { get; set; }
    public double Level { get; set; }
    public string Composer { get; set; } = string.Empty;
    public string Charter { get; set; } = string.Empty;
    public string Illustrator { get; set; } = string.Empty;
}

internal sealed class TempoDto
{
    public double InitialBpm { get; set; } = 120;
    public List<TempoKeyframeDto> Keyframes { get; set; } = [];
}

/// <summary>
/// BPM 关键帧。版本 6 起可以带 BPM 曲线: 缓动 <see cref="E"/> (省略 = 定格, 所以旧文件都是定格)、
/// 等分数 <see cref="Steps"/> (省略 = 16)、采样方式 <see cref="Blend"/> (省略 = 积分相等, 否则下和 0 → 上和 1 的比例)。
/// </summary>
internal sealed class TempoKeyframeDto
{
    public TimeRef T { get; set; }
    public double Bpm { get; set; }
    public TempoBasis? Basis { get; set; }

    /// <summary>到下一个 BPM 关键帧的缓动; 省略表示定格 (注意: 和普通关键帧不同, 普通关键帧省略表示线性)。</summary>
    public Easing? E { get; set; }

    /// <summary>BPM 曲线的等分数; 省略表示默认 (16)。</summary>
    public int? Steps { get; set; }

    /// <summary>采样方式: 省略表示积分相等; 否则下和 (0) → 上和 (1) 之间的比例。</summary>
    public double? Blend { get; set; }
}

/// <summary>
/// 拍号点: 从时刻 <see cref="T"/> 起为 <see cref="Num"/>/<see cref="Den"/>。
/// 版本 5 之前存的是 B0 的拍 <see cref="Beat"/> (总在前一个拍号的小节线上), 没有 <see cref="T"/>。
/// </summary>
internal sealed class MeterDto
{
    public TimeRef? T { get; set; }

    /// <summary>旧版本 (5 之前): B0 的第几拍。新文件不写。</summary>
    public double? Beat { get; set; }
    public int Num { get; set; } = 4;
    public int Den { get; set; } = 4;
}

internal sealed class RulerDto
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public RulerDomain Domain { get; set; }

    /// <summary>种类; 省略表示等分尺 (版本 8 及以前只有等分尺)。自由尺写 <c>"Free"</c>。</summary>
    public RulerKind? Kind { get; set; }

    public TimeRef Start { get; set; }
    public TimeRef End { get; set; }
    public int Divisions { get; set; } = 1;
    public int Beats { get; set; } = 1;
    public bool Visible { get; set; } = true;
    public bool Snap { get; set; } = true;
}

internal sealed class KeyframeDto<TValue> where TValue : struct
{
    public TimeRef T { get; set; }
    public TValue V { get; set; }

    /// <summary>双向关键帧的进入值; 省略表示普通关键帧。</summary>
    public TValue? In { get; set; }

    /// <summary>缓动; 省略表示线性。</summary>
    public Easing? E { get; set; }

    /// <summary>离开值的表达式 (关键帧表达式); 省略表示常量。</summary>
    public string? Expr { get; set; }

    /// <summary>双向关键帧进入值的表达式; 省略表示常量。</summary>
    public string? InExpr { get; set; }
}

internal sealed class PropertyDto<T> where T : struct
{
    public T Init { get; set; }
    public List<KeyframeDto<T>>? Kf { get; set; }
    public string? Expr { get; set; }
    public bool ExprOn { get; set; }
}

internal sealed class LinePropsDto
{
    public PropertyDto<Vec2>? Anchor { get; set; }
    public PropertyDto<Vec2>? Position { get; set; }
    public PropertyDto<Vec2>? Scale { get; set; }
    public PropertyDto<double>? Rotation { get; set; }
    public PropertyDto<double>? Opacity { get; set; }
    public PropertyDto<double>? Speed { get; set; }
}

internal sealed class NotePropsDto
{
    public PropertyDto<NoteKind>? Kind { get; set; }
    public PropertyDto<Vec2>? Anchor { get; set; }
    public PropertyDto<Vec2>? Position { get; set; }
    public PropertyDto<Vec2>? Scale { get; set; }
    public PropertyDto<double>? Rotation { get; set; }
    public PropertyDto<double>? Opacity { get; set; }
    public PropertyDto<double>? Speed { get; set; }
    public PropertyDto<bool>? IsFake { get; set; }
}

internal sealed class LineDto
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Parent { get; set; }
    public TimeRef? Start { get; set; }
    public TimeRef? End { get; set; }
    public SpeedMode SpeedMode { get; set; }
    /// <summary>实时模式下 Hold 的长度是否随流速变化。版本 5 加入; 省略 (旧文件) = 不变。</summary>
    public HoldTailMode HoldTail { get; set; } = HoldTailMode.Fixed;
    public LinePropsDto Props { get; set; } = new();
    public List<NoteDto> Notes { get; set; } = [];
}

internal sealed class NoteDto
{
    public string Id { get; set; } = string.Empty;
    public string? Name { get; set; }
    public TimeRef Hit { get; set; }
    public TimeRef? HoldEnd { get; set; }
    public NoteAnchorMode AnchorMode { get; set; }
    public NotePropsDto Props { get; set; } = new();
}

/// <summary>布局节点: 有 <see cref="Line"/> 的是判定线, 否则是线组。</summary>
internal sealed class LayoutNodeDto
{
    public string? Line { get; set; }
    public string? Group { get; set; }
    public string? Name { get; set; }
    public bool? Expanded { get; set; }
    public List<LayoutNodeDto>? Children { get; set; }
}

internal sealed class MetadataDto
{
    public int FormatVersion { get; set; }
    public ProjectMetadata Editor { get; set; } = new();
    public string? AudioFileName { get; set; }
    public string? IllustrationFileName { get; set; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true,
    Converters = [typeof(TimeRefJsonConverter), typeof(Vec2JsonConverter), typeof(EasingJsonConverter)])]
[JsonSerializable(typeof(ChartDto))]
[JsonSerializable(typeof(MetadataDto))]
internal sealed partial class AxpJsonContext : JsonSerializerContext;
