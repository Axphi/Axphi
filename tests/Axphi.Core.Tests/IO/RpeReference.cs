using System.Text.Json.Nodes;

namespace Axphi.Core.Tests.IO;

/// <summary>
/// 独立的 RPE 求值器 (测试用): 直接按事件求值, 不经过关键帧转换, 语义参照 Phira (prpr/src/parse/rpe.rs, core/line.rs):
/// 事件层求和; 事件之前取首个事件的起始值, 事件之间保持前一个事件的结束值; 子线位置随父线 (世界) 角度旋转,
/// 角度只有 rotateWithFather 时才继承; 速度事件线性, note 距离 = 速度积分 × 120 像素 × note 速度。
/// 坐标换成 Axphi 世界单位 (x × 16/1350, y × 9/900, 角度取负 = 逆时针)。
/// </summary>
internal sealed class RpeReference
{
    private readonly JsonNode _root;
    private readonly List<(double Beat, double Bpm, double Sec)> _bpm = [];
    private readonly JsonArray _lines;
    private readonly Dictionary<int, double[]> _floor = [];
    private const double FloorStep = 0.0005; // 秒

    public RpeReference(string json)
    {
        _root = JsonNode.Parse(json)!;
        _lines = _root["judgeLineList"]!.AsArray();
        var list = _root["BPMList"]!.AsArray().Select(b => (Beat: Beats(b!["startTime"]!), Bpm: (double)b!["bpm"]!)).OrderBy(b => b.Beat).ToList();
        double sec = 0;
        for (int i = 0; i < list.Count; i++)
        {
            if (i > 0) sec += (list[i].Beat - list[i - 1].Beat) * 60 / list[i - 1].Bpm;
            _bpm.Add((list[i].Beat, list[i].Bpm, sec));
        }
    }

    public int LineCount => _lines.Count;

    public static double Beats(JsonNode t)
    {
        var a = t.AsArray();
        return (double)a[0]! + (double)a[1]! / (double)a[2]!;
    }

    public double Sec(double beat)
    {
        var seg = _bpm[0];
        foreach (var b in _bpm) if (b.Beat <= beat) seg = b;
        return seg.Sec + (beat - seg.Beat) * 60 / seg.Bpm;
    }

    private JsonNode Line(int i) => _lines[i]!;

    private IEnumerable<JsonArray> Layers(int line, string name) =>
        (Line(line)["eventLayers"]?.AsArray() ?? []).Select(l => l?[name]).Where(e => e is JsonArray { Count: > 0 }).Select(e => e!.AsArray());

    private double Sum(int line, string name, double sec) => Layers(line, name).Sum(events => LayerValue(events, sec));

    private double LayerValue(JsonArray events, double sec)
    {
        var list = events.Select(e => e!).OrderBy(e => Beats(e["startTime"]!)).ToList();
        double value = (double)list[0]["start"]!;
        foreach (var e in list)
        {
            double s = Sec(Beats(e["startTime"]!)), en = Sec(Beats(e["endTime"]!));
            if (sec < s) break;
            double a = (double)e["start"]!, b = (double)e["end"]!;
            if (sec >= en) { value = b; continue; }
            value = a + (b - a) * Ease(e, (sec - s) / (en - s));
        }
        return value;
    }

    private static double Ease(JsonNode e, double p)
    {
        if (e["bezier"] is { } bz && (int)bz == 1)
        {
            var pts = e["bezierPoints"]!.AsArray().Select(x => (double)x!).ToArray();
            return CubicBezier(pts[0], pts[1], pts[2], pts[3], p);
        }
        int type = e["easingType"] is { } et ? (int)et : 1;
        double l = e["easingLeft"] is { } el ? (double)el : 0, r = e["easingRight"] is { } er ? (double)er : 1;
        if (type <= 1 || type > 29) return p;
        if (Math.Abs(l) < 1e-5 && Math.Abs(r - 1) < 1e-5) return F(type, p);
        double f0 = F(type, l), f1 = F(type, r);
        return (F(type, l + (r - l) * p) - f0) / (f1 - f0);
    }

    // RPE 编号: 2 SineOut 3 SineIn 4 QuadOut 5 QuadIn 6 SineInOut 7 QuadInOut 8 CubicOut 9 CubicIn 10 QuartOut 11 QuartIn
    // 12 CubicInOut 13 QuartInOut 14 QuintOut 15 QuintIn 16 ExpoOut 17 ExpoIn 18 CircOut 19 CircIn 20 BackOut 21 BackIn
    // 22 CircInOut 23 BackInOut 24 ElasticOut 25 ElasticIn 26 BounceOut 27 BounceIn 28 BounceInOut 29 ElasticInOut
    private static double F(int type, double x)
    {
        if (x <= 0) return 0;
        if (x >= 1) return 1;
        static double Out(Func<double, double> f, double x) => 1 - f(1 - x);
        static double InOut(Func<double, double> f, double x) => x < 0.5 ? f(2 * x) / 2 : 1 - f(2 - 2 * x) / 2;
        Func<double, double> sine = v => 1 - Math.Cos(v * Math.PI / 2), quad = v => v * v, cubic = v => v * v * v,
            quart = v => v * v * v * v, quint = v => v * v * v * v * v, expo = v => Math.Pow(2, 10 * v - 10),
            circ = v => 1 - Math.Sqrt(1 - v * v), back = v => 2.70158 * v * v * v - 1.70158 * v * v,
            elastic = v => -Math.Pow(2, 10 * v - 10) * Math.Sin((v * 10 - 10.75) * 2 * Math.PI / 3);
        return type switch
        {
            2 => Out(sine, x), 3 => sine(x), 4 => Out(quad, x), 5 => quad(x), 6 => InOut(sine, x), 7 => InOut(quad, x),
            8 => Out(cubic, x), 9 => cubic(x), 10 => Out(quart, x), 11 => quart(x), 12 => InOut(cubic, x), 13 => InOut(quart, x),
            14 => Out(quint, x), 15 => quint(x), 16 => Out(expo, x), 17 => expo(x), 18 => Out(circ, x), 19 => circ(x),
            20 => Out(back, x), 21 => back(x), 22 => InOut(circ, x),
            // Penner (easings.net) 的 InOutBack 用 c2 = 1.70158 × 1.525, 不是简单对称
            23 => x < 0.5
                ? Math.Pow(2 * x, 2) * ((2.5949095 + 1) * 2 * x - 2.5949095) / 2
                : (Math.Pow(2 * x - 2, 2) * ((2.5949095 + 1) * (x * 2 - 2) + 2.5949095) + 2) / 2,
            24 => Out(elastic, x), 25 => elastic(x), 26 => Out(BounceIn, x), 27 => BounceIn(x), 28 => InOut(BounceIn, x),
            29 => x < 0.5
                ? -(Math.Pow(2, 20 * x - 10) * Math.Sin((20 * x - 11.125) * 2 * Math.PI / 4.5)) / 2
                : Math.Pow(2, -20 * x + 10) * Math.Sin((20 * x - 11.125) * 2 * Math.PI / 4.5) / 2 + 1,
            _ => x,
        };
    }

    private static double BounceIn(double x)
    {
        double t = 1 - x, r;
        if (t < 1 / 2.75) r = 7.5625 * t * t;
        else if (t < 2 / 2.75) { t -= 1.5 / 2.75; r = 7.5625 * t * t + 0.75; }
        else if (t < 2.5 / 2.75) { t -= 2.25 / 2.75; r = 7.5625 * t * t + 0.9375; }
        else { t -= 2.625 / 2.75; r = 7.5625 * t * t + 0.984375; }
        return 1 - r;
    }

    private static double CubicBezier(double x1, double y1, double x2, double y2, double x)
    {
        if (x <= 0) return 0;
        if (x >= 1) return 1;
        double lo = 0, hi = 1;
        static double B(double a, double b, double s) => 3 * (1 - s) * (1 - s) * s * a + 3 * (1 - s) * s * s * b + s * s * s;
        for (int i = 0; i < 100; i++)
        {
            double mid = (lo + hi) / 2;
            if (B(x1, x2, mid) < x) lo = mid; else hi = mid;
        }
        return B(y1, y2, (lo + hi) / 2);
    }

    private int Father(int line) => Line(line)["father"] is { } f ? (int)f : -1;
    private bool RotateWithFather(int line) => Line(line)["rotateWithFather"] is { } r && (bool)r;

    /// <summary>RPE 世界角度 (顺时针, 度)。</summary>
    public double WorldRotationRpe(int line, double sec)
    {
        double r = Sum(line, "rotateEvents", sec);
        int f = Father(line);
        if (f >= 0 && RotateWithFather(line)) r += WorldRotationRpe(f, sec);
        return r;
    }

    /// <summary>Axphi 世界坐标中的位置。</summary>
    public (double X, double Y) WorldPosition(int line, double sec)
    {
        double x = Sum(line, "moveXEvents", sec) * 16 / 1350.0, y = Sum(line, "moveYEvents", sec) * 9 / 900.0;
        int f = Father(line);
        if (f < 0) return (x, y);
        var (px, py) = WorldPosition(f, sec);
        double a = -WorldRotationRpe(f, sec) * Math.PI / 180;
        return (px + x * Math.Cos(a) - y * Math.Sin(a), py + x * Math.Sin(a) + y * Math.Cos(a));
    }

    public double Opacity(int line, double sec) => Math.Clamp(Sum(line, "alphaEvents", sec) / 255, 0, 1);

    /// <summary>速度积分 (RPE 速度 × 秒), 速度事件按线性。</summary>
    public double Floor(int line, double sec)
    {
        if (!_floor.TryGetValue(line, out var table))
        {
            int n = (int)(30 / FloorStep);
            table = new double[n + 1];
            double prev = SpeedAt(line, 0);
            for (int i = 1; i <= n; i++)
            {
                double cur = SpeedAt(line, i * FloorStep);
                table[i] = table[i - 1] + (prev + cur) / 2 * FloorStep;
                prev = cur;
            }
            _floor[line] = table;
        }
        double k = sec / FloorStep;
        int i0 = Math.Clamp((int)Math.Floor(k), 0, table.Length - 2);
        return table[i0] + (table[i0 + 1] - table[i0]) * (k - i0);
    }

    private double SpeedAt(int line, double sec) =>
        Layers(line, "speedEvents").Sum(events =>
        {
            var list = events.Select(e => e!).OrderBy(e => Beats(e["startTime"]!)).ToList();
            double value = (double)list[0]["start"]!;
            foreach (var e in list)
            {
                double s = Sec(Beats(e["startTime"]!)), en = Sec(Beats(e["endTime"]!));
                if (sec < s) break;
                double a = (double)e["start"]!, b = (double)e["end"]!;
                value = sec >= en ? b : a + (b - a) * (sec - s) / (en - s);
            }
            return value;
        });

    public IReadOnlyList<JsonNode> Notes(int line) => (Line(line)["notes"]?.AsArray() ?? []).Select(n => n!).ToList();

    /// <summary>note (打击前) 的世界坐标。</summary>
    public (double X, double Y) NoteWorld(int line, int note, double sec)
    {
        var n = Notes(line)[note];
        double hit = Sec(Beats(n["startTime"]!));
        double speed = (double)n["speed"]!, side = (int)n["above"]! == 1 ? 1 : -1;
        double yOffset = (double)n["yOffset"]!;
        double localX = (double)n["positionX"]! * 16 / 1350.0;
        double localY = side * speed * ((Floor(line, hit) - Floor(line, sec)) * 120 + yOffset) * 9 / 900.0;
        var (px, py) = WorldPosition(line, sec);
        double a = -WorldRotationRpe(line, sec) * Math.PI / 180;
        return (px + localX * Math.Cos(a) - localY * Math.Sin(a), py + localX * Math.Sin(a) + localY * Math.Cos(a));
    }

    public double NoteHitSec(int line, int note) => Sec(Beats(Notes(line)[note]["startTime"]!));
}
