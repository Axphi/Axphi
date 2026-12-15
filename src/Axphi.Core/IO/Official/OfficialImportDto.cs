using System.Text.Json.Serialization;

namespace Axphi.Core.IO.Official;

// 导入官谱用的 DTO (只读, 字段尽量宽容)。导出用的 DTO 在 OfficialChartDto.cs, 两边互不依赖。
// 时间单位 T = 1.875 / bpm 秒 (每拍 32 T), bpm 是每条判定线自己的。

internal sealed class OfficialImportChartDto
{
    public int FormatVersion { get; set; }

    /// <summary>谱面相对音频的偏移 (秒): 谱面时间 t 对应音频时间 t + offset。</summary>
    public double Offset { get; set; }

    public List<OfficialImportLineDto>? JudgeLineList { get; set; }
}

internal sealed class OfficialImportLineDto
{
    public double Bpm { get; set; }
    public List<OfficialImportNoteDto>? NotesAbove { get; set; }
    public List<OfficialImportNoteDto>? NotesBelow { get; set; }
    public List<OfficialImportSpeedEventDto>? SpeedEvents { get; set; }
    public List<OfficialImportValueEventDto>? JudgeLineMoveEvents { get; set; }
    public List<OfficialImportValueEventDto>? JudgeLineRotateEvents { get; set; }
    public List<OfficialImportValueEventDto>? JudgeLineDisappearEvents { get; set; }
}

internal sealed class OfficialImportNoteDto
{
    /// <summary>1 Tap, 2 Drag, 3 Hold, 4 Flick。</summary>
    public int Type { get; set; }
    public double Time { get; set; }

    /// <summary>横向位置, 1 = 0.05625 屏宽 (= 0.9 个世界单位), 0 为线中心。</summary>
    public double PositionX { get; set; }
    public double HoldTime { get; set; }
    public double Speed { get; set; } = 1;
    public double? FloorPosition { get; set; }
}

internal sealed class OfficialImportSpeedEventDto
{
    public double StartTime { get; set; }
    public double EndTime { get; set; }
    public double Value { get; set; }
    public double? FloorPosition { get; set; }
}

/// <summary>移动 / 旋转 / 透明度事件。移动事件用 start/end 表示 x, start2/end2 表示 y (formatVersion 1 把 x、y 打包在 start/end 里)。</summary>
internal sealed class OfficialImportValueEventDto
{
    public double StartTime { get; set; }
    public double EndTime { get; set; }
    public double Start { get; set; }
    public double End { get; set; }
    public double Start2 { get; set; }
    public double End2 { get; set; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    NumberHandling = JsonNumberHandling.AllowReadingFromString,
    ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(OfficialImportChartDto))]
internal sealed partial class OfficialImportJsonContext : JsonSerializerContext;
