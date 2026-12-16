using System.Text.Json;
using System.Text.Json.Serialization;
using Axphi.Core.Animation;
using Axphi.Core.IO;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Axphi.Presentation.Easings;

/// <summary>收藏的一条缓动曲线。</summary>
public sealed partial class EasingFavorite(string name, Easing easing) : ObservableObject
{
    [ObservableProperty] private string _name = name;

    public Easing Easing { get; } = easing;

    public string ToolTip => EasingText.Format(Easing);

    public override string ToString() => Name;
}

/// <summary>
/// 缓动收藏的读写: 存在 %APPDATA%/Axphi/easing-favorites.json, 与工程无关 (所有工程共用)。
/// 文件格式: <c>[{"name": "...", "easing": [x1, y1, x2, y2]}, ...]</c>, 缓动与工程文件同样的紧凑形式。
/// </summary>
public sealed class EasingFavoritesStore
{
    public EasingFavoritesStore(string? path = null)
    {
        FilePath = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Axphi", "easing-favorites.json");
    }

    public string FilePath { get; }

    /// <summary>
    /// 读取收藏。逐条容错: 认不出的条目 (例如新版本才有的缓动类型) 跳过, 其余照常读。
    /// 有条目被跳过或整个文件读不了时, 先把原文件另存为 .bak (下次保存会覆盖原文件, 不能让收藏无声丢失)。
    /// 文件不存在或损坏时返回空列表 (不阻止启动)。
    /// </summary>
    public List<EasingFavorite> Load()
    {
        string text;
        try
        {
            if (!File.Exists(FilePath)) return [];
            text = File.ReadAllText(FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        var result = new List<EasingFavorite>();
        bool lost = false;
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) lost = true;
            else
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    try
                    {
                        var d = el.Deserialize(EasingFavoritesJsonContext.Default.FavoriteDto);
                        if (d?.Easing is { } e) result.Add(new EasingFavorite(d.Name ?? "", e));
                        else lost = true;
                    }
                    catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException or NotSupportedException)
                    {
                        lost = true;
                    }
                }
        }
        catch (JsonException)
        {
            lost = true;
        }
        if (lost) Backup();
        return result;
    }

    /// <summary>原文件另存为 .bak (已有就加序号)。失败就算了。</summary>
    private void Backup()
    {
        try
        {
            string bak = FilePath + ".bak";
            for (int n = 1; File.Exists(bak); n++) bak = $"{FilePath}.{n}.bak";
            File.Copy(FilePath, bak);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>保存收藏。写入失败 (只读、被占用) 时返回 false。</summary>
    public bool Save(IEnumerable<EasingFavorite> favorites)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var dtos = favorites.Select(f => new FavoriteDto { Name = f.Name, Easing = f.Easing }).ToList();
            File.WriteAllText(FilePath, JsonSerializer.Serialize(dtos, EasingFavoritesJsonContext.Default.ListFavoriteDto));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

internal sealed class FavoriteDto
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("easing")]
    [JsonConverter(typeof(EasingJsonConverter))]
    public Easing? Easing { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(List<FavoriteDto>))]
[JsonSerializable(typeof(FavoriteDto))]
internal sealed partial class EasingFavoritesJsonContext : JsonSerializerContext;
