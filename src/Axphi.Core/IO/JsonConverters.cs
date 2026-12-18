using System.Text.Json;
using System.Text.Json.Serialization;
using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Timing;

namespace Axphi.Core.IO;

/// <summary>TimeRef ↔ "R3:5"。</summary>
public sealed class TimeRefJsonConverter : JsonConverter<TimeRef>
{
    public override TimeRef Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        TimeRef.TryParse(reader.GetString(), out var t) ? t : throw new JsonException($"非法的时间引用 '{reader.GetString()}'。");

    public override void Write(Utf8JsonWriter writer, TimeRef value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}

/// <summary>Vec2 ↔ [x, y]。</summary>
public sealed class Vec2JsonConverter : JsonConverter<Vec2>
{
    public override Vec2 Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("Vec2 应为 [x, y]。");
        reader.Read(); double x = reader.GetDouble();
        reader.Read(); double y = reader.GetDouble();
        reader.Read();
        if (reader.TokenType != JsonTokenType.EndArray) throw new JsonException("Vec2 应为 [x, y]。");
        return new Vec2(x, y);
    }

    public override void Write(Utf8JsonWriter writer, Vec2 value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        writer.WriteNumberValue(value.X);
        writer.WriteNumberValue(value.Y);
        writer.WriteEndArray();
    }
}

/// <summary>
/// 缓动的紧凑形式: <c>"linear"</c>, <c>"hold"</c>, 预设名 (如 <c>"cubicOut"</c>),
/// 贝塞尔 <c>[x1, y1, x2, y2]</c>, 数学表达式 <c>{"math": "t*t"}</c>
/// (定义域不是 [0, 1] 时加 <c>"domain": [a, b]</c>; 截取倍数影响曲线或不是默认值时加 <c>"limit": 10000</c>, 见 <see cref="MathEasing.FromStored"/>; 都是格式版本 4 起;
/// 两端值相同的公式的幅度不是默认的 1 时加 <c>"k": [kx, ky]</c> (见 <see cref="MathEasing.AmplitudeX"/>, 格式版本 7 起; 读时也接受一个数, 两个分量相同)。
/// </summary>
public sealed class EasingJsonConverter : JsonConverter<Easing>
{
    public override Easing Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.String:
                var s = reader.GetString()!;
                if (s == "linear") return Easing.Linear;
                if (s == "hold") return Easing.Hold;
                if (Enum.TryParse<EasingPreset>(s, ignoreCase: true, out var preset)) return new PresetEasing(preset);
                throw new JsonException($"未知的缓动 '{s}'。");

            case JsonTokenType.StartArray:
                var v = new double[4];
                for (int i = 0; i < 4; i++) { reader.Read(); v[i] = reader.GetDouble(); }
                reader.Read();
                if (reader.TokenType != JsonTokenType.EndArray) throw new JsonException("贝塞尔缓动应为 4 个数。");
                return new BezierEasing(v[0], v[1], v[2], v[3]);

            case JsonTokenType.StartObject:
                string? expr = null;
                double a = 0, b = 1;
                double? limit = null;
                double kx = 1, ky = 1;
                while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                {
                    var name = reader.GetString();
                    reader.Read();
                    if (name == "math") expr = reader.GetString();
                    else if (name == "domain")
                    {
                        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("domain 应为 [a, b]。");
                        reader.Read(); a = reader.GetDouble();
                        reader.Read(); b = reader.GetDouble();
                        reader.Read();
                        if (reader.TokenType != JsonTokenType.EndArray) throw new JsonException("domain 应为 2 个数。");
                    }
                    else if (name == "limit") limit = reader.GetDouble();
                    else if (name == "k")
                    {
                        if (reader.TokenType == JsonTokenType.Number) kx = ky = reader.GetDouble();
                        else
                        {
                            if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("k 应为数或 [kx, ky]。");
                            reader.Read(); kx = reader.GetDouble();
                            reader.Read(); ky = reader.GetDouble();
                            reader.Read();
                            if (reader.TokenType != JsonTokenType.EndArray) throw new JsonException("k 应为 2 个数。");
                        }
                    }
                    else reader.Skip();
                }
                // 没有 limit 的 (旧文件, 或倍数不影响曲线时省略) 见 MathEasing.FromStored; 没有 k 的幅度为 1
                return expr is null ? throw new JsonException("缺少 math 字段。") : MathEasing.FromStored(expr, a, b, limit).WithAmplitude(kx, ky);

            default:
                throw new JsonException("无法识别的缓动。");
        }
    }

    public override void Write(Utf8JsonWriter writer, Easing value, JsonSerializerOptions options)
    {
        switch (value)
        {
            case LinearEasing: writer.WriteStringValue("linear"); break;
            case HoldEasing: writer.WriteStringValue("hold"); break;
            case PresetEasing p: writer.WriteStringValue(JsonNamingPolicy.CamelCase.ConvertName(p.Preset.ToString())); break;
            case BezierEasing b:
                writer.WriteStartArray();
                writer.WriteNumberValue(b.X1); writer.WriteNumberValue(b.Y1);
                writer.WriteNumberValue(b.X2); writer.WriteNumberValue(b.Y2);
                writer.WriteEndArray();
                break;
            case MathEasing m:
                writer.WriteStartObject();
                writer.WriteString("math", m.Expression);
                if (m.HasDomain)
                {
                    writer.WriteStartArray("domain");
                    writer.WriteNumberValue(m.DomainStart);
                    writer.WriteNumberValue(m.DomainEnd);
                    writer.WriteEndArray();
                }
                if (m.StoresLimitFactor) writer.WriteNumber("limit", m.LimitFactor);
                if (m.StoresAmplitude)
                {
                    writer.WriteStartArray("k");
                    writer.WriteNumberValue(m.AmplitudeX);
                    writer.WriteNumberValue(m.AmplitudeY);
                    writer.WriteEndArray();
                }
                writer.WriteEndObject();
                break;
            default: throw new JsonException($"不支持的缓动类型 {value.GetType().Name}。");
        }
    }
}
