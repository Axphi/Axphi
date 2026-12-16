using System.Globalization;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using Axphi.Presentation.Timeline;

namespace Axphi.Controls.Expressions;

/// <summary>
/// 表达式语法高亮的配色 (暗色背景 #141414 上, 参考 One Dark) 与绘制工具。
/// 记号由 <see cref="ExpressionTokenizer"/> 分出, 编辑框和表达式行用同一套颜色。
/// </summary>
internal static class ExpressionHighlighting
{
    /// <summary>代码字体 (编辑框与表达式行一致)。</summary>
    public const string CodeFontFamily = "Cascadia Mono, Consolas, Menlo, monospace";
    public const double CodeFontSize = 12;

    public static readonly IBrush Background = Brush("#141414");
    public static readonly IBrush Plain = Brush("#D4D8DF");
    public static readonly IBrush Selection = Brush("#3A4F6E");
    public static readonly IBrush CurrentLine = Brush("#1C2028");
    public static readonly IBrush Caret = Brush("#E6E6E6");

    private static readonly IBrush Keyword = Brush("#C678DD");
    private static readonly IBrush Literal = Brush("#D19A66");
    private static readonly IBrush Number = Brush("#D19A66");
    private static readonly IBrush StringBrush = Brush("#98C379");
    private static readonly IBrush Comment = Brush("#7F8794");
    private static readonly IBrush Operator = Brush("#56B6C2");
    private static readonly IBrush Punctuation = Brush("#9DA5B4");
    private static readonly IBrush Variable = Brush("#E06C75");
    private static readonly IBrush Function = Brush("#61AFEF");
    private static readonly IBrush MathBrush = Brush("#E5C07B");

    public static IBrush BrushOf(CodeTokenKind kind) => kind switch
    {
        CodeTokenKind.Keyword => Keyword,
        CodeTokenKind.Literal => Literal,
        CodeTokenKind.Number => Number,
        CodeTokenKind.String => StringBrush,
        CodeTokenKind.Comment => Comment,
        CodeTokenKind.Operator => Operator,
        CodeTokenKind.Punctuation => Punctuation,
        CodeTokenKind.Variable => Variable,
        CodeTokenKind.Function => Function,
        CodeTokenKind.Math => MathBrush,
        _ => Plain, // 标识符、成员名
    };

    private static readonly Typeface CodeTypeface = new(new FontFamily(CodeFontFamily));
    private static readonly Dictionary<(string, int), FormattedText> Cache = new();

    /// <summary>着好色的一行代码 (表达式行的预览), 按 (文字, 记号) 缓存。</summary>
    public static FormattedText LineText(string text, IReadOnlyList<CodeToken> tokens)
    {
        var hash = new HashCode();
        foreach (var t in tokens) hash.Add(t);
        var key = (text, hash.ToHashCode());
        if (Cache.TryGetValue(key, out var ft)) return ft;
        if (Cache.Count > 1000) Cache.Clear();
        ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, CodeTypeface, CodeFontSize, Plain);
        foreach (var t in tokens)
        {
            int s = Math.Clamp(t.Start, 0, text.Length), e = Math.Clamp(t.End, s, text.Length);
            if (e > s) ft.SetForegroundBrush(BrushOf(t.Kind), s, e - s);
        }
        Cache[key] = ft;
        return ft;
    }

    private static ImmutableSolidColorBrush Brush(string hex) => new(Color.Parse(hex));
}

/// <summary>
/// AvaloniaEdit 的着色器: 文本变化后整段重新分析 (表达式很短), 每一行按记号设置前景色。
/// 整段分析保证跨行的块注释、模板字符串颜色正确。
/// </summary>
internal sealed class ExpressionColorizer : DocumentColorizingTransformer
{
    private TextDocument? _document;
    private ITextSourceVersion? _version;
    private IReadOnlyList<CodeToken> _tokens = [];

    protected override void ColorizeLine(DocumentLine line)
    {
        var doc = CurrentContext.Document;
        if (!ReferenceEquals(doc, _document) || _version is null || !_version.Equals(doc.Version))
        {
            _document = doc;
            _version = doc.Version;
            _tokens = ExpressionTokenizer.Tokenize(doc.Text);
        }

        int lineStart = line.Offset, lineEnd = line.EndOffset;
        // 记号按位置排好序: 二分找到第一个结束在本行开头之后的记号
        int lo = 0, hi = _tokens.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (_tokens[mid].End <= lineStart) lo = mid + 1;
            else hi = mid;
        }
        for (int i = lo; i < _tokens.Count && _tokens[i].Start < lineEnd; i++)
        {
            var t = _tokens[i];
            int s = Math.Max(t.Start, lineStart), e = Math.Min(t.End, lineEnd);
            if (e <= s) continue;
            var brush = ExpressionHighlighting.BrushOf(t.Kind);
            ChangeLinePart(s, e, el => el.TextRunProperties.SetForegroundBrush(brush));
        }
    }
}
