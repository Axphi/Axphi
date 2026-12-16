using System.Text;
using System.Text.Json;
using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Core.IO.Legacy;

/// <summary>旧版工程的转换结果: 新工程 + 无法原样表达的内容的提示。</summary>
public sealed record LegacyImportResult(Project Project, IReadOnlyList<string> Warnings);

/// <summary>
/// 把旧版 Axphi (WPF, 7fea886 及之前) 的 .axp 工程转换成新工程。旧版工程也是 zip:
/// <c>chart.json</c> (谱面, 时间单位 tick), <c>metadata.json</c> (编辑器状态), <c>audio</c>, <c>illustration</c>。
/// <para>换算 (依据旧版 ChartRenderer / EasingUtils / TimeTickConverter / OfficialChartExporter):
/// <list type="bullet">
/// <item>时间: 1 tick = 1/32 拍, 时间统一放在 B0 上 (第 tick/32 拍)。旧版有 BPM 关键帧时忽略 InitialBpm, 从 (按时间最早的) 第一个关键帧的 BPM 开始计时,
/// 第 0 tick 及之前的其余关键帧不起作用; 转换后的 BPM 表按旧版的实际效果建立, 所以 tick 与拍一一对应。</item>
/// <item>坐标: 旧版画面也是 16×9、原点在中心。判定线的锚点、位置 +Y 向上, 角度逆时针为正, 与新版相同, 原样搬过来;
/// note 的锚点、位置 (旧版叫偏移) 在判定线的局部坐标里 +Y 向下、角度顺时针为正, 所以 Y 和角度取负。</item>
/// <item>不透明度: 旧版 0~100, 新版 0~1。</item>
/// <item>流速: 旧版速度 1 = 1080 高的画面每秒 648 像素 = 每秒 5.4 单位, 与新版相同。"Realtime" 为实时模式, 其他为积分模式。
/// note 的 CustomSpeed 是速度倍率 (新版 note 的速度)。</item>
/// <item>判定线存在区间: [StartTick, StartTick + DurationTicks]。</item>
/// <item>缓动: 贝塞尔照搬; 定格关键帧 → 常值缓动 (插值方向为 FromLast 时放在下一个关键帧上, 因为那一段用的是下一个关键帧的缓动)。</item>
/// <item>音频偏移: 旧版音频从第 AudioOffsetTicks tick 开始播放 (正数 = 音频推后), 换成毫秒; 音量 0~100 → 0~1。</item>
/// <item>表达式: 见 <see cref="LegacyExpressionConverter"/>。</item>
/// </list></para>
/// </summary>
public static class LegacyAxpImporter
{
    /// <summary>1 拍 = 32 tick。</summary>
    public const double TicksPerBeat = 32;

    private const string ChartEntry = "chart.json";
    private const string MetadataEntry = "metadata.json";

    public static LegacyImportResult ImportFile(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Import(fs);
    }

    public static LegacyImportResult Import(Stream stream)
    {
        using var zip = ZipEntryNameEncoding.OpenRead(stream);
        var chartBytes = ReadEntry(zip, ChartEntry) ?? throw new InvalidDataException($"工程文件缺少 {ChartEntry}。");
        var metaBytes = ReadEntry(zip, MetadataEntry);
        var audio = ReadEntry(zip, "audio");
        var illustration = ReadEntry(zip, "illustration");
        var result = Convert(chartBytes, metaBytes);
        var project = result.Project;
        if (audio is { Length: > 0 }) project.Audio = new ProjectAsset(GuessFileName("audio", audio), audio);
        if (illustration is { Length: > 0 }) project.Illustration = new ProjectAsset(GuessFileName("illustration", illustration), illustration);
        return result;
    }

    /// <summary>只转换谱面 (没有音频和曲绘)。<paramref name="metadataJson"/> 为 null 时按更早的工程处理 (偏移、音量在谱面里)。</summary>
    public static LegacyImportResult ImportJson(string chartJson, string? metadataJson = null) =>
        Convert(Encoding.UTF8.GetBytes(chartJson), metadataJson is null ? null : Encoding.UTF8.GetBytes(metadataJson));

    /// <summary>
    /// chart.json 是否是旧版的格式: 没有 formatVersion, 或者不是整数 (旧版写的是字符串 "1.0", 放在最后), 或者低于
    /// <see cref="AxpFile.MinSupportedFormatVersion"/>。新版第一个字段就是 formatVersion, 所以通常只看一眼开头。
    /// 不是 JSON 对象的返回 false (交给正常的读取流程报错)。
    /// </summary>
    public static bool IsLegacyChartJson(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(StripBom(json), new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        try
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return false;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                bool version = reader.ValueTextEquals("formatVersion"u8);
                reader.Read();
                if (version)
                    return reader.TokenType != JsonTokenType.Number
                           || !reader.TryGetDouble(out double v) || v < AxpFile.MinSupportedFormatVersion;
                reader.Skip();
            }
            return reader.TokenType == JsonTokenType.EndObject;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static LegacyImportResult Convert(byte[] chartJson, byte[]? metadataJson)
    {
        var chart = JsonSerializer.Deserialize(StripBom(chartJson), LegacyJsonContext.Default.LegacyChartDto)
                    ?? throw new InvalidDataException("旧版工程的谱面数据无效。");
        var meta = metadataJson is null ? null : JsonSerializer.Deserialize(StripBom(metadataJson), LegacyJsonContext.Default.LegacyMetadataDto);
        var converter = new Converter(chart, meta);
        var project = converter.Run();
        return new LegacyImportResult(project, converter.Warnings);
    }

    private static ReadOnlySpan<byte> StripBom(ReadOnlySpan<byte> s) => s.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? s[3..] : s;

    private static byte[]? ReadEntry(System.IO.Compression.ZipArchive zip, string name)
    {
        var entry = zip.GetEntry(name);
        if (entry is null) return null;
        using var s = entry.Open();
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>旧版不存素材的文件名, 按文件头补上扩展名。</summary>
    internal static string GuessFileName(string stem, byte[] data)
    {
        ReadOnlySpan<byte> d = data;
        string ext = d switch
        {
            _ when d.StartsWith("OggS"u8) => ".ogg",
            _ when d.StartsWith("RIFF"u8) && d.Length >= 12 && d[8..12].SequenceEqual("WAVE"u8) => ".wav",
            _ when d.StartsWith("fLaC"u8) => ".flac",
            _ when d.StartsWith("ID3"u8) || (d.Length >= 2 && d[0] == 0xFF && (d[1] & 0xE0) == 0xE0) => ".mp3",
            _ when d.Length >= 4 && d[0] == 0x89 && d[1..4].SequenceEqual("PNG"u8) => ".png",
            _ when d.Length >= 3 && d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF => ".jpg",
            _ when d.StartsWith("RIFF"u8) && d.Length >= 12 && d[8..12].SequenceEqual("WEBP"u8) => ".webp",
            _ when d.StartsWith("BM"u8) => ".bmp",
            _ => "",
        };
        return stem + ext;
    }

    /// <summary>相同的提示合并, 附上次数。</summary>
    private sealed class WarningList : ICollection<string>
    {
        private readonly Dictionary<string, int> _counts = [];
        private readonly List<string> _order = [];

        public void Add(string message)
        {
            if (_counts.TryAdd(message, 1)) _order.Add(message);
            else _counts[message]++;
        }

        public IReadOnlyList<string> Messages => _order.Select(m => _counts[m] > 1 ? $"{m} (×{_counts[m]})" : m).ToList();

        public int Count => _order.Count;
        public bool IsReadOnly => false;
        public void Clear() { _counts.Clear(); _order.Clear(); }
        public bool Contains(string item) => _counts.ContainsKey(item);
        public void CopyTo(string[] array, int arrayIndex) => _order.CopyTo(array, arrayIndex);
        public bool Remove(string item) => _counts.Remove(item) && _order.Remove(item);
        public IEnumerator<string> GetEnumerator() => _order.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class Converter(LegacyChartDto src, LegacyMetadataDto? meta)
    {
        private readonly WarningList _warnings = new();
        private readonly Chart _chart = new();
        private LegacyExpressionConverter.BpmContext _bpm;
        private bool _illegal;

        public IReadOnlyList<string> Warnings => _warnings.Messages;

        private static TimeRef T(double tick) => TimeRef.Beat(tick / TicksPerBeat);

        public Project Run()
        {
            ConvertInfo();
            ConvertTempo();
            _chart.EasingDirection = src.KeyFrameEasingDirection == 0 ? EasingDirection.FromPrevious : EasingDirection.ToNext;

            double durationTicks = meta is { TotalDurationTicks: > 0 } ? meta.TotalDurationTicks : src.Duration > 0 ? src.Duration : 10000;
            _chart.Duration = T(durationTicks);

            ConvertLines(durationTicks);
            if (_illegal)
            {
                _chart.IsIllegalMode = true;
                _warnings.Add("旧工程用到了缩放 (±100% 以外) 或 note 的不透明度 (新版里属于非法属性), 已打开非法模式。");
            }
            _chart.Normalize();
            KeyframeJumps.NormalizeChart(_chart); // 同一时刻的两个关键帧 → 双向关键帧

            return new Project { Chart = _chart, Metadata = ConvertMetadata(durationTicks) };
        }

        private void ConvertInfo()
        {
            var info = _chart.Info;
            info.SongName = !string.IsNullOrEmpty(src.SoneName) ? src.SoneName : src.SongName ?? string.Empty;
            info.Difficulty = src.Rank switch
            {
                0 => Difficulty.EZ,
                1 => Difficulty.HD,
                2 => Difficulty.IN,
                3 => Difficulty.AT,
                _ => Difficulty.EZ,
            };
            if (src.Rank is < 0 or > 3) _warnings.Add($"未知的难度 {src.Rank}, 已改为 EZ。");
            info.CustomDifficulty = string.IsNullOrWhiteSpace(src.CustomRank) ? null : src.CustomRank;
            info.Level = double.IsFinite(src.Level) ? src.Level : 0;
            info.Composer = src.Composer ?? string.Empty;
            info.Charter = src.Charter ?? string.Empty;
            info.Illustrator = src.Illustrator ?? string.Empty;
        }

        /// <summary>按旧版 TimeTickConverter 的实际效果建立 BPM 表。</summary>
        private void ConvertTempo()
        {
            var keys = (src.BpmKeyFrames ?? []).ToList();
            int invalid = keys.RemoveAll(k => !double.IsFinite(k.Value) || k.Value <= 0 || !double.IsFinite(k.Time));
            if (invalid > 0) _warnings.Add($"有 {invalid} 个 BPM 关键帧的值无效 (≤ 0), 已删除。");
            if (!IsSorted(keys)) _warnings.Add("BPM 关键帧没有按时间排序 (旧版按列表顺序换算时间, 结果不可预料), 已按时间排序。");
            keys = [.. keys.OrderBy(k => k.Time)];

            double initial = double.IsFinite(src.InitialBpm) && src.InitialBpm > 0 ? src.InitialBpm : 120;
            if (keys.Count == 0)
            {
                _chart.Tempo.InitialBpm = initial;
            }
            else
            {
                // 旧版: 有关键帧时起步 BPM 是第一个关键帧的值 (不管它在哪个时刻), 第 0 tick 及之前的关键帧都跳过
                double start = keys[0].Value;
                if (keys[0].Time > 0 && start != initial)
                    _warnings.Add($"旧版在有 BPM 关键帧时忽略初始 BPM ({initial:0.###}), 从第一个 BPM 关键帧的值 ({start:0.###}) 开始计时; 已按旧版的实际效果转换。");
                int skipped = keys.Skip(1).Count(k => k.Time <= 0);
                if (skipped > 0) _warnings.Add($"第 0 tick 及之前有多个 BPM 关键帧, 旧版只用第一个, 其余 {skipped} 个已删除。");
                _chart.Tempo.InitialBpm = start;
                _chart.Tempo.SetKeyframes(keys.Where(k => k.Time > 0).Select(k => new TempoKeyframe(T(k.Time), k.Value)));
            }

            // 表达式里的 bpm (旧版 ResolveBpmAtTick) 与计时用的不完全一样: 初始值是 InitialBpm, 关键帧全部参与
            _bpm = new(src.InitialBpm, keys.Select(k => (k.Time, k.Value)).ToList());
        }

        private static bool IsSorted<T>(List<LegacyKeyFrameDto<T>> keys)
        {
            for (int i = 1; i < keys.Count; i++)
                if (keys[i].Time < keys[i - 1].Time) return false;
            return true;
        }

        // ================= 判定线 =================

        private void ConvertLines(double durationTicks)
        {
            var srcLines = src.JudgementLines ?? [];
            var idMap = new Dictionary<string, string>(StringComparer.Ordinal); // 旧 ID → 新 ID
            var created = new List<(JudgeLine Line, string? Parent)>();
            for (int i = 0; i < srcLines.Count; i++)
            {
                var s = srcLines[i];
                // 保留旧 ID (表达式里的 line("…") 可能用到); 空的或重复的重新分配
                bool keep = !string.IsNullOrWhiteSpace(s.ID) && !idMap.ContainsKey(s.ID);
                string id = keep ? s.ID! : Guid.NewGuid().ToString("N");
                if (keep) idMap[id] = id;
                else if (!string.IsNullOrWhiteSpace(s.ID)) _warnings.Add("有判定线的 ID 重复, 已重新分配 (旧版的父子关系和表达式只认第一条)。");

                var line = new JudgeLine
                {
                    Id = id,
                    Name = string.IsNullOrWhiteSpace(s.Name) ? $"判定线 {i + 1}" : s.Name,
                    SpeedMode = s.SpeedMode == "Realtime" ? SpeedMode.Realtime : SpeedMode.Integral,
                    Start = s.StartTick > 0 ? T(s.StartTick) : null,
                };
                double endTick = s.StartTick + s.DurationTicks;
                if (endTick < durationTicks) line.End = T(endTick);

                var ap = s.AnimatableProperties ?? new LegacyAnimatablePropertiesDto();
                var p = line.Properties;
                Vec(ap.Anchor, p.Anchor, new Vec2(0, 0), v => v, LegacyExpressionTarget.LineAnchor);
                Vec(ap.Offset, p.Position, new Vec2(0, 0), v => v, LegacyExpressionTarget.LinePosition);
                // 判定线缩放只是翻转 (始终 ±1) 时合法模式也能表示
                if (Vec(ap.Scale, p.Scale, new Vec2(1, 1), v => v, LegacyExpressionTarget.LineScale) && !SignScale.IsSignOnly(p.Scale)) _illegal = true;
                Scalar(ap.Rotation, p.Rotation, 0, v => v, LegacyExpressionTarget.LineRotation);
                Scalar(ap.Opacity, p.Opacity, 100, v => v / 100, LegacyExpressionTarget.LineOpacity);
                Scalar(new LegacyScalarPropertyDto
                {
                    InitialValue = s.InitialSpeed,
                    KeyFrames = s.SpeedKeyFrames,
                    ExpressionEnabled = s.SpeedExpressionEnabled,
                    ExpressionText = s.SpeedExpressionText,
                }, p.Speed, 1, v => v, LegacyExpressionTarget.LineSpeed);

                var noteIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var n in s.Notes ?? []) line.AddNote(ConvertNote(n, noteIds));

                _chart.AddLine(line);
                created.Add((line, s.ParentLineId));
            }

            foreach (var (line, parent) in created)
            {
                if (string.IsNullOrWhiteSpace(parent)) continue;
                if (!idMap.TryGetValue(parent, out var parentId))
                {
                    _warnings.Add("有判定线的父线不存在, 已取消父子关系 (旧版也会忽略)。");
                    continue;
                }
                if (parentId == line.Id) continue; // 旧版忽略以自己为父线
                try
                {
                    _chart.SetParent(line, parentId);
                }
                catch (InvalidOperationException)
                {
                    _warnings.Add("判定线的父子关系成环, 已取消其中一条线的父级 (旧版对环的处理不可预料)。");
                }
            }
        }

        private Note ConvertNote(LegacyNoteDto s, HashSet<string> usedIds)
        {
            var kinds = (s.KindKeyFrames ?? []).ToList();
            if (!IsSorted(kinds)) _warnings.Add("note 种类的关键帧没有按时间排序, 已排序。");
            kinds = [.. kinds.OrderBy(k => k.Time)];

            var note = new Note(Kind(s.InitialKind), T(s.HitTime)) { Name = s.Name ?? string.Empty };
            if (!string.IsNullOrWhiteSpace(s.ID) && usedIds.Add(s.ID)) note.Id = s.ID;
            else if (!string.IsNullOrWhiteSpace(s.ID)) _warnings.Add("有 note 的 ID 重复, 已重新分配。");
            foreach (var k in kinds) note.Properties.Kind.Add(new Keyframe<NoteKind>(T(k.Time), Kind(k.Value), Easing.Hold));

            // 旧版只有当前种类是 Hold 时才用 HoldDuration (至少 1 tick)
            if (Kind(s.InitialKind) == NoteKind.Hold || kinds.Any(k => Kind(k.Value) == NoteKind.Hold))
                note.HoldEnd = T(s.HitTime + Math.Max(1, double.IsFinite(s.HoldDuration) ? s.HoldDuration : 1));

            if (s.CustomSpeed is { } speed && double.IsFinite(speed)) note.Properties.Speed.InitialValue = speed;

            var ap = s.AnimatableProperties ?? new LegacyAnimatablePropertiesDto();
            var p = note.Properties;
            static Vec2 FlipY(Vec2 v) => new(v.X, -v.Y);
            Vec(ap.Anchor, p.Anchor, new Vec2(0, 0), FlipY, LegacyExpressionTarget.NoteAnchor);
            Vec(ap.Offset, p.Position, new Vec2(0, 0), FlipY, LegacyExpressionTarget.NotePosition);
            if (Vec(ap.Scale, p.Scale, new Vec2(1, 1), v => v, LegacyExpressionTarget.NoteScale)) _illegal = true;
            Scalar(ap.Rotation, p.Rotation, 0, v => -v, LegacyExpressionTarget.NoteRotation);
            if (Scalar(ap.Opacity, p.Opacity, 100, v => v / 100, LegacyExpressionTarget.NoteOpacity)) _illegal = true;
            return note;
        }

        private NoteKind Kind(int legacy)
        {
            switch (legacy)
            {
                case 0: return NoteKind.Tap;
                case 1: return NoteKind.Hold;
                case 2: return NoteKind.Drag;
                case 3: return NoteKind.Flick;
                default:
                    _warnings.Add($"未知的 note 种类 {legacy}, 已改为 Tap。");
                    return NoteKind.Tap;
            }
        }

        // ================= 属性 =================

        /// <summary>转换一个二维属性。返回它是否偏离了旧版的默认值 (用于判断是否用到了非法属性)。</summary>
        private bool Vec(LegacyVecPropertyDto? s, AnimatedProperty<Vec2> target, Vec2 defaultOld, Func<Vec2, Vec2> map, LegacyExpressionTarget kind)
        {
            if (s is null) return false;
            static Vec2 V(LegacyVecDto? v, Vec2 fallback) => v is null ? fallback : new Vec2(Finite(v.X), Finite(v.Y));
            var initial = V(s.InitialValue, defaultOld);
            target.InitialValue = map(initial);
            var keys = (s.KeyFrames ?? []).Where(k => double.IsFinite(k.Time)).ToList();
            target.SetAll(Keyframes(keys, k => map(V(k.Value, new Vec2(0, 0)))));
            Expression(s.ExpressionText, s.ExpressionEnabled, target, kind);
            return initial != defaultOld || keys.Any(k => V(k.Value, new Vec2(0, 0)) != defaultOld) || HasExpression(s.ExpressionText, s.ExpressionEnabled);
        }

        private bool Scalar(LegacyScalarPropertyDto? s, AnimatedProperty<double> target, double defaultOld, Func<double, double> map, LegacyExpressionTarget kind)
        {
            if (s is null) return false;
            double initial = s.InitialValue is { } v && double.IsFinite(v) ? v : defaultOld;
            target.InitialValue = map(initial);
            var keys = (s.KeyFrames ?? []).Where(k => double.IsFinite(k.Time)).ToList();
            target.SetAll(Keyframes(keys, k => map(Finite(k.Value))));
            Expression(s.ExpressionText, s.ExpressionEnabled, target, kind);
            return initial != defaultOld || keys.Any(k => Finite(k.Value) != defaultOld) || HasExpression(s.ExpressionText, s.ExpressionEnabled);
        }

        private static double Finite(double v) => double.IsFinite(v) ? v : 0;

        private static bool HasExpression(string? text, bool enabled) => enabled && !string.IsNullOrWhiteSpace(text);

        /// <summary>
        /// 关键帧 → 新关键帧。旧版求值 (EasingUtils): 第一个之前取第一个的值, 最后一个之后取最后一个的值;
        /// 中间用 (插值方向 ToNext) 左边关键帧或 (FromLast) 右边关键帧的贝塞尔; 左边关键帧是定格时保持不变。
        /// </summary>
        private List<Keyframe<TValue>> Keyframes<TDto, TValue>(List<LegacyKeyFrameDto<TDto>> keys, Func<LegacyKeyFrameDto<TDto>, TValue> value)
            where TValue : struct
        {
            if (!IsSorted(keys)) _warnings.Add("有属性的关键帧没有按时间排序 (旧版的求值结果不可预料), 已排序。");
            var sorted = keys.OrderBy(k => k.Time).ToList();
            bool fromPrevious = _chart.EasingDirection == EasingDirection.FromPrevious;
            var result = new List<Keyframe<TValue>>(sorted.Count);
            for (int i = 0; i < sorted.Count; i++)
            {
                var k = sorted[i];
                var easing = fromPrevious
                    ? (i > 0 && sorted[i - 1].IsFreezeKeyframe ? Easing.Hold : Bezier(k.Easing))
                    : (k.IsFreezeKeyframe ? Easing.Hold : Bezier(k.Easing));
                result.Add(new Keyframe<TValue>(T(k.Time), value(k), easing));
            }
            return result;
        }

        private Easing Bezier(LegacyBezierDto? e)
        {
            if (e is null) return Easing.Linear;
            if (!double.IsFinite(e.Y1) || !double.IsFinite(e.Y2) || !double.IsFinite(e.X1) || !double.IsFinite(e.X2))
            {
                _warnings.Add("有贝塞尔缓动的控制点不是有限数, 已改为线性。");
                return Easing.Linear;
            }
            double x1 = Math.Clamp(e.X1, 0, 1), x2 = Math.Clamp(e.X2, 0, 1);
            if (x1 != e.X1 || x2 != e.X2) _warnings.Add("有贝塞尔缓动的 X 超出 [0, 1], 已截断。");
            if (x1 == e.Y1 && x2 == e.Y2) return Easing.Linear; // 包括旧版默认的 (0.5, 0.5, 0.5, 0.5)
            return new BezierEasing(x1, e.Y1, x2, e.Y2);
        }

        private void Expression(string? text, bool enabled, IExpressionTarget target, LegacyExpressionTarget kind)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            target.ExpressionText = LegacyExpressionConverter.Convert(text, kind, _bpm, _warnings);
            target.ExpressionEnabled = enabled;
        }

        // ================= 编辑器状态 =================

        private ProjectMetadata ConvertMetadata(double durationTicks)
        {
            var m = new ProjectMetadata();
            double offsetTicks = meta?.AudioOffsetTicks ?? src.Offset ?? 0;
            double volume = meta?.AudioVolume ?? src.AudioVolume ?? 100;
            // 旧版: 音频从第 AudioOffsetTicks tick (按 BPM 换成秒) 开始播放
            if (double.IsFinite(offsetTicks)) m.AudioOffsetMs = _chart.Time.ToMs(T(offsetTicks));
            if (double.IsFinite(volume)) m.AudioVolume = Math.Clamp(volume / 100, 0, 1);
            if (volume > 100) _warnings.Add($"旧版音量 {volume:0.#}% 超过 100%, 新版最大 100%。");
            if (meta is null) return m;

            m.AudioTrackExpanded = meta.IsAudioTrackExpanded;
            m.AudioTrackLocked = meta.IsAudioTrackLocked;
            if (double.IsFinite(meta.PlayheadTimeSeconds) && meta.PlayheadTimeSeconds > 0) m.PlayheadMs = meta.PlayheadTimeSeconds * 1000;
            if (double.IsFinite(meta.PlaybackSpeed) && meta.PlaybackSpeed > 0) m.PlaybackSpeed = meta.PlaybackSpeed;
            m.PreservePitch = meta.PreserveAudioPitch;
            if (double.IsFinite(meta.BackgroundDimOpacity)) m.BackgroundDim = Math.Clamp(meta.BackgroundDimOpacity, 0, 1);

            double ws = meta.WorkspaceStartTick, we = meta.WorkspaceEndTick;
            if (double.IsFinite(ws) && double.IsFinite(we) && we > ws)
            {
                if (ws > 0) m.WorkAreaStart = T(ws);
                if (we < durationTicks) m.WorkAreaEnd = T(we);
            }
            return m;
        }
    }
}
