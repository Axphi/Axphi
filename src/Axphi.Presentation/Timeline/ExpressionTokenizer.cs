namespace Axphi.Presentation.Timeline;

/// <summary>表达式代码里一段文字的种类 (语法高亮用)。</summary>
public enum CodeTokenKind
{
    /// <summary>普通标识符 (用户自己的变量等)。</summary>
    Identifier,
    /// <summary>关键字: var return if function ...</summary>
    Keyword,
    /// <summary>字面量关键字: true false null undefined NaN Infinity this。</summary>
    Literal,
    Number,
    /// <summary>字符串、模板字符串和正则表达式。</summary>
    String,
    /// <summary>行注释和块注释。</summary>
    Comment,
    /// <summary>运算符: + - * / = == =&gt; ?: ...</summary>
    Operator,
    /// <summary>括号、逗号、分号、点。</summary>
    Punctuation,
    /// <summary>Axphi 提供的量: value time sec beat bpm self thisLine parent。</summary>
    Variable,
    /// <summary>Axphi 提供的函数: line vec add sub mul div lerp clamp len rotate。</summary>
    Function,
    /// <summary>Math 和 Math.xxx。</summary>
    Math,
    /// <summary>点后面的成员名 (例如 self.rotation 的 rotation)。</summary>
    Member,
}

/// <summary>一段带种类的文字: 在文本里的起点和长度。</summary>
public readonly record struct CodeToken(int Start, int Length, CodeTokenKind Kind)
{
    public int End => Start + Length;
}

/// <summary>
/// 表达式 (JavaScript) 的简单词法分析, 给编辑框和表达式行的语法高亮用。
/// 只分出颜色需要的种类, 不做语法检查; 未闭合的字符串、注释也照常着色到行尾 / 文本末尾。
/// 空白不产生记号。
/// </summary>
public static class ExpressionTokenizer
{
    /// <summary>表达式能用的量 (见 ExpressionRuntime)。</summary>
    public static readonly IReadOnlySet<string> Variables =
        new HashSet<string>(StringComparer.Ordinal) { "value", "time", "sec", "beat", "bpm", "self", "thisLine", "parent" };

    /// <summary>表达式能用的函数 (见 ExpressionRuntime 的 Prelude)。</summary>
    public static readonly IReadOnlySet<string> Functions =
        new HashSet<string>(StringComparer.Ordinal) { "line", "vec", "add", "sub", "mul", "div", "lerp", "clamp", "len", "rotate" };

    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "var", "let", "const", "function", "return", "if", "else", "for", "while", "do", "break", "continue",
        "switch", "case", "default", "new", "delete", "typeof", "instanceof", "in", "of", "void", "try", "catch",
        "finally", "throw", "class", "extends", "super", "yield", "async", "await", "with", "debugger",
    };

    private static readonly HashSet<string> Literals = new(StringComparer.Ordinal)
    {
        "true", "false", "null", "undefined", "NaN", "Infinity", "this",
    };

    /// <summary>运算符, 长的在前 (最长匹配)。</summary>
    private static readonly string[] Operators =
    [
        ">>>=",
        "===", "!==", "**=", "<<=", ">>=", ">>>", "&&=", "||=", "??=", "...",
        "=>", "==", "!=", "<=", ">=", "&&", "||", "??", "?.", "++", "--", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "**", "<<", ">>",
        "+", "-", "*", "/", "%", "=", "<", ">", "!", "&", "|", "^", "~", "?", ":",
    ];

    /// <summary>整段文本的记号 (位置相对于文本开头)。跨行的注释、模板字符串是一个记号。</summary>
    public static IReadOnlyList<CodeToken> Tokenize(string text)
    {
        var tokens = new List<CodeToken>();
        int i = 0, n = text.Length;
        while (i < n)
        {
            char c = text[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            int start = i;
            char next = i + 1 < n ? text[i + 1] : '\0';

            if (c == '/' && next == '/')
            {
                i = LineEnd(text, i);
                tokens.Add(new(start, i - start, CodeTokenKind.Comment));
            }
            else if (c == '/' && next == '*')
            {
                int close = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = close < 0 ? n : close + 2;
                tokens.Add(new(start, i - start, CodeTokenKind.Comment));
            }
            else if (c is '"' or '\'')
            {
                i = QuotedEnd(text, i, c, stopAtNewline: true);
                tokens.Add(new(start, i - start, CodeTokenKind.String));
            }
            else if (c == '`')
            {
                i = QuotedEnd(text, i, c, stopAtNewline: false);
                tokens.Add(new(start, i - start, CodeTokenKind.String));
            }
            else if (char.IsAsciiDigit(c) || (c == '.' && char.IsAsciiDigit(next)))
            {
                i = NumberEnd(text, i);
                tokens.Add(new(start, i - start, CodeTokenKind.Number));
            }
            else if (IsIdentifierStart(c))
            {
                while (i < n && IsIdentifierPart(text[i])) i++;
                tokens.Add(new(start, i - start, ClassifyIdentifier(text, start, i - start, tokens)));
            }
            else if (c == '/' && RegexAllowed(text, tokens) && RegexEnd(text, i) is { } regexEnd)
            {
                i = regexEnd;
                tokens.Add(new(start, i - start, CodeTokenKind.String));
            }
            else if (c is '(' or ')' or '[' or ']' or '{' or '}' or ',' or ';'
                     || (c == '.' && !text.AsSpan(i).StartsWith("...")))
            {
                i++;
                tokens.Add(new(start, 1, CodeTokenKind.Punctuation));
            }
            else if (MatchOperator(text, i) is { } op)
            {
                i += op.Length;
                tokens.Add(new(start, op.Length, CodeTokenKind.Operator));
            }
            else
            {
                i++; // 不认识的字符 (例如 # @): 不着色
            }
        }
        return tokens;
    }

    /// <summary>
    /// 按行拆开的记号: 第 i 个列表是第 i 行 (按 \n、\r\n、\r 分行) 的记号, 位置相对于行首。
    /// 跨行的记号 (块注释、模板字符串) 在每行各有一段。
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<CodeToken>> TokenizeLines(string text)
    {
        // 行的起点与终点 (不含换行符)
        var starts = new List<int> { 0 };
        var ends = new List<int>();
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] is not ('\n' or '\r')) continue;
            ends.Add(i);
            if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
            starts.Add(i + 1);
        }
        ends.Add(text.Length);

        var lines = new List<CodeToken>[starts.Count];
        for (int l = 0; l < lines.Length; l++) lines[l] = [];
        int line = 0;
        foreach (var t in Tokenize(text))
        {
            while (line + 1 < starts.Count && starts[line + 1] <= t.Start) line++;
            for (int l = line; l < starts.Count && starts[l] < t.End; l++)
            {
                int s = Math.Max(t.Start, starts[l]), e = Math.Min(t.End, ends[l]);
                if (e > s) lines[l].Add(new(s - starts[l], e - s, t.Kind));
            }
        }
        return lines;
    }

    private static CodeTokenKind ClassifyIdentifier(string text, int start, int length, List<CodeToken> before)
    {
        var word = text.AsSpan(start, length);
        // 点后面是成员: Math.xxx 算 Math, 其余 (self.rotation、v.x) 是成员名
        if (before.Count > 0 && IsMemberAccess(text, before[^1]))
        {
            bool afterMath = before.Count > 1 && before[^2].Kind == CodeTokenKind.Math && before[^2].Length == 4
                && text.AsSpan(before[^2].Start, 4).SequenceEqual("Math");
            return afterMath ? CodeTokenKind.Math : CodeTokenKind.Member;
        }
        string s = word.ToString();
        if (Keywords.Contains(s)) return CodeTokenKind.Keyword;
        if (Literals.Contains(s)) return CodeTokenKind.Literal;
        if (s == "Math") return CodeTokenKind.Math;
        if (Variables.Contains(s)) return CodeTokenKind.Variable;
        if (Functions.Contains(s)) return CodeTokenKind.Function;
        return CodeTokenKind.Identifier;
    }

    private static bool IsMemberAccess(string text, CodeToken t) =>
        (t.Kind == CodeTokenKind.Punctuation && text[t.Start] == '.')
        || (t.Kind == CodeTokenKind.Operator && t.Length == 2 && text[t.Start] == '?' && text[t.Start + 1] == '.');

    /// <summary>"/" 在这里是正则的开头而不是除号: 前面没有能作为被除数的东西 (值、右括号)。</summary>
    private static bool RegexAllowed(string text, List<CodeToken> before)
    {
        if (before.Count == 0) return true;
        var t = before[^1];
        return t.Kind switch
        {
            CodeTokenKind.Operator => true,
            CodeTokenKind.Keyword => true,
            CodeTokenKind.Punctuation => text[t.Start] is not (')' or ']' or '}'),
            _ => false,
        };
    }

    /// <summary>正则字面量的末尾 (含标志); 同一行里没有闭合的 "/" 时为 null (当作除号)。</summary>
    private static int? RegexEnd(string text, int i)
    {
        bool inClass = false;
        for (int j = i + 1; j < text.Length; j++)
        {
            char c = text[j];
            if (c is '\n' or '\r') return null;
            if (c == '\\') { j++; continue; }
            if (c == '[') inClass = true;
            else if (c == ']') inClass = false;
            else if (c == '/' && !inClass)
            {
                j++;
                while (j < text.Length && char.IsAsciiLetter(text[j])) j++;
                return j;
            }
        }
        return null;
    }

    private static string? MatchOperator(string text, int i)
    {
        foreach (var op in Operators)
        {
            if (string.CompareOrdinal(text, i, op, 0, op.Length) != 0) continue;
            // a?.5:1 是三元运算, 不是可选链
            if (op == "?." && i + 2 < text.Length && char.IsAsciiDigit(text[i + 2])) continue;
            return op;
        }
        return null;
    }

    private static int LineEnd(string text, int i)
    {
        int e = text.IndexOfAny(['\n', '\r'], i);
        return e < 0 ? text.Length : e;
    }

    /// <summary>引号字符串的末尾 (含结束引号); 没闭合时到行尾 (普通字符串) 或文本末尾 (模板字符串)。</summary>
    private static int QuotedEnd(string text, int i, char quote, bool stopAtNewline)
    {
        for (int j = i + 1; j < text.Length; j++)
        {
            char c = text[j];
            if (c == '\\') { j++; continue; }
            if (c == quote) return j + 1;
            if (stopAtNewline && c is '\n' or '\r') return j;
        }
        return text.Length;
    }

    private static int NumberEnd(string text, int i)
    {
        int n = text.Length;
        if (text[i] == '0' && i + 1 < n && text[i + 1] is 'x' or 'X' or 'b' or 'B' or 'o' or 'O')
        {
            i += 2;
            while (i < n && (char.IsAsciiHexDigit(text[i]) || text[i] == '_')) i++;
        }
        else
        {
            while (i < n && (char.IsAsciiDigit(text[i]) || text[i] == '_')) i++;
            if (i < n && text[i] == '.')
            {
                i++;
                while (i < n && (char.IsAsciiDigit(text[i]) || text[i] == '_')) i++;
            }
            if (i < n && text[i] is 'e' or 'E')
            {
                int j = i + 1;
                if (j < n && text[j] is '+' or '-') j++;
                if (j < n && char.IsAsciiDigit(text[j]))
                {
                    i = j;
                    while (i < n && char.IsAsciiDigit(text[i])) i++;
                }
            }
        }
        if (i < n && text[i] == 'n') i++; // BigInt
        return i;
    }

    private static bool IsIdentifierStart(char c) => char.IsLetter(c) || c is '_' or '$';

    private static bool IsIdentifierPart(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';
}
