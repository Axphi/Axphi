using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Axphi.Core.IO;

/// <summary>
/// 读 zip 用的条目名编码。没标 UTF-8 的条目名是压缩软件按它所在系统的代码页写的
/// (例如中文 Windows 上的 GBK), 按 UTF-8 解会变成乱码, 包里按文件名找资源也会找不到。
/// 依次尝试: 严格 UTF-8 → 本机 ANSI 代码页 (若是中日韩) → GBK → Shift-JIS → Big5 → 韩文 → Latin-1 保底 (不会出现 '?')。
/// 标了 UTF-8 的条目不经过它 (<see cref="ZipArchive"/> 直接按 UTF-8 解)。
/// </summary>
public sealed class ZipEntryNameEncoding : Encoding
{
    public static ZipEntryNameEncoding Instance { get; } = new();

    private static readonly Encoding[] Candidates = BuildCandidates();

    private ZipEntryNameEncoding() { }

    /// <summary>以只读方式打开 zip, 条目名用 <see cref="Instance"/> 解码。</summary>
    public static ZipArchive OpenRead(Stream stream, bool leaveOpen = true) =>
        new(stream, ZipArchiveMode.Read, leaveOpen, Instance);

    private static Encoding[] BuildCandidates()
    {
        RegisterProvider(CodePagesEncodingProvider.Instance);
        var pages = new List<int>();
        int ansi = CultureInfo.CurrentCulture.TextInfo.ANSICodePage;
        if (ansi is 932 or 936 or 949 or 950) pages.Add(ansi);
        foreach (int p in new[] { 936, 932, 950, 949 })
            if (!pages.Contains(p)) pages.Add(p);

        var list = new List<Encoding> { new UTF8Encoding(false, throwOnInvalidBytes: true) };
        foreach (int p in pages)
        {
            try { list.Add(GetEncoding(p, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)); }
            catch (Exception e) when (e is NotSupportedException or ArgumentException) { }
        }
        return [.. list];
    }

    /// <summary>按候选顺序解码, 第一个没有非法字节的胜出。</summary>
    public static string Decode(ReadOnlySpan<byte> bytes)
    {
        foreach (var enc in Candidates)
        {
            try { return enc.GetString(bytes); }
            catch (DecoderFallbackException) { }
        }
        return Latin1.GetString(bytes);
    }

    public override string EncodingName => "Zip entry name (UTF-8 / CJK code pages)";

    public override string GetString(byte[] bytes, int index, int count) => Decode(bytes.AsSpan(index, count));

    public override int GetCharCount(byte[] bytes, int index, int count) => Decode(bytes.AsSpan(index, count)).Length;

    public override int GetChars(byte[] bytes, int byteIndex, int byteCount, char[] chars, int charIndex)
    {
        var s = Decode(bytes.AsSpan(byteIndex, byteCount));
        s.CopyTo(0, chars, charIndex, s.Length);
        return s.Length;
    }

    // 写入 (本类只用于读, 写时按 UTF-8)
    public override int GetByteCount(char[] chars, int index, int count) => UTF8.GetByteCount(chars, index, count);
    public override int GetBytes(char[] chars, int charIndex, int charCount, byte[] bytes, int byteIndex) =>
        UTF8.GetBytes(chars, charIndex, charCount, bytes, byteIndex);

    public override int GetMaxByteCount(int charCount) => UTF8.GetMaxByteCount(charCount);

    /// <summary>每个字节最多解出一个字符 (UTF-8、双字节代码页、Latin-1 都是)。</summary>
    public override int GetMaxCharCount(int byteCount) => byteCount;
}
