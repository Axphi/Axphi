using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Axphi.Core.IO.Rpe;

/// <summary>RPE 的时间: [小节(拍), 分子, 分母] = 拍 + 分子/分母。</summary>
public readonly record struct RpeTime(int Bar, int Numerator, int Denominator)
{
    public double Beats => Bar + (Denominator == 0 ? 0 : (double)Numerator / Denominator);

    /// <summary>拍 → 三元组。能整除到分母 ≤ 1000 时用最小分母, 否则用连分数逼近 (分母 ≤ 100000)。</summary>
    public static RpeTime FromBeats(double beats)
    {
        if (!double.IsFinite(beats)) beats = 0;
        double floor = Math.Floor(beats);
        double frac = beats - floor;
        int bar = (int)floor;
        if (frac < 1e-9) return new RpeTime(bar, 0, 1);
        if (1 - frac < 1e-9) return new RpeTime(bar + 1, 0, 1);
        for (int den = 2; den <= 1000; den++)
        {
            double num = Math.Round(frac * den);
            if (Math.Abs(frac - num / den) < 1e-9) return new RpeTime(bar, (int)num, den);
        }
        // 连分数最佳逼近
        long h0 = 0, h1 = 1, k0 = 1, k1 = 0;
        double x = frac;
        for (int i = 0; i < 32; i++)
        {
            long a = (long)Math.Floor(x);
            long h2 = a * h1 + h0, k2 = a * k1 + k0;
            if (k2 > 100000) break;
            h0 = h1; h1 = h2; k0 = k1; k1 = k2;
            double rest = x - a;
            if (rest < 1e-12) break;
            x = 1 / rest;
        }
        if (k1 == 0) return new RpeTime(bar, 0, 1);
        if (h1 >= k1) return new RpeTime(bar + 1, 0, 1);
        return new RpeTime(bar, (int)h1, (int)k1);
    }
}

/// <summary>一个 RPE 事件。值为数字 (颜色、文字事件不在这里)。</summary>
public sealed class RpeEvent
{
    public RpeTime StartTime { get; set; }
    public RpeTime EndTime { get; set; }
    public double Start { get; set; }
    public double End { get; set; }
    public int EasingType { get; set; } = 1;
    public double EasingLeft { get; set; }
    public double EasingRight { get; set; } = 1;
    public bool Bezier { get; set; }
    public double[] BezierPoints { get; set; } = [0, 0, 0, 0];
    public int LinkGroup { get; set; }
}

public sealed class RpeEventLayer
{
    public List<RpeEvent>? MoveX { get; set; }
    public List<RpeEvent>? MoveY { get; set; }
    public List<RpeEvent>? Rotate { get; set; }
    public List<RpeEvent>? Alpha { get; set; }
    public List<RpeEvent>? Speed { get; set; }
}

public sealed class RpeNote
{
    /// <summary>1 Tap, 2 Hold, 3 Flick, 4 Drag (与官谱的编号不同)。</summary>
    public int Type { get; set; } = 1;
    /// <summary>1 在线上方, 其他 (2) 在下方。</summary>
    public int Above { get; set; } = 1;
    public RpeTime StartTime { get; set; }
    public RpeTime EndTime { get; set; }
    public double PositionX { get; set; }
    public double YOffset { get; set; }
    public double Size { get; set; } = 1;
    public double Speed { get; set; } = 1;
    public double Alpha { get; set; } = 255;
    public double VisibleTime { get; set; } = 999999;
    public bool IsFake { get; set; }
    public string? HitSound { get; set; }
    /// <summary>tint、judgeArea 等 Axphi 不支持的字段名。</summary>
    public List<string> Unsupported { get; } = [];
}

public sealed class RpeLine
{
    public string Name { get; set; } = "Untitled";
    public int Group { get; set; }
    public int Father { get; set; } = -1;
    public bool RotateWithFather { get; set; }
    public bool IsCover { get; set; } = true;
    public int ZOrder { get; set; }
    public double BpmFactor { get; set; } = 1;
    public string Texture { get; set; } = "line.png";
    public List<RpeEventLayer> EventLayers { get; set; } = [];
    public List<RpeEvent>? ScaleX { get; set; }
    public List<RpeEvent>? ScaleY { get; set; }
    public List<RpeNote> Notes { get; set; } = [];
    /// <summary>extended 里 Axphi 不支持的事件 (colorEvents、textEvents、inclineEvents 等, 只记非空的) 以及非默认的 xxxControl。</summary>
    public List<string> Unsupported { get; } = [];
}

public sealed class RpeMeta
{
    public int RpeVersion { get; set; } = 160;
    /// <summary>毫秒。Phira: 谱面时间 = 音乐时间 - offset。</summary>
    public double Offset { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Id { get; set; } = string.Empty;
    public string Song { get; set; } = string.Empty;
    public string Background { get; set; } = string.Empty;
    public string Charter { get; set; } = string.Empty;
    public string Composer { get; set; } = string.Empty;
    /// <summary>曲绘作者 (不是文件名, 文件名是 <see cref="Background"/>)。</summary>
    public string Illustration { get; set; } = string.Empty;
    public string Level { get; set; } = string.Empty;
    /// <summary>秒, 可能缺失。</summary>
    public double? Duration { get; set; }
}

public sealed class RpeChart
{
    public RpeMeta Meta { get; set; } = new();
    public List<(RpeTime StartTime, double Bpm)> BpmList { get; set; } = [];
    public List<string> Groups { get; set; } = ["Default"];
    public List<RpeLine> Lines { get; set; } = [];
}

/// <summary>RPE JSON 读写 (手工解析, 对字段缺失、数字写成字符串等情况宽容)。</summary>
public static class RpeJson
{
    public static RpeChart Parse(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("judgeLineList", out _))
            throw new InvalidDataException("不是 RPE 谱面 (缺少 judgeLineList)。");
        if (root.TryGetProperty("formatVersion", out _) && !root.TryGetProperty("META", out _))
            throw new InvalidDataException("这是官谱格式 (formatVersion), 不是 RPE 谱面。");

        var chart = new RpeChart();
        if (root.TryGetProperty("META", out var meta) && meta.ValueKind == JsonValueKind.Object)
        {
            var m = chart.Meta;
            m.RpeVersion = (int)Num(meta, "RPEVersion", 160);
            m.Offset = Num(meta, "offset", 0);
            m.Name = Str(meta, "name");
            m.Id = Str(meta, "id");
            m.Song = Str(meta, "song");
            m.Background = Str(meta, "background");
            m.Charter = Str(meta, "charter");
            m.Composer = Str(meta, "composer");
            m.Illustration = Str(meta, "illustration");
            m.Level = Str(meta, "level");
            if (meta.TryGetProperty("duration", out var d) && TryNum(d, out double dv)) m.Duration = dv;
        }

        if (root.TryGetProperty("BPMList", out var bpms) && bpms.ValueKind == JsonValueKind.Array)
            foreach (var b in bpms.EnumerateArray())
                chart.BpmList.Add((Time(b, "startTime"), Num(b, "bpm", 120)));

        if (root.TryGetProperty("judgeLineGroup", out var groups) && groups.ValueKind == JsonValueKind.Array)
            chart.Groups = groups.EnumerateArray().Select(g => g.ValueKind == JsonValueKind.String ? g.GetString() ?? "" : g.ToString()).ToList();

        foreach (var l in root.GetProperty("judgeLineList").EnumerateArray())
            chart.Lines.Add(ParseLine(l));
        return chart;
    }

    private static RpeLine ParseLine(JsonElement l)
    {
        var line = new RpeLine
        {
            Name = Str(l, "Name", "Untitled"),
            Group = (int)Num(l, "Group", 0),
            Father = (int)Num(l, "father", -1),
            RotateWithFather = Bool(l, "rotateWithFather"),
            IsCover = Num(l, "isCover", 1) == 1,
            ZOrder = (int)Num(l, "zOrder", 0),
            BpmFactor = Num(l, "bpmfactor", 1),
            Texture = Str(l, "Texture", "line.png"),
        };
        if (l.TryGetProperty("eventLayers", out var layers) && layers.ValueKind == JsonValueKind.Array)
            foreach (var layer in layers.EnumerateArray())
            {
                if (layer.ValueKind != JsonValueKind.Object) continue;
                line.EventLayers.Add(new RpeEventLayer
                {
                    MoveX = Events(layer, "moveXEvents"),
                    MoveY = Events(layer, "moveYEvents"),
                    Rotate = Events(layer, "rotateEvents"),
                    Alpha = Events(layer, "alphaEvents"),
                    Speed = Events(layer, "speedEvents"),
                });
            }
        if (l.TryGetProperty("extended", out var ext) && ext.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in ext.EnumerateObject())
            {
                if (p.Name == "scaleXEvents") line.ScaleX = Events(ext, p.Name);
                else if (p.Name == "scaleYEvents") line.ScaleY = Events(ext, p.Name);
                else if (p.Value.ValueKind == JsonValueKind.Array && p.Value.GetArrayLength() > 0 && !IsTrivialExtended(p.Name, p.Value))
                    line.Unsupported.Add(p.Name);
            }
        }
        foreach (var (name, key) in new[] { ("posControl", "pos"), ("sizeControl", "size"), ("alphaControl", "alpha"), ("yControl", "y"), ("skewControl", "skew") })
            if (l.TryGetProperty(name, out var ctrl) && !IsDefaultControl(ctrl, key, name == "skewControl" ? 0 : 1))
                line.Unsupported.Add(name);
        if (line.Texture != "line.png") line.Unsupported.Add("Texture");
        if (l.TryGetProperty("attachUI", out var ui) && ui.ValueKind == JsonValueKind.String) line.Unsupported.Add("attachUI");

        if (l.TryGetProperty("notes", out var notes) && notes.ValueKind == JsonValueKind.Array)
            foreach (var n in notes.EnumerateArray())
            {
                var note = new RpeNote
                {
                    Type = (int)Num(n, "type", 1),
                    Above = (int)Num(n, "above", 1),
                    StartTime = Time(n, "startTime"),
                    PositionX = Num(n, "positionX", 0),
                    YOffset = Num(n, "yOffset", 0),
                    Size = Num(n, "size", 1),
                    Speed = Num(n, "speed", 1),
                    Alpha = Num(n, "alpha", 255),
                    VisibleTime = Num(n, "visibleTime", 999999),
                    IsFake = Num(n, "isFake", 0) != 0,
                    HitSound = n.TryGetProperty("hitsound", out var hs) && hs.ValueKind == JsonValueKind.String ? hs.GetString() : null,
                };
                note.EndTime = n.TryGetProperty("endTime", out _) ? Time(n, "endTime") : note.StartTime;
                if (n.TryGetProperty("tint", out var tint) && tint.ValueKind == JsonValueKind.Array) note.Unsupported.Add("tint");
                if (n.TryGetProperty("tintHitEffects", out var the) && the.ValueKind == JsonValueKind.Array) note.Unsupported.Add("tintHitEffects");
                if (n.TryGetProperty("judgeArea", out var ja) && TryNum(ja, out double jav) && jav != 1) note.Unsupported.Add("judgeArea");
                if (note.HitSound is not null) note.Unsupported.Add("hitsound");
                line.Notes.Add(note);
            }
        return line;
    }

    /// <summary>RPE 新建判定线时自带的全 0 倾斜事件之类, 不算用到了这个功能。</summary>
    private static bool IsTrivialExtended(string name, JsonElement events)
    {
        if (name is not ("inclineEvents" or "paintEvents")) return false;
        foreach (var e in events.EnumerateArray())
        {
            double zero = name == "paintEvents" ? -1 : 0;
            if (!(e.TryGetProperty("start", out var s) && TryNum(s, out double sv) && sv == zero
                  && e.TryGetProperty("end", out var en) && TryNum(en, out double ev) && ev == zero))
                return false;
        }
        return true;
    }

    private static bool IsDefaultControl(JsonElement ctrl, string key, double def)
    {
        if (ctrl.ValueKind != JsonValueKind.Array) return true;
        foreach (var c in ctrl.EnumerateArray())
            if (c.TryGetProperty(key, out var v) && TryNum(v, out double d) && Math.Abs(d - def) > 1e-9) return false;
        return true;
    }

    private static List<RpeEvent>? Events(JsonElement owner, string name)
    {
        if (!owner.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
        var list = new List<RpeEvent>();
        foreach (var e in arr.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object) continue;
            if (!e.TryGetProperty("start", out var s) || !TryNum(s, out double sv)) continue; // 颜色、文字事件
            var ev = new RpeEvent
            {
                StartTime = Time(e, "startTime"),
                EndTime = Time(e, "endTime"),
                Start = sv,
                End = Num(e, "end", sv),
                EasingType = (int)Num(e, "easingType", 1),
                EasingLeft = Num(e, "easingLeft", 0),
                EasingRight = Num(e, "easingRight", 1),
                Bezier = Num(e, "bezier", 0) != 0,
                LinkGroup = (int)Num(e, "linkgroup", 0),
            };
            if (e.TryGetProperty("bezierPoints", out var bp) && bp.ValueKind == JsonValueKind.Array && bp.GetArrayLength() >= 4)
                ev.BezierPoints = bp.EnumerateArray().Take(4).Select(x => TryNum(x, out double v) ? v : 0).ToArray();
            list.Add(ev);
        }
        return list;
    }

    private static RpeTime Time(JsonElement owner, string name)
    {
        if (!owner.TryGetProperty(name, out var t)) return new RpeTime(0, 0, 1);
        if (t.ValueKind == JsonValueKind.Array)
        {
            var v = t.EnumerateArray().Select(x => TryNum(x, out double d) ? d : 0).ToArray();
            int bar = v.Length > 0 ? (int)v[0] : 0;
            int num = v.Length > 1 ? (int)v[1] : 0;
            int den = v.Length > 2 ? (int)v[2] : 1;
            if (den == 0) { den = 1; num = 0; }
            return new RpeTime(bar, num, den);
        }
        return TryNum(t, out double beats) ? RpeTime.FromBeats(beats) : new RpeTime(0, 0, 1);
    }

    private static bool TryNum(JsonElement e, out double value)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Number: return e.TryGetDouble(out value);
            case JsonValueKind.String: return double.TryParse(e.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
            case JsonValueKind.True: value = 1; return true;
            case JsonValueKind.False: value = 0; return true;
            default: value = 0; return false;
        }
    }

    private static double Num(JsonElement owner, string name, double def) =>
        owner.TryGetProperty(name, out var e) && TryNum(e, out double v) && double.IsFinite(v) ? v : def;

    private static bool Bool(JsonElement owner, string name) => Num(owner, name, 0) != 0;

    private static string Str(JsonElement owner, string name, string def = "") =>
        owner.TryGetProperty(name, out var e)
            ? e.ValueKind == JsonValueKind.String ? e.GetString() ?? def : e.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? def : e.ToString()
            : def;

    // ---------------- 写 ----------------

    public static string Write(RpeChart chart, bool indented = true)
    {
        using var ms = new MemoryStream();
        Write(chart, ms, indented);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>直接写到流 (UTF-8, 无 BOM)。大谱面用不缩进的形式, 体积约为缩进形式的 1/4。</summary>
    public static void Write(RpeChart chart, Stream stream, bool indented = true)
    {
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = indented, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            w.WriteStartArray("BPMList");
            foreach (var (t, bpm) in chart.BpmList)
            {
                w.WriteStartObject();
                w.WriteNumber("bpm", bpm);
                WriteTime(w, "startTime", t);
                w.WriteEndObject();
            }
            w.WriteEndArray();

            var m = chart.Meta;
            w.WriteStartObject("META");
            w.WriteNumber("RPEVersion", m.RpeVersion);
            w.WriteString("background", m.Background);
            w.WriteString("charter", m.Charter);
            w.WriteString("composer", m.Composer);
            if (m.Duration is { } dur) w.WriteNumber("duration", dur);
            w.WriteString("id", m.Id);
            w.WriteString("illustration", m.Illustration);
            w.WriteString("level", m.Level);
            w.WriteString("name", m.Name);
            w.WriteNumber("offset", (int)Math.Round(m.Offset));
            w.WriteString("song", m.Song);
            w.WriteEndObject();

            w.WriteStartArray("judgeLineGroup");
            foreach (var g in chart.Groups) w.WriteStringValue(g);
            w.WriteEndArray();

            w.WriteStartArray("judgeLineList");
            foreach (var line in chart.Lines) WriteLine(w, line);
            w.WriteEndArray();

            w.WriteString("multiLineString", "0:10");
            w.WriteNumber("multiScale", 1.0);
            w.WriteEndObject();
        }
    }

    private static void WriteLine(Utf8JsonWriter w, RpeLine line)
    {
        w.WriteStartObject();
        w.WriteNumber("Group", line.Group);
        w.WriteString("Name", line.Name);
        w.WriteString("Texture", line.Texture);
        WriteControl(w, "alphaControl", "alpha", 1);
        w.WriteStartArray("anchor"); w.WriteNumberValue(0.5); w.WriteNumberValue(0.5); w.WriteEndArray();
        w.WriteNumber("bpmfactor", line.BpmFactor);
        w.WriteStartArray("eventLayers");
        foreach (var layer in line.EventLayers)
        {
            w.WriteStartObject();
            WriteEvents(w, "alphaEvents", layer.Alpha, alpha: true);
            WriteEvents(w, "moveXEvents", layer.MoveX);
            WriteEvents(w, "moveYEvents", layer.MoveY);
            WriteEvents(w, "rotateEvents", layer.Rotate);
            WriteEvents(w, "speedEvents", layer.Speed, speed: true);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        if (line.ScaleX is not null || line.ScaleY is not null)
        {
            w.WriteStartObject("extended");
            WriteEvents(w, "scaleXEvents", line.ScaleX);
            WriteEvents(w, "scaleYEvents", line.ScaleY);
            w.WriteEndObject();
        }
        w.WriteNumber("father", line.Father);
        if (line.Father >= 0) w.WriteBoolean("rotateWithFather", line.RotateWithFather);
        w.WriteNumber("isCover", line.IsCover ? 1 : 0);
        w.WriteBoolean("isGif", false);
        w.WriteStartArray("notes");
        foreach (var n in line.Notes)
        {
            w.WriteStartObject();
            w.WriteNumber("above", n.Above);
            w.WriteNumber("alpha", (int)Math.Clamp(Math.Round(n.Alpha), 0, 255));
            WriteTime(w, "endTime", n.EndTime);
            w.WriteNumber("isFake", n.IsFake ? 1 : 0);
            w.WriteNumber("positionX", n.PositionX);
            w.WriteNumber("size", n.Size);
            w.WriteNumber("speed", n.Speed);
            WriteTime(w, "startTime", n.StartTime);
            w.WriteNumber("type", n.Type);
            w.WriteNumber("visibleTime", n.VisibleTime);
            w.WriteNumber("yOffset", n.YOffset);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteNumber("numOfNotes", line.Notes.Count(n => !n.IsFake));
        WriteControl(w, "posControl", "pos", 1);
        WriteControl(w, "sizeControl", "size", 1);
        WriteControl(w, "skewControl", "skew", 0);
        WriteControl(w, "yControl", "y", 1);
        w.WriteNumber("zOrder", line.ZOrder);
        w.WriteEndObject();
    }

    private static void WriteControl(Utf8JsonWriter w, string name, string key, double value)
    {
        w.WriteStartArray(name);
        foreach (double x in (ReadOnlySpan<double>)[0, 9999999])
        {
            w.WriteStartObject();
            w.WriteNumber(key, value);
            w.WriteNumber("easing", 1);
            w.WriteNumber("x", x);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    private static void WriteEvents(Utf8JsonWriter w, string name, List<RpeEvent>? events, bool alpha = false, bool speed = false)
    {
        if (events is null) return;
        w.WriteStartArray(name);
        foreach (var e in events)
        {
            w.WriteStartObject();
            if (!speed)
            {
                w.WriteNumber("bezier", e.Bezier ? 1 : 0);
                w.WriteStartArray("bezierPoints");
                foreach (var p in e.BezierPoints) w.WriteNumberValue(p);
                w.WriteEndArray();
                w.WriteNumber("easingLeft", e.EasingLeft);
                w.WriteNumber("easingRight", e.EasingRight);
                w.WriteNumber("easingType", e.EasingType);
            }
            if (alpha) w.WriteNumber("end", (int)Math.Round(e.End)); else w.WriteNumber("end", e.End);
            WriteTime(w, "endTime", e.EndTime);
            w.WriteNumber("linkgroup", e.LinkGroup);
            if (alpha) w.WriteNumber("start", (int)Math.Round(e.Start)); else w.WriteNumber("start", e.Start);
            WriteTime(w, "startTime", e.StartTime);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    private static void WriteTime(Utf8JsonWriter w, string name, RpeTime t)
    {
        w.WriteStartArray(name);
        w.WriteNumberValue(t.Bar);
        w.WriteNumberValue(t.Numerator);
        w.WriteNumberValue(t.Denominator);
        w.WriteEndArray();
    }
}
