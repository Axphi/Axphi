using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Scene;
using Axphi.Core.Timing;

namespace Axphi.Core.IO.Official;

/// <summary>导入选项。容差都以官谱单位计。</summary>
public sealed record OfficialImportOptions
{
    /// <summary>把烘焙的事件还原成带缓动的关键帧。关掉时每个事件端点一个线性关键帧 (调试用)。</summary>
    public bool FitCurves { get; init; } = true;

    /// <summary>拟合时允许用贝塞尔兜底 (否则只用线性和预设缓动, 拟合不上的地方多放关键帧)。</summary>
    public bool AllowBezier { get; init; } = true;

    /// <summary>位置容差 (屏幕比例)。</summary>
    public double PositionTolerance { get; init; } = 0.002;

    /// <summary>角度容差 (度)。</summary>
    public double RotationTolerance { get; init; } = 0.05;

    /// <summary>不透明度容差。</summary>
    public double OpacityTolerance { get; init; } = 1 / 255.0;

    /// <summary>
    /// 分析父子关系: 找出一起运动的判定线组, 各建一条"空对象线" (透明度 0 的普通判定线) 作为父级,
    /// 组内的线换算到它的局部坐标 (见 <see cref="NullParentAnalyzer"/>)。检测和换算用官谱事件的原始折线, 画面误差在上面的容差内。
    /// 需要 <see cref="FitCurves"/>。
    /// </summary>
    public bool AnalyzeParents { get; init; }

    /// <summary>
    /// 把官谱烘焙出的"1 T 线性斜坡" (前一帧与斜坡起点同值, 1 T 内变到下一个值) 合并成定格 + 跳变 (见 <see cref="KeyframeSimplifier.MergeUnitRamps"/>)。
    /// 整 T 时刻的值不变。
    /// </summary>
    public bool MergeUnitRamps { get; init; }

    /// <summary>进度回报 (可从后台线程调用)。</summary>
    public IProgress<ImportProgress>? Progress { get; init; }

    /// <summary>取消导入 (抛 <see cref="OperationCanceledException"/>)。</summary>
    public CancellationToken CancellationToken { get; init; }

    public static OfficialImportOptions Default { get; } = new();
}

/// <summary>导入报告: 统计与警告。</summary>
public sealed class OfficialImportReport
{
    public int FormatVersion { get; set; }
    public int LineCount { get; set; }
    public int NoteCount { get; set; }

    /// <summary>谱面采用的 BPM (各判定线 BPM 不同时, 其余判定线按此换算)。</summary>
    public double Bpm { get; set; }

    public CurveFitStats Move { get; } = new();
    public CurveFitStats Rotate { get; } = new();
    public CurveFitStats Disappear { get; } = new();

    /// <summary>速度事件数 → 速度关键帧数。</summary>
    public int SpeedEventsIn { get; set; }
    public int SpeedKeyframesOut { get; set; }

    /// <summary>带 floorPosition 的 note 数, 以及其中与速度积分不符的个数和最大偏差。</summary>
    public int FloorPositionChecked { get; set; }
    public int FloorPositionMismatches { get; set; }
    public double MaxFloorPositionError { get; set; }

    /// <summary>Hold 的 speed 与打击时线速不同的个数 (Axphi 里 Hold 长度由线速积分决定, 这些 Hold 的长度会不同)。</summary>
    public int HoldSpeedMismatches { get; set; }

    public List<string> Warnings { get; } = [];

    /// <summary>随谱面一起读入的文件 (info、音频、曲绘), 供界面提示。</summary>
    public List<string> LoadedFiles { get; } = [];

    /// <summary>分析父子关系后应用的线组 (每组一条空对象线), 按时间排序。</summary>
    public List<NullParentCandidate> ParentGroups { get; } = [];

    /// <summary>合并成定格的 1 T 斜坡数。</summary>
    public int MergedRamps { get; set; }

    public CurveFitStats TotalEvents
    {
        get
        {
            var s = new CurveFitStats();
            s.Add(Move); s.Add(Rotate); s.Add(Disappear);
            return s;
        }
    }

    public override string ToString()
    {
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"官谱 formatVersion {FormatVersion}: {LineCount} 条判定线, {NoteCount} 个 note, BPM {Bpm}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"移动: {Move}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"旋转: {Rotate}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"透明度: {Disappear}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"速度: 事件 {SpeedEventsIn} → 关键帧 {SpeedKeyframesOut}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"floorPosition: 检查 {FloorPositionChecked}, 不符 {FloorPositionMismatches}, 最大偏差 {MaxFloorPositionError:G4}");
        if (HoldSpeedMismatches > 0) sb.AppendLine(CultureInfo.InvariantCulture, $"Hold 速度与线速不同: {HoldSpeedMismatches}");
        if (ParentGroups.Count > 0)
            sb.AppendLine(CultureInfo.InvariantCulture, $"空对象线: {ParentGroups.Count} 条, 省下 {ParentGroups.Sum(g => g.SavedKeyframes)} 个关键帧");
        if (MergedRamps > 0) sb.AppendLine(CultureInfo.InvariantCulture, $"1 T 斜坡合并为定格: {MergedRamps}");
        foreach (var w in Warnings) sb.AppendLine(w);
        return sb.ToString();
    }
}

public sealed record OfficialImportResult(Project Project, OfficialImportReport Report);

/// <summary>谱面文件的格式。</summary>
public enum ChartFileFormat
{
    Unknown,

    /// <summary>Phigros 官谱 (formatVersion + judgeLineList)。</summary>
    Official,

    /// <summary>Re:PhiEdit (META + BPMList)。</summary>
    Rpe,
}

/// <summary>不是官谱 (例如 RPE 谱面)。(InvalidDataException 是密封的, 所以派生自 IOException。)</summary>
public sealed class NotOfficialChartException(string message, ChartFileFormat format) : IOException(message)
{
    public ChartFileFormat Format { get; } = format;
}

/// <summary>
/// 导入 Phigros 官谱 (formatVersion 3, 兼容 1) 为 Axphi 工程。
/// <para>换算: 时间 T = 1.875/bpm 秒 = 1/32 拍, 导入到节拍尺子 B0 上 (各线 BPM 不同时按谱面 BPM 精确换算);
/// 位置 (屏幕比例, x 从左、y 从下) → 世界坐标 (16×9, 原点居中); 角度 (度, 逆时针为正, 与 Axphi 相同);
/// 透明度原样; 速度事件 → 线速 (常值关键帧), 判定线用积分模式 (与 floorPosition 一致);
/// note positionX 1 = 0.9 单位; notesBelow → note 速度取负; Hold 的 note 速度取 ±1 (官谱 Hold 头只随线速移动)。</para>
/// <para>官谱的 offset (谱面时间 t 对应音频 t + offset) → 音频偏移 -offset。</para>
/// </summary>
public static class OfficialChartImporter
{
    /// <summary>每拍多少 T。</summary>
    public const double TicksPerBeat = 32;

    /// <summary>note positionX 的单位 (世界单位)。</summary>
    public const double NoteXUnit = 0.9;

    /// <summary>大于它的时间视为"永远" (官谱常用 1e9 / -999999 作哨兵), 不参与谱面时长。</summary>
    private const double SentinelTicks = 1e7;

    /// <summary>
    /// 分析父子关系时判断"一起动"的相对位置偏差 (世界单位)。用的是官谱事件的原始折线 (精确到浮点),
    /// 真正一起动的线偏差在 1e-4 以下, 所以可以很严, 避免把碰巧平行的线当成一组。
    /// </summary>
    public const double ParentRigidTolerance = 0.005;

    /// <summary>开启父子关系分析时, 拟合判定线占进度条的比例 (其余是分析)。</summary>
    private const double FitProgressShareWithParents = 0.35;

    // ================= 入口 =================

    /// <summary>
    /// 导入文件: .zip / .pez 为谱面包 (谱面 + 音频 + 曲绘 + info); 否则为谱面 json,
    /// 同目录下的 info.txt、音频、曲绘也一并读入 (见 <see cref="LoadSiblingAssets"/>)。
    /// </summary>
    public static OfficialImportResult ImportFile(string path, OfficialImportOptions? options = null)
    {
        options ??= OfficialImportOptions.Default;
        options.Progress?.Report(new ImportProgress("读取文件"));
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        OfficialImportResult result;
        if (IsZip(fs)) result = ImportPackage(fs, options);
        else
        {
            result = Import(fs, options);
            LoadSiblingAssets(path, result, options);
        }
        if (string.IsNullOrEmpty(result.Project.Chart.Info.SongName))
            result.Project.Chart.Info.SongName = Path.GetFileNameWithoutExtension(path);
        return result;
    }

    /// <summary>
    /// 谱面 json 同目录的资源: info.txt / info.yml (其中 Chart 指向别的谱面时忽略) 指定的音频和曲绘;
    /// 没有指定时, 取和谱面同名的音频 / 图片, 再不然目录里恰好只有一个音频 / 图片时取它。
    /// </summary>
    public static void LoadSiblingAssets(string chartPath, OfficialImportResult result, OfficialImportOptions? options = null)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(chartPath));
        if (dir is null || !Directory.Exists(dir)) return;
        options?.Progress?.Report(new ImportProgress("读取音频和曲绘"));
        var project = result.Project;
        string chartName = Path.GetFileName(chartPath);
        string[] files;
        try { files = Directory.GetFiles(dir); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }

        var info = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in new[] { "info.txt", "info.yml", "info.yaml" })
        {
            var infoPath = files.FirstOrDefault(f => Path.GetFileName(f).Equals(name, StringComparison.OrdinalIgnoreCase));
            if (infoPath is null) continue;
            try
            {
                var parsed = ParseInfo(Encoding.UTF8.GetString(SkipBom(File.ReadAllBytes(infoPath))));
                if (parsed.TryGetValue("chart", out var c) && c.Length > 0
                    && !Path.GetFileName(c).Equals(chartName, StringComparison.OrdinalIgnoreCase))
                    continue; // 这份 info 描述的是另一个谱面
                info = parsed;
                ApplyInfo(project.Chart.Info, info);
                result.Report.LoadedFiles.Add(Path.GetFileName(infoPath));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            break;
        }

        string? Pick(string[] keys, string[] exts)
        {
            foreach (var key in keys)
                if (info.TryGetValue(key, out var name) && name.Length > 0
                    && files.FirstOrDefault(f => Path.GetFileName(f).Equals(Path.GetFileName(name), StringComparison.OrdinalIgnoreCase)) is { } hit)
                    return hit;
            var candidates = files.Where(f => HasExtension(f, exts)).ToList();
            string stem = Path.GetFileNameWithoutExtension(chartName);
            return candidates.FirstOrDefault(f => Path.GetFileNameWithoutExtension(f).Equals(stem, StringComparison.OrdinalIgnoreCase))
                   ?? (candidates.Count == 1 ? candidates[0] : null);
        }

        ProjectAsset? Load(string? path)
        {
            if (path is null) return null;
            try
            {
                var asset = new ProjectAsset(Path.GetFileName(path), File.ReadAllBytes(path));
                result.Report.LoadedFiles.Add(asset.FileName);
                return asset;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                result.Report.Warnings.Add($"无法读取 {Path.GetFileName(path)}: {e.Message}");
                return null;
            }
        }

        options?.CancellationToken.ThrowIfCancellationRequested();
        project.Audio ??= Load(Pick(["song", "music"], AudioExtensions));
        project.Illustration ??= Load(Pick(["picture", "illustration", "background"], ImageExtensions));
    }

    public static OfficialImportResult Import(Stream json, OfficialImportOptions? options = null)
    {
        using var ms = new MemoryStream();
        json.CopyTo(ms);
        return Import(ms.ToArray(), options);
    }

    public static OfficialImportResult Import(string json, OfficialImportOptions? options = null) =>
        Import(Encoding.UTF8.GetBytes(json), options);

    public static OfficialImportResult Import(ReadOnlySpan<byte> utf8Json, OfficialImportOptions? options = null)
    {
        options?.Progress?.Report(new ImportProgress("解析谱面"));
        options?.CancellationToken.ThrowIfCancellationRequested();
        utf8Json = SkipBom(utf8Json);
        var format = DetectFormat(utf8Json);
        if (format != ChartFileFormat.Official)
            throw new NotOfficialChartException(format == ChartFileFormat.Rpe
                ? "这是 RPE (Re:PhiEdit) 格式的谱面, 不是官谱。"
                : "无法识别的谱面格式 (不是官谱)。", format);
        var dto = JsonSerializer.Deserialize(utf8Json, OfficialJsonContext.Default.OfficialChart)
                  ?? throw new InvalidDataException("谱面为空。");
        return Convert(dto, options ?? OfficialImportOptions.Default);
    }

    /// <summary>根据顶层字段判断谱面格式。不是合法 JSON 时返回 <see cref="ChartFileFormat.Unknown"/>。</summary>
    public static ChartFileFormat DetectFormat(ReadOnlySpan<byte> utf8Json)
    {
        utf8Json = SkipBom(utf8Json);
        bool hasVersion = false, hasLines = false, hasMeta = false, hasBpmList = false;
        try
        {
            var reader = new Utf8JsonReader(utf8Json, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return ChartFileFormat.Unknown;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                if (reader.ValueTextEquals("formatVersion"u8)) hasVersion = true;
                else if (reader.ValueTextEquals("judgeLineList"u8)) hasLines = true;
                else if (reader.ValueTextEquals("META"u8)) hasMeta = true;
                else if (reader.ValueTextEquals("BPMList"u8)) hasBpmList = true;
                if (!reader.Read()) break;
                reader.Skip();
            }
        }
        catch (JsonException)
        {
            return ChartFileFormat.Unknown;
        }
        if (hasMeta || hasBpmList) return ChartFileFormat.Rpe;
        if (hasVersion && hasLines) return ChartFileFormat.Official;
        return ChartFileFormat.Unknown;
    }

    // ================= 谱面包 =================

    private static readonly string[] AudioExtensions = [".ogg", ".mp3", ".wav", ".flac", ".m4a", ".aac"];
    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".webp", ".bmp"];

    /// <summary>
    /// 导入谱面包 (.zip / .pez): 按 info.txt / info.yml 找谱面、音频、曲绘; 没有 info 时按扩展名猜。
    /// 包里的谱面不是官谱时抛 <see cref="NotOfficialChartException"/>。
    /// </summary>
    public static OfficialImportResult ImportPackage(Stream stream, OfficialImportOptions? options = null)
    {
        options?.Progress?.Report(new ImportProgress("读取谱面包"));
        using var zip = ZipEntryNameEncoding.OpenRead(stream);
        var files = zip.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).ToList();

        var info = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var infoEntry = files.FirstOrDefault(e => e.Name.Equals("info.txt", StringComparison.OrdinalIgnoreCase))
                        ?? files.FirstOrDefault(e => e.Name.Equals("info.yml", StringComparison.OrdinalIgnoreCase)
                                                     || e.Name.Equals("info.yaml", StringComparison.OrdinalIgnoreCase));
        if (infoEntry is not null) info = ParseInfo(ReadText(infoEntry));

        ZipArchiveEntry? Find(params string[] keys)
        {
            foreach (var key in keys)
                if (info.TryGetValue(key, out var name) && name.Length > 0
                    && files.FirstOrDefault(e => e.Name.Equals(Path.GetFileName(name), StringComparison.OrdinalIgnoreCase)) is { } hit)
                    return hit;
            return null;
        }

        // 谱面: info 指定的, 否则包里第一个是官谱的 json
        byte[]? chartBytes = null;
        var chartFormat = ChartFileFormat.Unknown;
        string? packageWarning = null;
        if (Find("chart") is { } chartEntry)
        {
            chartBytes = ReadBytes(chartEntry);
            chartFormat = DetectFormat(chartBytes);
        }
        else
        {
            var officialNames = new List<string>();
            foreach (var e in files.Where(e => e.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
            {
                var bytes = ReadBytes(e);
                var f = DetectFormat(bytes);
                if (f == ChartFileFormat.Official) officialNames.Add(e.Name);
                if (chartBytes is null || f == ChartFileFormat.Official && chartFormat != ChartFileFormat.Official)
                {
                    chartBytes = bytes;
                    chartFormat = f;
                }
            }
            if (officialNames.Count > 1)
                packageWarning = $"谱面包里有 {officialNames.Count} 个谱面 ({string.Join(", ", officialNames)}), 导入了 {officialNames[0]}。";
        }
        if (chartBytes is null) throw new InvalidDataException("谱面包里没有谱面 (json)。");
        if (chartFormat != ChartFileFormat.Official)
            throw new NotOfficialChartException(chartFormat == ChartFileFormat.Rpe
                ? "谱面包里是 RPE (Re:PhiEdit) 格式的谱面, 不是官谱。"
                : "谱面包里的谱面不是官谱。", chartFormat);

        var result = Import(chartBytes, options);
        var project = result.Project;
        if (packageWarning is not null) result.Report.Warnings.Add(packageWarning);
        ApplyInfo(project.Chart.Info, info);
        if (infoEntry is not null) result.Report.LoadedFiles.Add(infoEntry.Name);

        options?.Progress?.Report(new ImportProgress("读取音频和曲绘"));
        options?.CancellationToken.ThrowIfCancellationRequested();
        var audio = Find("song", "music") ?? files.FirstOrDefault(e => HasExtension(e.Name, AudioExtensions));
        if (audio is not null)
        {
            project.Audio = new ProjectAsset(audio.Name, ReadBytes(audio));
            result.Report.LoadedFiles.Add(audio.Name);
        }
        var picture = Find("picture", "illustration", "background") ?? files.FirstOrDefault(e => HasExtension(e.Name, ImageExtensions));
        if (picture is not null)
        {
            project.Illustration = new ProjectAsset(picture.Name, ReadBytes(picture));
            result.Report.LoadedFiles.Add(picture.Name);
        }
        return result;
    }

    /// <summary>解析 info.txt (<c>Key: Value</c>) 或简单的 info.yml (<c>key: value</c>)。键不区分大小写。</summary>
    internal static Dictionary<string, string> ParseInfo(string text)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            string key = line[..colon].Trim();
            string value = line[(colon + 1)..].Trim();
            if (value.Length >= 2 && (value[0] == '"' && value[^1] == '"' || value[0] == '\'' && value[^1] == '\''))
                value = value[1..^1];
            dict.TryAdd(key, value);
        }
        return dict;
    }

    internal static void ApplyInfo(ChartInfo target, IReadOnlyDictionary<string, string> info)
    {
        if (info.TryGetValue("name", out var name) && name.Length > 0) target.SongName = name;
        if (info.TryGetValue("composer", out var composer)) target.Composer = composer;
        if (info.TryGetValue("charter", out var charter)) target.Charter = charter;
        if (info.TryGetValue("illustrator", out var illustrator)) target.Illustrator = illustrator;
        if (info.TryGetValue("level", out var level) && level.Length > 0)
        {
            // "AT Lv.15.8" / "IN Lv.14" / "SP Lv.?"
            var parts = level.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (Enum.TryParse<Difficulty>(parts[0], ignoreCase: true, out var diff) && Enum.IsDefined(diff))
            {
                target.Difficulty = diff;
                target.CustomDifficulty = null;
            }
            else target.CustomDifficulty = parts[0];
            var lvText = (parts.Length > 1 ? parts[1] : parts[0]).Replace("Lv.", "", StringComparison.OrdinalIgnoreCase).Trim();
            if (double.TryParse(lvText, NumberStyles.Float, CultureInfo.InvariantCulture, out double lv)) target.Level = lv;
        }
        if (info.TryGetValue("difficulty", out var d)
            && double.TryParse(d, NumberStyles.Float, CultureInfo.InvariantCulture, out double dv)) target.Level = dv;
    }

    private static bool IsZip(Stream s)
    {
        if (!s.CanSeek) return false;
        long pos = s.Position;
        Span<byte> head = stackalloc byte[4];
        int n = s.ReadAtLeast(head, 4, throwOnEndOfStream: false);
        s.Position = pos;
        return n == 4 && head[0] == 'P' && head[1] == 'K' && head[2] == 3 && head[3] == 4;
    }

    private static bool HasExtension(string name, string[] exts) =>
        exts.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    private static byte[] ReadBytes(ZipArchiveEntry entry)
    {
        using var s = entry.Open();
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    private static string ReadText(ZipArchiveEntry entry) => Encoding.UTF8.GetString(SkipBom(ReadBytes(entry)));

    private static ReadOnlySpan<byte> SkipBom(ReadOnlySpan<byte> s) =>
        s.Length >= 3 && s[0] == 0xEF && s[1] == 0xBB && s[2] == 0xBF ? s[3..] : s;

    // ================= 转换 =================

    internal static OfficialImportResult Convert(OfficialChart dto, OfficialImportOptions options)
    {
        var lines = dto.JudgeLineList ?? throw new InvalidDataException("谱面没有 judgeLineList。");
        bool hasFloorPosition = dto.FormatVersion != 1; // formatVersion 1 没有 floorPosition
        var report = new OfficialImportReport { FormatVersion = dto.FormatVersion, LineCount = lines.Count };
        if (dto.FormatVersion is not (1 or 3))
            report.Warnings.Add($"未知的 formatVersion {dto.FormatVersion}, 按 3 处理。");

        // 谱面 BPM: 判定线里最常见的 (同样多时取靠前的)
        double chartBpm = lines.Where(l => l.Bpm > 0 && double.IsFinite(l.Bpm))
            .GroupBy(l => l.Bpm).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
        if (chartBpm <= 0) chartBpm = 120;
        report.Bpm = chartBpm;
        if (lines.Any(l => l.Bpm != chartBpm))
            report.Warnings.Add($"各判定线 BPM 不同, 统一换算到 {chartBpm.ToString(CultureInfo.InvariantCulture)} BPM。");

        var chart = new Chart(chartBpm) { EasingDirection = EasingDirection.ToNext };
        bool analyzeParents = options.AnalyzeParents && options.FitCurves;
        double fitShare = analyzeParents ? FitProgressShareWithParents : 1;
        double maxMs = 0;
        int negativeOpacityLines = 0;
        for (int li = 0; li < lines.Count; li++)
        {
            options.CancellationToken.ThrowIfCancellationRequested();
            options.Progress?.Report(new ImportProgress($"拟合判定线 {li + 1} / {lines.Count}", fitShare * li / lines.Count));
            var src = lines[li];
            double lineBpm = src.Bpm > 0 && double.IsFinite(src.Bpm) ? src.Bpm : chartBpm;
            // 1 T = 1/32 拍 (线自己的 BPM) = chartBpm / (32 · lineBpm) 拍 (谱面 BPM)
            var tick = new TickConverter(lineBpm == chartBpm ? 1 / TicksPerBeat : chartBpm / (TicksPerBeat * lineBpm), lineBpm);
            var line = new JudgeLine { Name = $"{li + 1}", SpeedMode = SpeedMode.Integral };
            var p = line.Properties;

            ImportSpeed(src.SpeedEvents, p.Speed, tick, report, SpeedIntegrator.ReferenceBpm / chartBpm);
            ImportMove(src.JudgeLineMoveEvents, p.Position, tick, dto.FormatVersion == 1, options, report);
            ImportScalar(src.JudgeLineRotateEvents, p.Rotation, tick, options.RotationTolerance, options, report.Rotate);
            if (ImportScalar(src.JudgeLineDisappearEvents, p.Opacity, tick, options.OpacityTolerance, options, report.Disappear, clampNegative: true))
                negativeOpacityLines++;

            maxMs = Math.Max(maxMs, ImportNotes(src, line, tick, chart, hasFloorPosition, report));
            maxMs = Math.Max(maxMs, LastEventMs(src, tick));
            chart.AddLine(line);
        }
        if (negativeOpacityLines > 0)
            report.Warnings.Add($"{negativeOpacityLines} 条判定线的不透明度有负值, 已改为 0 (显示效果不变; 负值的特殊含义不支持)。");

        chart.Duration = TimeRef.Ms(Math.Max(1000, Math.Ceiling((maxMs + 2000) / 1000) * 1000));
        // 瞬间跳变 (前一个事件结束值 ≠ 后一个事件开始值) 拟合出同一时刻的两个关键帧, 合并成双向关键帧
        KeyframeJumps.NormalizeChart(chart);
        var project = new Project
        {
            Chart = chart,
            Metadata = { AudioOffsetMs = -dto.Offset * 1000 },
        };
        if (analyzeParents) ApplyParents(dto, chart, options, report, fitShare);
        if (options.MergeUnitRamps) MergeRamps(chart, report);
        return new OfficialImportResult(project, report);
    }

    /// <summary>
    /// 分析父子关系并应用: 候选按省下的关键帧从多到少, 取互不冲突的 (一条线只能有一个父级)。
    /// 检测和窗口内的换算用原始折线 (不拟合地再转换一遍), 关键帧结构用拟合结果。
    /// </summary>
    private static void ApplyParents(OfficialChart dto, Chart chart, OfficialImportOptions options, OfficialImportReport report, double progressFrom)
    {
        options.Progress?.Report(new ImportProgress("父子关系: 读取原始事件", progressFrom));
        var raw = Convert(dto, options with { FitCurves = false, AnalyzeParents = false, MergeUnitRamps = false, Progress = null }).Project.Chart;
        var parentOptions = NullParentOptions.Default with
        {
            PositionTolerance = options.PositionTolerance,
            RotationTolerance = options.RotationTolerance,
            RigidTolerance = ParentRigidTolerance,
            Progress = options.Progress is { } p ? new ScaledProgress(p, progressFrom, 1, "父子关系: ") : null,
            CancellationToken = options.CancellationToken,
        };
        var candidates = NullParentAnalyzer.Analyze(chart, parentOptions, raw);
        var chosen = new List<NullParentCandidate>();
        foreach (var c in candidates.OrderByDescending(c => c.SavedKeyframes).ThenBy(c => c.StartMs))
            if (!chosen.Any(x => x.ConflictsWith(c))) chosen.Add(c);
        if (chosen.Count == 0) return;
        chosen.Sort((a, b) => a.StartMs.CompareTo(b.StartMs));
        options.CancellationToken.ThrowIfCancellationRequested();
        new ApplyNullParentsCommand(chart, chosen).Execute();
        report.ParentGroups.AddRange(chosen);
    }

    /// <summary>把所有判定线位置、旋转、不透明度里的 1 T 线性斜坡合并成定格。</summary>
    private static void MergeRamps(Chart chart, OfficialImportReport report)
    {
        var changes = new List<KeyframeChange>();
        foreach (var line in chart.Lines)
        {
            var p = line.Properties;
            changes.AddRange(KeyframeSimplifier.MergeUnitRamps(p.Position, chart.Rulers));
            changes.AddRange(KeyframeSimplifier.MergeUnitRamps(p.Rotation, chart.Rulers));
            changes.AddRange(KeyframeSimplifier.MergeUnitRamps(p.Opacity, chart.Rulers));
        }
        if (changes.Count == 0) return;
        new KeyframesCommand("合并 1 T 斜坡", changes).Execute();
        report.MergedRamps = changes.Count / 2;
    }

    /// <summary>把子步骤的进度 (0..1) 映射到总进度的 [from, to], 阶段名加前缀。</summary>
    private sealed class ScaledProgress(IProgress<ImportProgress> inner, double from, double to, string prefix) : IProgress<ImportProgress>
    {
        public void Report(ImportProgress value) =>
            inner.Report(new ImportProgress(prefix + value.Stage, value.Fraction < 0 ? -1 : from + (to - from) * Math.Clamp(value.Fraction, 0, 1)));
    }

    /// <summary>T → 谱面拍 / 毫秒。</summary>
    private readonly record struct TickConverter(double BeatsPerTick, double LineBpm)
    {
        public TimeRef ToTime(double ticks) => TimeRef.Beat(ticks * BeatsPerTick);
        public double ToMs(double ticks) => ticks * 1.875 / LineBpm * 1000;
    }

    private static void ImportSpeed(List<OfficialSpeedEvent>? events, AnimatedProperty<double> speed, TickConverter tick, OfficialImportReport report, double scale)
    {
        speed.InitialValue = scale;
        if (events is null || events.Count == 0) return;
        var sorted = events.Where(e => double.IsFinite(e.StartTime) && double.IsFinite(e.Value)).OrderBy(e => e.StartTime).ToList();
        report.SpeedEventsIn += events.Count;
        var keys = new List<(double Time, double Value)>();
        foreach (var e in sorted)
            if (keys.Count == 0 || keys[^1].Value != e.Value) keys.Add((e.StartTime, e.Value));
        if (keys.Count == 0) return;
        if (keys.Count == 1)
        {
            speed.InitialValue = keys[0].Value * scale;
            return;
        }
        if (keys[0].Time < 0) keys[0] = (Math.Min(0, keys[1].Time), keys[0].Value);
        speed.SetAll(keys.Select(k => new Keyframe<double>(tick.ToTime(k.Time), k.Value * scale, Easing.Hold)));
        report.SpeedKeyframesOut += keys.Count;
    }

    private static void ImportMove(List<OfficialMoveEvent>? events, AnimatedProperty<Vec2> position, TickConverter tick,
        bool v1, OfficialImportOptions options, OfficialImportReport report)
    {
        if (events is null || events.Count == 0) return;
        var pieces = events.Select(e =>
        {
            if (!v1) return new LinearPiece(e.StartTime, e.EndTime, e.Start, e.End, e.Start2, e.End2);
            var (x0, y0) = UnpackV1(e.Start);
            var (x1, y1) = UnpackV1(e.End);
            return new LinearPiece(e.StartTime, e.EndTime, x0, x1, y0, y1);
        }).ToList();
        var fitter = new EventCurveFitter(options.PositionTolerance, options.PositionTolerance)
        {
            FitCurves = options.FitCurves,
            AllowBezier = options.AllowBezier,
        };
        var keys = fitter.Fit(pieces, report.Move);
        Apply(position, keys, tick, k => ScreenToWorld(k.X, k.Y));
    }

    /// <returns><paramref name="clampNegative"/> 时: 是否有负值被改成了 0。</returns>
    private static bool ImportScalar(List<OfficialValueEvent>? events, AnimatedProperty<double> property, TickConverter tick,
        double tolerance, OfficialImportOptions options, CurveFitStats stats, bool clampNegative = false)
    {
        if (events is null || events.Count == 0) return false;
        var pieces = events.Select(e => new LinearPiece(e.StartTime, e.EndTime, e.Start, e.End)).ToList();
        bool clamped = clampNegative && ClampNegative(pieces);
        var fitter = new EventCurveFitter(tolerance, 1)
        {
            FitCurves = options.FitCurves,
            AllowBezier = options.AllowBezier,
        };
        var keys = fitter.Fit(pieces, stats);
        Apply(property, keys, tick, k => k.X);
        return clamped;
    }

    /// <summary>
    /// 不透明度的负值 (有的编辑器用来隐藏 note 等) 改成 0: 整段为负的取 0; 跨过 0 的线性段在过零点处切开, 负的那半取 0,
    /// 所以显示出来的样子 (负值本来就画成透明) 不变。返回是否改动过。
    /// </summary>
    internal static bool ClampNegative(List<LinearPiece> pieces)
    {
        bool changed = false;
        for (int i = 0; i < pieces.Count; i++)
        {
            var p = pieces[i];
            if (p.X0 >= 0 && p.X1 >= 0) continue;
            changed = true;
            if (p.X0 <= 0 && p.X1 <= 0)
            {
                pieces[i] = p with { X0 = 0, X1 = 0 };
                continue;
            }
            double tz = p.T0 + (0 - p.X0) / (p.X1 - p.X0) * (p.T1 - p.T0); // 过零时刻
            if (p.X0 < 0)
            {
                pieces[i] = p with { T1 = tz, X0 = 0, X1 = 0 };
                pieces.Insert(++i, p with { T0 = tz, X0 = 0 });
            }
            else
            {
                pieces[i] = p with { T1 = tz, X1 = 0 };
                pieces.Insert(++i, p with { T0 = tz, X0 = 0, X1 = 0 });
            }
        }
        return changed;
    }

    private static void Apply<T>(AnimatedProperty<T> property, List<FitKey> keys, TickConverter tick, Func<FitKey, T> value) where T : struct
    {
        if (keys.Count == 0) return;
        if (keys.Count == 1)
        {
            property.InitialValue = value(keys[0]);
            return;
        }
        property.SetAll(keys.Select(k => new Keyframe<T>(tick.ToTime(k.Time), value(k), k.Easing)));
    }

    /// <summary>formatVersion 1 的移动事件把 x、y 打包成一个数: x = ⌊v / 1000⌋ / 880, y = (v mod 1000) / 520。</summary>
    internal static (double X, double Y) UnpackV1(double v)
    {
        double x = Math.Floor(v / 1000);
        double y = v - x * 1000;
        return (x / 880, y / 520);
    }

    /// <summary>屏幕比例 (x 从左, y 从下) → 世界坐标。</summary>
    public static Vec2 ScreenToWorld(double x, double y) =>
        new((x - 0.5) * SceneMetrics.Width, (y - 0.5) * SceneMetrics.Height);

    private static double ImportNotes(OfficialJudgeLine src, JudgeLine line, TickConverter tick, Chart chart, bool checkFloorPosition, OfficialImportReport report)
    {
        var all = (src.NotesAbove ?? []).Select(n => (Note: n, Below: false))
            .Concat((src.NotesBelow ?? []).Select(n => (Note: n, Below: true)))
            .Where(n => double.IsFinite(n.Note.Time))
            .OrderBy(n => n.Note.Time)
            .ToList();
        var integrator = new SpeedIntegrator(line.Properties.Speed);
        var time = chart.Time;
        double f0 = integrator.Integral(0, time);
        double maxMs = 0;
        int unknownTypes = 0;
        foreach (var (n, below) in all)
        {
            var kind = n.Type switch
            {
                1 => NoteKind.Tap,
                2 => NoteKind.Drag,
                3 => NoteKind.Hold,
                4 => NoteKind.Flick,
                _ => (NoteKind)0,
            };
            if (kind == 0) { unknownTypes++; kind = NoteKind.Tap; }
            var note = new Note(kind, tick.ToTime(n.Time));
            var np = note.Properties;
            if (n.PositionX != 0) np.Position.InitialValue = new Vec2(n.PositionX * NoteXUnit, 0);
            double hitMs = tick.ToMs(n.Time);
            double endMs = hitMs;
            double sign = below ? -1 : 1;
            if (kind == NoteKind.Hold)
            {
                double hold = Math.Max(0, double.IsFinite(n.HoldTime) ? n.HoldTime : 0);
                note.HoldEnd = tick.ToTime(n.Time + hold);
                endMs = tick.ToMs(n.Time + hold);
                // 官谱 Hold 头只随线速 (floorPosition) 移动, speed 只决定长度; Axphi 的长度由线速积分决定
                np.Speed.InitialValue = sign;
                double lineSpeed = line.Properties.Speed.Evaluate(hitMs, time) * chart.Tempo.InitialBpm / SpeedIntegrator.ReferenceBpm;
                if (Math.Abs(n.Speed - lineSpeed) > 1e-3 * Math.Max(1, Math.Abs(lineSpeed))) report.HoldSpeedMismatches++;
            }
            else
            {
                np.Speed.InitialValue = sign * (double.IsFinite(n.Speed) ? n.Speed : 1);
            }

            if (checkFloorPosition && n.FloorPosition is var fp && double.IsFinite(fp))
            {
                double expected = integrator.Integral(hitMs, time) - f0;
                double err = Math.Abs(expected - fp);
                report.FloorPositionChecked++;
                report.MaxFloorPositionError = Math.Max(report.MaxFloorPositionError, err);
                if (err > 1e-3 + 1e-5 * Math.Abs(fp)) report.FloorPositionMismatches++;
            }

            line.AddNote(note);
            report.NoteCount++;
            maxMs = Math.Max(maxMs, endMs);
        }
        if (unknownTypes > 0) report.Warnings.Add($"{unknownTypes} 个 note 的 type 未知, 按 Tap 导入。");
        return maxMs;
    }

    /// <summary>最后一个有意义的事件端点 (毫秒), 忽略哨兵时间。</summary>
    private static double LastEventMs(OfficialJudgeLine src, TickConverter tick)
    {
        double max = 0;
        void Take(double t)
        {
            if (double.IsFinite(t) && Math.Abs(t) < SentinelTicks) max = Math.Max(max, t);
        }
        foreach (var e in src.SpeedEvents ?? []) { Take(e.StartTime); Take(e.EndTime); }
        foreach (var e in src.JudgeLineMoveEvents ?? []) { Take(e.StartTime); Take(e.EndTime); }
        foreach (var list in new[] { src.JudgeLineRotateEvents, src.JudgeLineDisappearEvents })
            foreach (var e in list ?? []) { Take(e.StartTime); Take(e.EndTime); }
        return tick.ToMs(max);
    }
}
