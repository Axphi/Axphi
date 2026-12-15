using System.Text.Json;
using System.Text.Json.Serialization;

namespace Axphi.Core.IO.Official;

// 官谱 (Phigros 官方谱面 JSON, formatVersion 3) 的数据结构。
// 时间单位 T: 1T = 1.875 / bpm 秒 (该判定线 bpm 下的 1/32 拍)。
// 坐标: 判定线位置是屏幕比例 [0,1] (x 从左, y 从下); 旋转是角度 (逆时针为正);
// note 的 positionX 1 = 0.05625 屏宽; 流速 1 = 每秒 0.6 屏高。
// 时间一律用 double 读写: 官方文件里 note 的 time 是整数, 事件时间是小数, 第三方谱面两者都可能是小数。

/// <summary>官谱根对象。</summary>
public sealed class OfficialChart
{
    [JsonPropertyName("formatVersion")]
    public int FormatVersion { get; set; } = 3;

    /// <summary>谱面偏移 (秒): 谱面时间 = 音频时间 - offset。</summary>
    [JsonPropertyName("offset")]
    public double Offset { get; set; }

    [JsonPropertyName("judgeLineList")]
    public List<OfficialJudgeLine> JudgeLineList { get; set; } = [];
}

public sealed class OfficialJudgeLine
{
    [JsonPropertyName("bpm")]
    public double Bpm { get; set; }

    [JsonPropertyName("notesAbove")]
    public List<OfficialNote> NotesAbove { get; set; } = [];

    [JsonPropertyName("notesBelow")]
    public List<OfficialNote> NotesBelow { get; set; } = [];

    /// <summary>流速事件 (分段常值)。</summary>
    [JsonPropertyName("speedEvents")]
    public List<OfficialSpeedEvent> SpeedEvents { get; set; } = [];

    /// <summary>位移事件: start/end 为 x, start2/end2 为 y (屏幕比例)。</summary>
    [JsonPropertyName("judgeLineMoveEvents")]
    public List<OfficialMoveEvent> JudgeLineMoveEvents { get; set; } = [];

    /// <summary>旋转事件 (角度)。</summary>
    [JsonPropertyName("judgeLineRotateEvents")]
    public List<OfficialValueEvent> JudgeLineRotateEvents { get; set; } = [];

    /// <summary>不透明度事件 (0~1)。</summary>
    [JsonPropertyName("judgeLineDisappearEvents")]
    public List<OfficialValueEvent> JudgeLineDisappearEvents { get; set; } = [];
}

public sealed class OfficialNote
{
    /// <summary>1 Tap, 2 Drag, 3 Hold, 4 Flick。</summary>
    [JsonPropertyName("type")]
    public int Type { get; set; }

    [JsonPropertyName("time")]
    public double Time { get; set; }

    /// <summary>沿判定线的横向位置, 1 = 0.05625 屏宽。</summary>
    [JsonPropertyName("positionX")]
    public double PositionX { get; set; }

    [JsonPropertyName("holdTime")]
    public double HoldTime { get; set; }

    /// <summary>非 Hold: 下落速度倍率。Hold: 身体的流速 (身体长度 = holdTime 秒数 × speed × 0.6 屏高)。</summary>
    [JsonPropertyName("speed")]
    public double Speed { get; set; }

    /// <summary>打击时刻判定线的 floorPosition (速度对秒的积分)。</summary>
    [JsonPropertyName("floorPosition")]
    public double FloorPosition { get; set; }
}

public sealed class OfficialSpeedEvent
{
    [JsonPropertyName("startTime")]
    public double StartTime { get; set; }

    [JsonPropertyName("endTime")]
    public double EndTime { get; set; }

    [JsonPropertyName("value")]
    public double Value { get; set; }

    /// <summary>事件开始处的 floorPosition。官方文件里有时省略, 读取时可为 null。</summary>
    [JsonPropertyName("floorPosition")]
    public double? FloorPosition { get; set; }
}

/// <summary>旋转 / 不透明度事件: 从 start 线性变化到 end。</summary>
public sealed class OfficialValueEvent
{
    [JsonPropertyName("startTime")]
    public double StartTime { get; set; }

    [JsonPropertyName("endTime")]
    public double EndTime { get; set; }

    [JsonPropertyName("start")]
    public double Start { get; set; }

    [JsonPropertyName("end")]
    public double End { get; set; }
}

/// <summary>位移事件: (start, start2) → (end, end2) 线性变化。</summary>
public sealed class OfficialMoveEvent
{
    [JsonPropertyName("startTime")]
    public double StartTime { get; set; }

    [JsonPropertyName("endTime")]
    public double EndTime { get; set; }

    [JsonPropertyName("start")]
    public double Start { get; set; }

    [JsonPropertyName("end")]
    public double End { get; set; }

    [JsonPropertyName("start2")]
    public double Start2 { get; set; }

    [JsonPropertyName("end2")]
    public double End2 { get; set; }
}

[JsonSourceGenerationOptions(
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    NumberHandling = JsonNumberHandling.AllowReadingFromString,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(OfficialChart))]
public sealed partial class OfficialJsonContext : JsonSerializerContext;
