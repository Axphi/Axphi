using System.Text.Json.Serialization;

namespace Axphi.Core.IO.Legacy;

// 旧版 Axphi (WPF, 7fea886 及之前) 工程文件的数据结构, 只用于读取。
// 旧版用 System.Text.Json 默认设置写出: 属性名是 PascalCase, 枚举是数字, Vector 是 {"X":..,"Y":..}。
// 时间单位是 tick (1 tick = 1/32 拍 = 1.875 / bpm 秒)。

internal sealed class LegacyChartDto
{
    public double Duration { get; set; }

    /// <summary>歌曲名 (旧版的拼写错误 SoneName)。</summary>
    public string? SoneName { get; set; }

    /// <summary>以防有版本修正过拼写。</summary>
    public string? SongName { get; set; }

    /// <summary>EZ=0, HD=1, IN=2, AT=3。</summary>
    public int Rank { get; set; }
    public string? CustomRank { get; set; }
    public double Level { get; set; }
    public string? Composer { get; set; }
    public string? Charter { get; set; }
    public string? Illustrator { get; set; }
    public double InitialBpm { get; set; } = 120;
    public List<LegacyKeyFrameDto<double>>? BpmKeyFrames { get; set; }
    public List<LegacyLineDto>? JudgementLines { get; set; }

    /// <summary>FromLast=0, ToNext=1 (默认)。</summary>
    public int KeyFrameEasingDirection { get; set; } = 1;

    /// <summary>更早的工程没有 metadata.json, 音频偏移 (tick) 存在谱面里。</summary>
    public double? Offset { get; set; }

    /// <summary>更早的工程没有 metadata.json, 音量 (0~100) 存在谱面里。</summary>
    public double? AudioVolume { get; set; }
}

internal sealed class LegacyVecDto
{
    public double X { get; set; }
    public double Y { get; set; }
}

internal sealed class LegacyBezierDto
{
    // 旧版默认缓动是 BezierPresets.Linear = (0.5, 0.5, 0.5, 0.5)
    public double X1 { get; set; } = 0.5;
    public double Y1 { get; set; } = 0.5;
    public double X2 { get; set; } = 0.5;
    public double Y2 { get; set; } = 0.5;
}

internal sealed class LegacyKeyFrameDto<T>
{
    public double Time { get; set; }
    public LegacyBezierDto? Easing { get; set; }

    /// <summary>定格: 这个关键帧之后到下一个关键帧之前保持不变。</summary>
    public bool IsFreezeKeyframe { get; set; }
    public T Value { get; set; } = default!;
}

internal sealed class LegacyVecPropertyDto
{
    public LegacyVecDto? InitialValue { get; set; }
    public bool ExpressionEnabled { get; set; }
    public string? ExpressionText { get; set; }
    public List<LegacyKeyFrameDto<LegacyVecDto?>>? KeyFrames { get; set; }
}

internal sealed class LegacyScalarPropertyDto
{
    public double? InitialValue { get; set; }
    public bool ExpressionEnabled { get; set; }
    public string? ExpressionText { get; set; }
    public List<LegacyKeyFrameDto<double>>? KeyFrames { get; set; }
}

internal sealed class LegacyAnimatablePropertiesDto
{
    public LegacyVecPropertyDto? Anchor { get; set; }
    public LegacyVecPropertyDto? Offset { get; set; }
    public LegacyVecPropertyDto? Scale { get; set; }
    public LegacyScalarPropertyDto? Rotation { get; set; }

    /// <summary>0~100。</summary>
    public LegacyScalarPropertyDto? Opacity { get; set; }
}

internal sealed class LegacyLineDto
{
    public string? ID { get; set; }
    public string? ParentLineId { get; set; }
    public string? Name { get; set; }
    public double InitialSpeed { get; set; } = 1;
    public List<LegacyKeyFrameDto<double>>? SpeedKeyFrames { get; set; }
    public bool SpeedExpressionEnabled { get; set; }
    public string? SpeedExpressionText { get; set; }

    /// <summary>"Realtime" 为实时, 其他为积分。</summary>
    public string? SpeedMode { get; set; } = "Realtime";
    public double StartTick { get; set; }
    public double DurationTicks { get; set; } = 7680;
    public LegacyAnimatablePropertiesDto? AnimatableProperties { get; set; }
    public List<LegacyNoteDto>? Notes { get; set; }
}

internal sealed class LegacyNoteDto
{
    public string? ID { get; set; }
    public string? Name { get; set; }

    /// <summary>Tap=0, Hold=1, Drag=2, Flick=3。</summary>
    public int InitialKind { get; set; }
    public List<LegacyKeyFrameDto<int>>? KindKeyFrames { get; set; }
    public double HitTime { get; set; }
    public double HoldDuration { get; set; } = 128;
    public double? CustomSpeed { get; set; }
    public LegacyAnimatablePropertiesDto? AnimatableProperties { get; set; }
}

internal sealed class LegacyMetadataDto
{
    public double AudioOffsetTicks { get; set; }

    /// <summary>0~100。</summary>
    public double AudioVolume { get; set; } = 100;
    public double PlayheadTimeSeconds { get; set; }
    public double TotalDurationTicks { get; set; } = 10000;
    public double WorkspaceStartTick { get; set; }
    public double WorkspaceEndTick { get; set; } = 1920;
    public bool IsAudioTrackExpanded { get; set; }
    public bool IsAudioTrackLocked { get; set; }
    public double PlaybackSpeed { get; set; } = 1;
    public double BackgroundDimOpacity { get; set; } = 0.3;
    public bool PreserveAudioPitch { get; set; } = true;
}

[JsonSourceGenerationOptions(
    PropertyNameCaseInsensitive = true,
    NumberHandling = JsonNumberHandling.AllowReadingFromString,
    ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(LegacyChartDto))]
[JsonSerializable(typeof(LegacyMetadataDto))]
internal sealed partial class LegacyJsonContext : JsonSerializerContext;
