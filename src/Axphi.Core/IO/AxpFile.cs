using System.IO.Compression;
using System.Text.Json;
using Axphi.Core.Model;

namespace Axphi.Core.IO;

/// <summary>
/// .axp 工程文件: 一个 zip, 包含
/// <c>chart.json</c> (谱面), <c>metadata.json</c> (编辑器状态与素材文件名), <c>audio</c>, <c>illustration</c>。
/// </summary>
public static class AxpFile
{
    /// <summary>
    /// 当前格式版本。旧版 (7fea886 及之前, WPF) 的工程没有此字段, 时间单位是 tick, 需要单独的迁移器。
    /// <list type="bullet">
    /// <item>2: 第一个新格式版本。</item>
    /// <item>3: 加入拍号表 <c>meters</c> 和双向关键帧的进入值 <c>in</c>。都是可省略的字段, 版本 2 的文件照常读
    /// (全曲 4/4, 没有双向关键帧); 提升版本是为了让旧程序拒绝打开新文件, 而不是悄悄丢掉进入值。</item>
    /// <item>4: 关键帧表达式 (关键帧的 <c>expr</c>、<c>inExpr</c>, 省略表示常量); 表达式缓动可带定义域
    /// <c>{"math": "sin(x)", "domain": [5, 10]}</c> (曲线按定义域归一化) 和截取倍数 <c>"limit"</c> (奇点附近的截取界限)。版本 2、3 的文件照常读;
    /// 旧程序会忽略这些字段而算错, 所以提升版本让它拒绝打开。</item>
    /// <item>5: (1) 拍号点可以在任何时刻 (落在小节中间时前一小节被截短), 位置存成时间引用 <c>"t": "R3:5"</c> (同关键帧),
    /// 不再是 B0 的拍 <c>"beat"</c>。版本 2~4 的文件照常读 (拍号点按旧规则整理到小节线上, 小节和原来一样)。
    /// (2) 判定线的 Hold 尾部 <c>holdTail</c> (<c>Fixed</c> = 不变, <c>Varying</c> = 变化; 省略 = 不变, 所以旧文件的线都是不变)。
    /// 旧程序读不到 <c>t</c>、会忽略 <c>holdTail</c> (再保存就把"变化"悄悄丢掉), 所以提升版本让它拒绝打开。</item>
    /// <item>6: BPM 关键帧可以带 BPM 曲线: 缓动 <c>e</c> (省略 = 定格)、等分数 <c>steps</c> (省略 = 16)、
    /// 采样方式 <c>blend</c> (省略 = 积分相等, 否则下和 0 → 上和 1 的比例)。版本 2~5 的文件照常读 (BPM 关键帧都是定格, 和原来一样);
    /// 旧程序会忽略这些字段, 把曲线当成定格 (之后所有 note 的时刻都变了), 所以提升版本让它拒绝打开。</item>
    /// <item>7: 尺子的标识只增不减: 新尺子的下一个编号 <c>nextRulerId</c> (删过尺子时才写出; 省略 = 现有尺子的最大编号 + 1)。
    /// 版本 2~6 的文件照常读; 旧程序会忽略它, 把删掉的尺子的标识再给新尺子, 所以提升版本让它拒绝打开。</item>
    /// <item>8: 表达式缓动可带幅度 <c>"k": [kx, ky]</c> (省略 = 1, 见 <see cref="Animation.MathEasing.AmplitudeX"/>): 公式两端值相同
    /// (例如 sin 在 [0, 2π] 上) 时, 前后关键帧值相同的段按 A + k·(f(x) − f(a)) 动。版本 2~7 的文件照常读 (幅度为 1; 旧版不接受两端值相同的公式,
    /// 所以旧文件里几乎没有这样的曲线); 旧程序会把这样的曲线当成错误 (按直线或原样求值), 所以提升版本让它拒绝打开。
    /// 同时默认定义域 [0, 1] 不再有特殊求值规则 (以前两端相同时按原样 f(t) 求值): 版本 2~7 的文件里这样的曲线读入时换成等价曲线
    /// (见 <see cref="Animation.MathEasing.UpgradeLegacy"/>, <see cref="ChartMapper.UpgradeLegacyEasings"/>)。</item>
    /// <item>9: 自由尺 (毫秒尺): 尺子可带种类 <c>"kind": "Free"</c> (省略 = 等分尺), 自由尺上的时间引用的局部坐标是离尺子起点的毫秒数。
    /// 版本 2~8 的文件照常读 (都是等分尺); 旧程序会忽略种类, 把自由尺当成整段 1 等分的尺子 (上面的时间全都错位), 所以提升版本让它拒绝打开。</item>
    /// <item>10: BPM 横幅可按秒等分，保存混合落点的先后顺序。旧工程的横幅仍按拍。</item>
    /// </list>
    /// </summary>
    public const int CurrentFormatVersion = 10;

    /// <summary>能读取的最低版本; 更低的是旧版 (WPF) 工程。</summary>
    public const int MinSupportedFormatVersion = 2;

    public const string Extension = ".axp";

    private const string ChartEntry = "chart.json";
    private const string MetadataEntry = "metadata.json";
    private const string AudioEntry = "audio";
    private const string IllustrationEntry = "illustration";

    public static void Save(Project project, Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);

        WriteJson(zip, ChartEntry, ChartMapper.ToDto(project.Chart), AxpJsonContext.Default.ChartDto);
        WriteJson(zip, MetadataEntry, new MetadataDto
        {
            FormatVersion = CurrentFormatVersion,
            Editor = project.Metadata,
            AudioFileName = project.Audio?.FileName,
            IllustrationFileName = project.Illustration?.FileName,
        }, AxpJsonContext.Default.MetadataDto);

        // 音频和图片本身已压缩, 再压一遍只浪费时间
        if (project.Audio is { } audio) WriteBytes(zip, AudioEntry, audio.Data);
        if (project.Illustration is { } ill) WriteBytes(zip, IllustrationEntry, ill.Data);
    }

    /// <summary>
    /// 深拷贝谱面 (经过存档格式), 给后台任务用, 避免与界面共用同一份谱面的求值缓存。
    /// 副本上没有挂接表达式, 需要的话由调用方重新挂接。
    /// </summary>
    public static Chart CloneChart(Chart chart) => ChartMapper.FromDto(ChartMapper.ToDto(chart));

    public static Project Load(Stream stream)
    {
        using var zip = ZipEntryNameEncoding.OpenRead(stream);

        var chartBytes = ReadBytes(zip, ChartEntry) ?? throw new InvalidDataException($"工程文件缺少 {ChartEntry}。");
        // 旧版 (WPF) 工程: 由调用方用 LegacyAxpImporter 转换 (转换结果没有文件路径, 不会被"保存"悄悄覆盖成新格式)
        if (Legacy.LegacyAxpImporter.IsLegacyChartJson(chartBytes)) throw new LegacyAxpFormatException();
        ReadOnlySpan<byte> chartJson = chartBytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? chartBytes.AsSpan(3) : chartBytes;
        var chartDto = JsonSerializer.Deserialize(chartJson, AxpJsonContext.Default.ChartDto)
                       ?? throw new InvalidDataException($"工程文件缺少 {ChartEntry}。");
        if (chartDto.FormatVersion > CurrentFormatVersion)
            throw new InvalidDataException($"工程文件版本 {chartDto.FormatVersion} 比当前程序支持的 {CurrentFormatVersion} 新, 请升级 Axphi。");

        var meta = ReadJson(zip, MetadataEntry, AxpJsonContext.Default.MetadataDto) ?? new MetadataDto();
        var audio = ReadBytes(zip, AudioEntry);
        var ill = ReadBytes(zip, IllustrationEntry);

        var chart = ChartMapper.FromDto(chartDto);
        // 元数据里还记着的尺子标识 (旧文件里可能有已经删掉的尺子): 新尺子不用它们
        foreach (var id in ProjectTimeRefs.RulerIdsInMetadata(meta.Editor)) chart.Rulers.ReserveId(id);
        return new Project
        {
            Chart = chart,
            Metadata = meta.Editor,
            Audio = audio is null ? null : new ProjectAsset(meta.AudioFileName ?? AudioEntry, audio),
            Illustration = ill is null ? null : new ProjectAsset(meta.IllustrationFileName ?? IllustrationEntry, ill),
        };
    }

    /// <summary>先写到同目录的临时文件再替换, 保存中途崩溃不会毁掉原文件。</summary>
    public static void Save(Project project, string path)
    {
        string full = Path.GetFullPath(path);
        string temp = full + ".saving";
        using (var fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            Save(project, fs);
        File.Move(temp, full, overwrite: true);
    }

    public static Project Load(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Load(fs);
    }

    private static void WriteJson<T>(ZipArchive zip, string name, T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info)
    {
        using var s = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        JsonSerializer.Serialize(s, value, info);
    }

    private static T? ReadJson<T>(ZipArchive zip, string name, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info)
    {
        var entry = zip.GetEntry(name);
        if (entry is null) return default;
        using var s = entry.Open();
        return JsonSerializer.Deserialize(s, info);
    }

    private static void WriteBytes(ZipArchive zip, string name, byte[] data)
    {
        using var s = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
        s.Write(data);
    }

    private static byte[]? ReadBytes(ZipArchive zip, string name)
    {
        var entry = zip.GetEntry(name);
        if (entry is null) return null;
        using var s = entry.Open();
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }
}

/// <summary>
/// 打开的是旧版 Axphi (WPF) 的工程 (chart.json 没有 formatVersion, 或低于 <see cref="AxpFile.MinSupportedFormatVersion"/>)。
/// 用 <see cref="Legacy.LegacyAxpImporter"/> 转换成新工程。
/// (<see cref="InvalidDataException"/> 是密封的, 所以派生自 <see cref="IOException"/>: 没有专门处理它的地方照样当作读取失败提示。)
/// </summary>
public sealed class LegacyAxpFormatException() : IOException("这是旧版 Axphi 的工程文件, 需要先转换成新格式。");
