using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Scene;
using Axphi.Core.Timing;

namespace Axphi.Core.IO.Rpe;

/// <summary>
/// RPE 与 Axphi 的单位换算。
/// <list type="bullet">
/// <item>RPE 画布 1350×900, 原点在中心, +Y 向上; Axphi 世界 16×9。x 乘 16/1350, y 乘 9/900 (与 Phira 一样按屏幕宽高分别缩放)。</item>
/// <item>RPE 角度顺时针为正, Axphi 逆时针为正: 取负。</item>
/// <item>RPE 不透明度 0~255, Axphi 0~1。</item>
/// <item>RPE 速度 1 = 每秒 120 像素 (900 高画布, 见 RPE 说明书), 即每秒 1.2 世界单位; Axphi 速度 1 = 每秒 5.4 单位。所以 RPE 速度 × 2/9。
/// (Phira 用的经验值 10/45/0.83175 ≈ 120.2 像素/秒, 差 0.2%。)</item>
/// </list>
/// </summary>
public static class RpeUnits
{
    public const double CanvasWidth = 1350;
    public const double CanvasHeight = 900;
    public const double XScale = SceneMetrics.Width / CanvasWidth;
    public const double YScale = SceneMetrics.Height / CanvasHeight;
    public const double SpeedPixelsPerSecond = 120;
    public const double SpeedScale = SpeedPixelsPerSecond * YScale / SceneMetrics.FlowPerSecond;

    /// <summary>RPE 从这个版本起速度事件可以带缓动 (Phira 的 Modern 模式); 之前只有线性。</summary>
    public const int EasedSpeedVersion = 170;
}

/// <summary>导入/导出结果附带的提示 (不支持的功能、近似处理)。</summary>
public sealed class RpeWarnings
{
    private readonly Dictionary<string, int> _counts = [];
    private readonly List<string> _order = [];

    public void Add(string message, int count = 1)
    {
        if (!_counts.TryAdd(message, count)) _counts[message] += count;
        else _order.Add(message);
    }

    public IReadOnlyList<string> Messages =>
        _order.Select(m => _counts[m] > 1 ? $"{m} (×{_counts[m]})" : m).ToList();
}

public sealed record RpeImportResult(Project Project, IReadOnlyList<string> Warnings);

/// <summary>
/// 导入 Re:PhiEdit (RPE) 谱面 (.json) 或谱面包 (.pez / .zip: info.txt + 谱面 + 音乐 + 曲绘)。
/// <para>事件 → 关键帧: 每个事件在开始、结束处各一个关键帧, 开始关键帧带事件的缓动, 事件之间保持 (定格)。
/// 多个事件层求和: 某个区间里只有一层在变 (或变化的几层缓动相同) 时结果仍是那条缓动, 精确;
/// 否则在该区间内自适应采样成线性关键帧 (误差: 位置 0.003 单位, 角度 0.05°, 不透明度 0.002, 速度 0.001)。</para>
/// <para>easingLeft/Right ≠ [0,1] 导入为数学表达式缓动 (精确)。贝塞尔事件 → 贝塞尔缓动。</para>
/// <para>father → 父判定线。RPE 的子线默认不继承父线旋转 (只有位置随父线旋转), Axphi 的子线完整继承变换,
/// 所以 rotateWithFather 为 false 时从子线角度里减去父线的 (RPE 意义上的) 世界角度。</para>
/// <para>速度: 判定线用积分模式。1.7 (RPEVersion ≥ 170) 之前的速度事件只有线性, 缓动被忽略 (与 Phira 一致)。</para>
/// </summary>
public static class RpeChartImporter
{
    private static readonly double[] PositionTolerance = [0.003, 0.003];
    private static readonly double[] RotationTolerance = [0.05];
    private static readonly double[] OpacityTolerance = [0.002];
    private static readonly double[] SpeedTolerance = [0.001];
    private static readonly double[] ScaleTolerance = [0.001, 0.001];

    /// <summary>导入谱面 JSON (没有音乐和曲绘)。</summary>
    public static RpeImportResult Import(string json) => Import(RpeJson.Parse(json));

    public static RpeImportResult Import(RpeChart rpe)
    {
        var warnings = new RpeWarnings();
        var project = ToProject(rpe, warnings);
        return new RpeImportResult(project, warnings.Messages);
    }

    /// <summary>按扩展名导入: .json 为谱面, 其他 (.pez / .zip) 为谱面包。</summary>
    public static RpeImportResult ImportFile(string path)
    {
        if (string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase))
            return Import(File.ReadAllText(path));
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return ImportPackage(fs);
    }

    /// <summary>导入谱面包 (zip)。有 info.txt 时按它找谱面、音乐、曲绘, 否则找第一个 RPE 谱面 JSON, 素材按 META 里的文件名找。</summary>
    public static RpeImportResult ImportPackage(Stream stream)
    {
        using var zip = ZipEntryNameEncoding.OpenRead(stream);
        var info = ReadInfo(zip);
        RpeChart? rpe = null;
        if (info.TryGetValue("Chart", out var chartName) && FindEntry(zip, chartName) is { } chartEntry)
            rpe = RpeJson.Parse(ReadText(chartEntry));
        else
        {
            string? officialHint = null;
            foreach (var e in zip.Entries.Where(e => e.FullName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
            {
                var text = ReadText(e);
                try { rpe = RpeJson.Parse(text); break; }
                catch (InvalidDataException ex) { officialHint ??= ex.Message; }
                catch (System.Text.Json.JsonException) { }
            }
            if (rpe is null) throw new InvalidDataException(officialHint ?? "谱面包里没有找到 RPE 谱面 (.json)。");
        }

        var warnings = new RpeWarnings();
        var project = ToProject(rpe, warnings);
        var ci = project.Chart.Info;
        if (string.IsNullOrEmpty(ci.SongName) && info.TryGetValue("Name", out var name)) ci.SongName = name;
        if (string.IsNullOrEmpty(ci.Composer) && info.TryGetValue("Composer", out var composer)) ci.Composer = composer;
        if (string.IsNullOrEmpty(ci.Charter) && info.TryGetValue("Charter", out var charter)) ci.Charter = charter;
        if (string.IsNullOrEmpty(ci.Illustrator) && info.TryGetValue("Illustrator", out var ill)) ci.Illustrator = ill;
        if (info.TryGetValue("Level", out var level) && (string.IsNullOrWhiteSpace(rpe.Meta.Level) || rpe.Meta.Level == "0"))
            ApplyLevel(ci, level);

        var songName = info.GetValueOrDefault("Song") ?? rpe.Meta.Song;
        var picName = info.GetValueOrDefault("Picture") ?? rpe.Meta.Background;
        if (!string.IsNullOrEmpty(songName) && FindEntry(zip, songName) is { } song)
            project.Audio = new ProjectAsset(Path.GetFileName(song.FullName), ReadBytes(song));
        else if (!string.IsNullOrEmpty(songName)) warnings.Add($"谱面包里没有音乐文件 {songName}。");
        if (!string.IsNullOrEmpty(picName) && FindEntry(zip, picName) is { } pic)
            project.Illustration = new ProjectAsset(Path.GetFileName(pic.FullName), ReadBytes(pic));
        return new RpeImportResult(project, warnings.Messages);
    }

    private static Dictionary<string, string> ReadInfo(ZipArchive zip)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var entry = zip.Entries.FirstOrDefault(e => string.Equals(Path.GetFileName(e.FullName), "info.txt", StringComparison.OrdinalIgnoreCase));
        if (entry is null) return result;
        foreach (var raw in ReadText(entry).Split('\n'))
        {
            var line = raw.Trim();
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            result[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }
        return result;
    }

    private static ZipArchiveEntry? FindEntry(ZipArchive zip, string name) =>
        zip.GetEntry(name)
        ?? zip.Entries.FirstOrDefault(e => string.Equals(e.FullName, name, StringComparison.OrdinalIgnoreCase))
        ?? zip.Entries.FirstOrDefault(e => string.Equals(Path.GetFileName(e.FullName), Path.GetFileName(name), StringComparison.OrdinalIgnoreCase));

    private static string ReadText(ZipArchiveEntry e)
    {
        using var s = e.Open();
        using var r = new StreamReader(s, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return r.ReadToEnd();
    }

    private static byte[] ReadBytes(ZipArchiveEntry e)
    {
        using var s = e.Open();
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    // ================= 谱面 =================

    public static Project ToProject(RpeChart rpe, RpeWarnings warnings)
    {
        var bpms = rpe.BpmList.OrderBy(b => b.StartTime.Beats).ToList();
        double initialBpm = bpms.Count > 0 && bpms[0].StartTime.Beats <= 0 ? bpms[0].Bpm : bpms.Count > 0 ? bpms[0].Bpm : 120;
        if (!(initialBpm > 0)) initialBpm = 120;
        var chart = new Chart(initialBpm) { EasingDirection = EasingDirection.ToNext };
        var keys = new List<TempoKeyframe>();
        foreach (var (t, bpm) in bpms.Skip(bpms.Count > 0 && bpms[0].StartTime.Beats <= 0 ? 1 : 0))
        {
            if (!double.IsFinite(bpm) || bpm <= 0) { warnings.Add("忽略了非正的 BPM。"); continue; }
            keys.Add(new TempoKeyframe(TimeRef.Beat(t.Beats), bpm));
        }
        chart.Tempo.SetKeyframes(keys);

        var ctx = new Context(chart, rpe, warnings);
        var lines = new List<JudgeLine>();
        for (int i = 0; i < rpe.Lines.Count; i++) lines.Add(ctx.ConvertLine(i));

        // 线组: 用到了多个组时建成同名的线组 (文件夹)
        var usedGroups = rpe.Lines.Select(l => l.Group).Distinct().ToList();
        var folders = new Dictionary<int, LineGroup>();
        if (usedGroups.Count > 1)
            foreach (int g in usedGroups.Order())
            {
                var folder = new LineGroup { Name = g >= 0 && g < rpe.Groups.Count && rpe.Groups[g].Length > 0 ? rpe.Groups[g] : $"组 {g}" };
                chart.Layout.Add(folder);
                folders[g] = folder;
            }
        for (int i = 0; i < lines.Count; i++)
            chart.AddLine(lines[i], folders.GetValueOrDefault(rpe.Lines[i].Group));

        for (int i = 0; i < lines.Count; i++)
        {
            int f = rpe.Lines[i].Father;
            if (f < 0) continue;
            if (f >= lines.Count || f == i) { warnings.Add("忽略了指向不存在判定线的 father。"); continue; }
            try { chart.SetParent(lines[i], lines[f].Id); }
            catch (InvalidOperationException) { warnings.Add("忽略了形成循环的 father。"); }
        }

        // 合成长度: 内容结束后留 1 秒; META.duration (音乐长度) 更长时用它
        double endMs = Math.Max(ctx.MaxMs, (rpe.Meta.Duration ?? 0) * 1000) + 1000;
        chart.Duration = TimeRef.Ms(Math.Ceiling(Math.Max(endMs, 10_000)));

        var info = chart.Info;
        info.SongName = rpe.Meta.Name;
        info.Composer = rpe.Meta.Composer;
        info.Charter = rpe.Meta.Charter;
        info.Illustrator = rpe.Meta.Illustration;
        ApplyLevel(info, rpe.Meta.Level);

        if (ctx.IllegalUsed)
        {
            chart.IsIllegalMode = true;
            warnings.Add("谱面用到了 note 大小/透明度/可见时间或判定线缩放, 已开启非法模式。");
        }
        foreach (var l in rpe.Lines)
        {
            foreach (var u in l.Unsupported) warnings.Add($"不支持判定线的 {u}, 已忽略。");
            if (Math.Abs(l.BpmFactor - 1) > 1e-9) warnings.Add("不支持 bpmfactor ≠ 1 (与 Phira 一样忽略)。");
            if (l.ZOrder != 0) warnings.Add("不支持 zOrder, 已忽略。");
            if (!l.IsCover) warnings.Add("不支持 isCover = 0 (线下方的 note 也显示), 已忽略。");
            foreach (var n in l.Notes)
                foreach (var u in n.Unsupported) warnings.Add($"不支持 note 的 {u}, 已忽略。");
        }

        KeyframeJumps.NormalizeChart(chart); // 事件首尾不相接处的跳变 → 双向关键帧
        var project = new Project { Chart = chart };
        project.Metadata.AudioOffsetMs = -rpe.Meta.Offset;
        return project;
    }

    /// <summary>
    /// "AT Lv.15.8" → 难度 AT, 定数 15.8; "SP? Lv.15" → 自定义难度 "SP?", 定数 15; 纯数字 → 定数;
    /// 其他 (如 "SP Lv.?") → 整段作为自定义等级文本 (导出时原样写回)。
    /// </summary>
    internal static void ApplyLevel(ChartInfo info, string? level)
    {
        if (string.IsNullOrWhiteSpace(level)) return;
        var m = Regex.Match(level.Trim(), @"^(EZ|HD|IN|AT|SP|Legacy)\b\s*(?:Lv\.?\s*)?([0-9]+(?:\.[0-9]+)?)?\s*$", RegexOptions.IgnoreCase);
        if (m.Success && Enum.TryParse<Difficulty>(m.Groups[1].Value, true, out var d))
        {
            info.Difficulty = d;
            info.CustomDifficulty = null;
            if (m.Groups[2].Success) info.Level = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            return;
        }
        if (double.TryParse(level, NumberStyles.Float, CultureInfo.InvariantCulture, out double lv)) { info.Level = lv; return; }
        var custom = Regex.Match(level.Trim(), @"^(.+?)\s+Lv\.?\s*([0-9]+(?:\.[0-9]+)?)$", RegexOptions.IgnoreCase);
        if (custom.Success)
        {
            info.CustomDifficulty = custom.Groups[1].Value;
            info.Level = double.Parse(custom.Groups[2].Value, CultureInfo.InvariantCulture);
            return;
        }
        info.CustomDifficulty = level.Trim();
    }

    private sealed class Context(Chart chart, RpeChart rpe, RpeWarnings warnings)
    {
        private readonly TempoMap _tempo = chart.Tempo;
        private readonly Dictionary<int, List<(Curve Curve, double Coef)>> _worldRotation = [];
        private bool _negativeAlphaWarned;

        public double MaxMs { get; private set; }
        public bool IllegalUsed { get; private set; }

        private CurveTime At(RpeTime t)
        {
            double beat = t.Beats;
            double ms = _tempo.BeatToMs(beat);
            if (double.IsFinite(ms)) MaxMs = Math.Max(MaxMs, ms);
            return new CurveTime(beat, ms);
        }

        private double MsToBeat(double ms) => _tempo.MsToBeat(ms);

        /// <summary>一层事件 → 曲线 (RPE 单位)。</summary>
        private Curve ToCurve(List<RpeEvent>? events, bool linearOnly = false)
        {
            if (events is null || events.Count == 0) return Curve.Const(0);
            var segs = new List<Segment>(events.Count);
            foreach (var e in events.OrderBy(e => e.StartTime.Beats))
            {
                var t0 = At(e.StartTime);
                var t1 = At(e.EndTime);
                if (t1.Ms < t0.Ms) t1 = t0;
                segs.Add(new Segment(t0, t1, e.Start, e.End, linearOnly ? LinearSeg.Instance : EaseOf(e)));
            }
            return new Curve(segs, segs[0].V0);
        }

        private static SegEase EaseOf(RpeEvent e)
        {
            if (e.Bezier)
            {
                var p = e.BezierPoints;
                return new BezierSeg(Math.Clamp(p[0], 0, 1), double.IsFinite(p[1]) ? p[1] : 0, Math.Clamp(p[2], 0, 1), double.IsFinite(p[3]) ? p[3] : 1);
            }
            var preset = RpeEasings.ToPreset(e.EasingType);
            if (preset is null) return LinearSeg.Instance;
            double l = Math.Clamp(e.EasingLeft, 0, 1), r = Math.Clamp(e.EasingRight, 0, 1);
            return RpeEasings.IsFullRange(l, r) ? new PresetSeg(preset.Value, 0, 1) : new PresetSeg(preset.Value, l, r);
        }

        private IEnumerable<Curve> Layers(RpeLine line, Func<RpeEventLayer, List<RpeEvent>?> get, bool linearOnly = false) =>
            line.EventLayers.Select(get).Where(e => e is { Count: > 0 }).Select(e => ToCurve(e, linearOnly));

        /// <summary>RPE 意义上的世界角度 (顺时针, 度): 自身各层之和, rotateWithFather 时再加父线的世界角度。</summary>
        private List<(Curve Curve, double Coef)> WorldRotation(int index, HashSet<int>? visiting = null)
        {
            if (_worldRotation.TryGetValue(index, out var cached)) return cached;
            var line = rpe.Lines[index];
            var terms = Layers(line, l => l.Rotate).Select(c => (c, 1.0)).ToList();
            visiting ??= [];
            visiting.Add(index);
            if (line.RotateWithFather && line.Father >= 0 && line.Father < rpe.Lines.Count && !visiting.Contains(line.Father))
                terms.AddRange(WorldRotation(line.Father, visiting));
            _worldRotation[index] = terms;
            return terms;
        }

        private bool HasValidFather(int index)
        {
            var visited = new HashSet<int> { index };
            for (int f = rpe.Lines[index].Father; f >= 0; f = rpe.Lines[f].Father)
                if (f >= rpe.Lines.Count || !visited.Add(f)) return false;
            return true;
        }

        public JudgeLine ConvertLine(int index)
        {
            var src = rpe.Lines[index];
            var line = new JudgeLine
            {
                Name = string.IsNullOrWhiteSpace(src.Name) || src.Name == "Untitled" ? $"{index + 1}" : src.Name,
                SpeedMode = SpeedMode.Integral,
            };
            var p = line.Properties;

            // 位置
            var xs = Layers(src, l => l.MoveX).ToList();
            var ys = Layers(src, l => l.MoveY).ToList();
            var pos = Curve.Merge([.. xs, .. ys], 2, v =>
            {
                double x = 0, y = 0;
                for (int i = 0; i < xs.Count; i++) x += v[i];
                for (int i = 0; i < ys.Count; i++) y += v[xs.Count + i];
                return [x * RpeUnits.XScale, y * RpeUnits.YScale];
            }, PositionTolerance, MsToBeat, _tempo.Segments);
            CurveKeyframes.Apply(p.Position, pos[0], pos[1]);

            // 角度 (父线不传旋转时减去父线世界角度)
            var rot = Layers(src, l => l.Rotate).Select(c => (c, 1.0)).ToList();
            if (src.Father >= 0 && !src.RotateWithFather && HasValidFather(index))
                rot.AddRange(WorldRotation(src.Father).Select(t => (t.Curve, -t.Coef)));
            var coefs = rot.Select(t => t.Item2).ToArray();
            var rotation = Curve.Merge(rot.Select(t => t.Item1).ToList(), 1, v =>
            {
                double s = 0;
                for (int i = 0; i < v.Length; i++) s += coefs[i] * v[i];
                return [-s];
            }, RotationTolerance, MsToBeat, _tempo.Segments);
            CurveKeyframes.Apply(p.Rotation, rotation[0]);

            // 不透明度
            var alphas = Layers(src, l => l.Alpha).ToList();
            var opacity = Curve.Merge(alphas, 1, v => [v.Sum() / 255.0], OpacityTolerance, MsToBeat, _tempo.Segments);
            if (!_negativeAlphaWarned && HasNegative(opacity[0]))
            {
                warnings.Add("不支持负数不透明度的特殊含义 (隐藏 note 等), 按 0 处理。");
                _negativeAlphaWarned = true;
            }
            CurveKeyframes.Apply(p.Opacity, opacity[0]); // 没有不透明度事件时为 0 (与 Phira 一样)

            // 速度
            bool eased = rpe.Meta.RpeVersion >= RpeUnits.EasedSpeedVersion;
            var speeds = Layers(src, l => l.Speed, linearOnly: !eased).ToList();
            var speed = Curve.Merge(speeds, 1, v => [v.Sum() * RpeUnits.SpeedScale], SpeedTolerance, MsToBeat, _tempo.Segments);
            CurveKeyframes.Apply(p.Speed, speed[0].ConvertSpeed(_tempo, true, SpeedTolerance[0])); // 没有速度事件时为 0

            // 缩放 (extended)
            if (src.ScaleX is { Count: > 0 } || src.ScaleY is { Count: > 0 })
            {
                var sx = src.ScaleX is { Count: > 0 } ? ToCurve(src.ScaleX) : Curve.Const(1);
                var sy = src.ScaleY is { Count: > 0 } ? ToCurve(src.ScaleY) : Curve.Const(1);
                var scale = Curve.Merge([sx, sy], 2, v => [v[0], v[1]], ScaleTolerance, MsToBeat, _tempo.Segments);
                CurveKeyframes.Apply(p.Scale, scale[0], scale[1]);
                if (p.Scale.IsAnimated || p.Scale.InitialValue != Vec2.One) IllegalUsed = true;
            }

            foreach (var n in src.Notes) line.AddNote(ConvertNote(n));
            return line;
        }

        private static bool HasNegative(Curve c) =>
            c.IsEmpty ? c.Constant < 0 : c.Segments.Any(s => s.V0 < 0 || s.V1 < 0);

        private Note ConvertNote(RpeNote n)
        {
            var kind = n.Type switch
            {
                1 => NoteKind.Tap,
                2 => NoteKind.Hold,
                3 => NoteKind.Flick,
                4 => NoteKind.Drag,
                _ => (NoteKind?)null,
            };
            if (kind is null) warnings.Add($"未知的 note 类型 {n.Type}, 按 Tap 处理。");
            var hit = At(n.StartTime);
            var note = new Note(kind ?? NoteKind.Tap, TimeRef.Beat(hit.Beat));
            if (kind == NoteKind.Hold)
            {
                var end = At(n.EndTime);
                note.HoldEnd = TimeRef.Beat(Math.Max(end.Beat, hit.Beat));
            }
            double side = n.Above == 1 ? 1 : -1;
            var np = note.Properties;
            np.Speed.InitialValue = n.Speed * side;
            // yOffset 沿 note 的来向, 与 Phira 一样乘 note 速度
            np.Position.InitialValue = new Vec2(n.PositionX * RpeUnits.XScale, n.YOffset * RpeUnits.YScale * n.Speed * side);
            np.IsFake.InitialValue = n.IsFake;
            if (Math.Abs(n.Size - 1) > 1e-9)
            {
                np.Scale.InitialValue = new Vec2(n.Size, 1);
                IllegalUsed = true;
            }
            double alpha = Math.Clamp(n.Alpha, 0, 255) / 255.0;
            if (alpha < 1)
            {
                np.Opacity.InitialValue = alpha;
                IllegalUsed = true;
            }
            // 可见时间: 打击前 visibleTime 秒才出现
            double appearMs = hit.Ms - n.VisibleTime * 1000;
            if (appearMs > 0 && double.IsFinite(appearMs))
            {
                var t = TimeRef.Beat(MsToBeat(appearMs));
                np.Opacity.SetAll([new Keyframe<double>(t, 0, Easing.Hold), new Keyframe<double>(t, alpha, Easing.Hold)]);
                IllegalUsed = true;
            }
            return note;
        }
    }
}
