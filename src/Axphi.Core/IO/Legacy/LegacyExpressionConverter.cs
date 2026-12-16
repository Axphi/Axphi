using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Axphi.Core.IO.Legacy;

/// <summary>旧版表达式所在的属性 (决定单位换算)。</summary>
internal enum LegacyExpressionTarget
{
    LineAnchor,
    LinePosition,
    LineScale,
    LineRotation,
    LineOpacity,
    LineSpeed,
    NoteAnchor,
    NotePosition,
    NoteScale,
    NoteRotation,
    NoteOpacity,
}

/// <summary>
/// 把旧版的属性表达式改写成新版能直接运行的表达式。
/// <para>两边都是 Jint 上的 JavaScript, 但约定不同:
/// 旧版的量是 <c>tick</c> (1/32 拍)、<c>time</c> (秒; note 上旧版没传谱面, 实际等于 tick)、<c>bpm</c> (note 上恒为 120)、<c>value</c> (二维值是 [x, y] 数组),
/// 辅助函数 vec/add/sub 返回数组, 数值是旧单位 (不透明度 0~100; note 的 Y 向下、角度顺时针);
/// 最后一句不必写 return, 二维属性最后一句里顶层的 + - 是向量加减 (见旧版 PropertyExpressionEvaluator.NormalizeExpression)。
/// 新版的量是 time (毫秒)、sec、beat, 二维值是 {x, y}, 数值是新单位。</para>
/// <para>改写方式: 原文按旧版的规则补上 return, 包在一个函数里; 外面先按旧版的含义准备好 tick / time / bpm / value 和旧版的辅助函数,
/// 求值后把结果换算回新单位。旧版每次求值都用新的引擎, 没声明就赋值的变量不会串; 新版共用一个引擎, 所以这些变量收进局部。</para>
/// <para>self / parent / line() 在新版里取到的是新单位、新语义的值 (旧版 note 上根本没有这些), 引用了它们的表达式只能原样保留并给出提示。</para>
/// </summary>
internal static partial class LegacyExpressionConverter
{
    /// <summary>旧版 ResolveBpmAtTick 用的 BPM 关键帧 (按时间排序) 与初始 BPM。</summary>
    public readonly record struct BpmContext(double InitialBpm, IReadOnlyList<(double Tick, double Bpm)> Steps);

    public static string Convert(string source, LegacyExpressionTarget target, BpmContext bpm, ICollection<string> warnings)
    {
        bool isNote = target >= LegacyExpressionTarget.NoteAnchor;
        bool isVector = target is LegacyExpressionTarget.LineAnchor or LegacyExpressionTarget.LinePosition or LegacyExpressionTarget.LineScale
            or LegacyExpressionTarget.NoteAnchor or LegacyExpressionTarget.NotePosition or LegacyExpressionTarget.NoteScale;
        string body = Normalize(source.ReplaceLineEndings("\n"), isVector);

        if (Uses(body, "self") || Uses(body, "parent") || Uses(body, "line") || body.Contains(".notes(", StringComparison.Ordinal))
            warnings.Add(isNote
                ? "note 的表达式引用了 self / parent / line(): 旧版 note 表达式里没有这些 (会求值失败), 新版里有, 结果可能不同。"
                : "表达式引用了 self / parent / line(): 新版里取到的是新单位、新语义的值 (也没有 notes()), 结果可能与旧版不同。");

        bool flipY = target is LegacyExpressionTarget.NoteAnchor or LegacyExpressionTarget.NotePosition;
        var sb = new StringBuilder();
        sb.Append("// 由旧版 Axphi 工程转换: 原表达式在下面的函数里按旧版的写法求值\n");
        sb.Append(isNote
            ? "// (tick = 1/32 拍; 旧版 note 上 time 等于 tick, bpm 恒为 120; 不透明度 0~100, Y 向下, 角度顺时针), 结果再换算成新单位。\n"
            : "// (tick = 1/32 拍, time = 秒, 不透明度 0~100), 结果再换算成新单位。\n");

        bool usesTime = Uses(body, "time"), usesBpm = Uses(body, "bpm");
        // note 上的 time 和判定线上按关键帧查的 bpm 都要用到 tick
        if (Uses(body, "tick") || (isNote && usesTime) || (!isNote && usesBpm && bpm.Steps.Count > 0))
            sb.Append("var tick = Math.round(beat * 32e6) / 1e6; // 去掉浮点误差\n");
        if (usesTime) sb.Append(isNote ? "var time = tick;\n" : "var time = sec;\n");
        if (usesBpm) sb.Append("var bpm = ").Append(isNote ? "120" : BpmExpression(bpm)).Append(";\n");
        if (Uses(body, "value"))
        {
            string? v = target switch
            {
                LegacyExpressionTarget.NoteAnchor or LegacyExpressionTarget.NotePosition => "[value.x, -value.y]",
                _ when isVector => "[value.x, value.y]",
                LegacyExpressionTarget.NoteRotation => "-value",
                LegacyExpressionTarget.LineOpacity or LegacyExpressionTarget.NoteOpacity => "value * 100",
                _ => null,
            };
            if (v is not null) sb.Append("var value = ").Append(v).Append(";\n");
        }

        AppendHelpers(sb, body, flipY);

        var locals = AssignedIdentifiers(body);
        sb.Append("var __r = (function () {\n");
        if (locals.Count > 0) sb.Append("var ").Append(string.Join(", ", locals)).Append("; // 原表达式里没声明就赋值的变量\n");
        sb.Append("return (function () {\n").Append(body).Append("\n})();\n})();\n");

        sb.Append(target switch
        {
            LegacyExpressionTarget.NoteAnchor or LegacyExpressionTarget.NotePosition => "return __axFlipY(__r);",
            LegacyExpressionTarget.NoteRotation => "return typeof __r === 'number' ? -__r : __r;",
            LegacyExpressionTarget.LineOpacity or LegacyExpressionTarget.NoteOpacity => "return typeof __r === 'number' ? __r / 100 : __r;",
            _ => "return __r;",
        });
        return sb.ToString();
    }

    // ---------------- 旧版的辅助函数 (只写用到的) ----------------

    private static void AppendHelpers(StringBuilder sb, string body, bool flipY)
    {
        bool vecAdd = Uses(body, "__ax_vecAdd") || Uses(body, "add");
        bool vecSub = Uses(body, "__ax_vecSub") || Uses(body, "sub");
        bool mul = Uses(body, "mul");
        if (vecAdd || vecSub || mul || flipY)
            sb.Append("function __axV(a) { return Array.isArray(a) ? [a[0], a[1]] : a !== null && typeof a === 'object' ? [a.x, a.y] : null; }\n");
        if (vecAdd || vecSub)
            sb.Append("function __axVV(a) { var v = __axV(a); if (v === null || typeof v[0] !== 'number' || typeof v[1] !== 'number') throw new Error('向量运算需要 [x, y] 或 { x, y }'); return v; }\n");
        if (Uses(body, "vec")) sb.Append("function vec(x, y) { return [x, y]; }\n");
        if (vecAdd) sb.Append("function __ax_vecAdd(a, b) { var p = __axVV(a), q = __axVV(b); return [p[0] + q[0], p[1] + q[1]]; }\n");
        if (vecSub) sb.Append("function __ax_vecSub(a, b) { var p = __axVV(a), q = __axVV(b); return [p[0] - q[0], p[1] - q[1]]; }\n");
        if (Uses(body, "add")) sb.Append("function add(a, b) { return __ax_vecAdd(a, b); }\n");
        if (Uses(body, "sub")) sb.Append("function sub(a, b) { return __ax_vecSub(a, b); }\n");
        if (mul)
            sb.Append("function mul(a, b) { var p = __axV(a), q = __axV(b);\n")
              .Append("  if (p !== null && typeof b === 'number') return [p[0] * b, p[1] * b];\n")
              .Append("  if (q !== null && typeof a === 'number') return [q[0] * a, q[1] * a];\n")
              .Append("  if (p !== null && q !== null) return [p[0] * q[0], p[1] * q[1]];\n")
              .Append("  if (typeof a === 'number' && typeof b === 'number') return a * b;\n")
              .Append("  throw new Error('mul 只支持数字和二维向量'); }\n");
        if (Uses(body, "clamp")) sb.Append("function clamp(v, lo, hi) { return Math.min(Math.max(v, lo), hi); }\n");
        if (Uses(body, "lerp")) sb.Append("function lerp(a, b, t) { return a + (b - a) * t; }\n");
        if (flipY) sb.Append("function __axFlipY(r) { var v = __axV(r); return v === null ? r : [v[0], -v[1]]; }\n");
    }

    /// <summary>旧版 ResolveBpmAtTick: 初始 BPM (≤0 时 120), 有关键帧时取最后一个不晚于 tick 的。</summary>
    private static string BpmExpression(BpmContext bpm)
    {
        string result = Num(bpm.InitialBpm > 0 ? bpm.InitialBpm : 120);
        foreach (var (tick, value) in bpm.Steps)
            result = $"tick >= {Num(tick)} ? {Num(value)} : {result}";
        return bpm.Steps.Count == 0 ? result : "(" + result + ")";
    }

    private static string Num(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    private static bool Uses(string body, string identifier) =>
        Regex.IsMatch(body, $@"(?<![\w$.]){Regex.Escape(identifier)}(?![\w$])");

    private static readonly HashSet<string> Provided =
    [
        "tick", "time", "bpm", "value", "sec", "beat", "self", "thisLine", "parent", "line",
        "vec", "add", "sub", "mul", "clamp", "lerp", "__ax_vecAdd", "__ax_vecSub",
        "Math", "JSON", "Object", "Array", "Number", "String", "Boolean", "Date", "undefined", "NaN", "Infinity",
    ];

    /// <summary>形如 <c>n = ...</c>、<c>n += ...</c> 被赋值的标识符 (粗略扫描, 多声明几个也无害)。</summary>
    private static List<string> AssignedIdentifiers(string body)
    {
        var result = new List<string>();
        foreach (Match m in AssignmentRegex().Matches(body))
        {
            string name = m.Groups[1].Value;
            if (!Provided.Contains(name) && !result.Contains(name)) result.Add(name);
        }
        return result;
    }

    [GeneratedRegex(@"(?<![\w$.])([A-Za-z_$][\w$]*)\s*(?:\*\*|<<|>>>|>>|[-+*/%&|^])?=(?![=>])")]
    private static partial Regex AssignmentRegex();

    // ---------------- 旧版 PropertyExpressionEvaluator.NormalizeExpression 的移植 ----------------

    /// <summary>补上 return (原文有 return 就不动), 二维属性的最后一句把顶层 + - 改写成向量加减。</summary>
    internal static string Normalize(string expression, bool expectsVector)
    {
        string trimmed = expression.Trim().TrimEnd(';').Trim();
        if (trimmed.Contains("return", StringComparison.Ordinal)) return trimmed;

        int split = FindLastTopLevelStatementSeparator(trimmed);
        string prefix = split >= 0 ? trimmed[..(split + 1)] : string.Empty;
        string tail = split >= 0 ? trimmed[(split + 1)..].Trim() : trimmed;
        if (expectsVector) tail = RewriteVectorSugar(tail);
        return string.IsNullOrWhiteSpace(prefix) ? $"return ({tail});" : $"{prefix} return ({tail});";
    }

    private static int FindLastTopLevelStatementSeparator(string s)
    {
        int paren = 0, bracket = 0, brace = 0;
        bool single = false, dbl = false;
        for (int i = s.Length - 1; i >= 0; i--)
        {
            char c = s[i];
            if (c == '\'' && !dbl && !IsEscaped(s, i)) { single = !single; continue; }
            if (c == '"' && !single && !IsEscaped(s, i)) { dbl = !dbl; continue; }
            if (single || dbl) continue;
            switch (c)
            {
                case ')': paren++; break;
                case '(': paren--; break;
                case ']': bracket++; break;
                case '[': bracket--; break;
                case '}': brace++; break;
                case '{': brace--; break;
                case ';' when paren == 0 && bracket == 0 && brace == 0: return i;
            }
        }
        return -1;
    }

    private static string RewriteVectorSugar(string expression)
    {
        string trimmed = TrimBalancedParentheses(expression.Trim());
        int op = FindTopLevelVectorOperator(trimmed);
        if (op < 0) return trimmed;
        string left = RewriteVectorSugar(trimmed[..op]);
        string right = RewriteVectorSugar(trimmed[(op + 1)..]);
        return $"{(trimmed[op] == '+' ? "__ax_vecAdd" : "__ax_vecSub")}({left}, {right})";
    }

    private static int FindTopLevelVectorOperator(string s)
    {
        int paren = 0, bracket = 0, brace = 0;
        bool single = false, dbl = false;
        for (int i = s.Length - 1; i >= 0; i--)
        {
            char c = s[i];
            if (c == '\'' && !dbl && !IsEscaped(s, i)) { single = !single; continue; }
            if (c == '"' && !single && !IsEscaped(s, i)) { dbl = !dbl; continue; }
            if (single || dbl) continue;
            switch (c)
            {
                case ')': paren++; continue;
                case '(': paren--; continue;
                case ']': bracket++; continue;
                case '[': bracket--; continue;
                case '}': brace++; continue;
                case '{': brace--; continue;
            }
            if (paren != 0 || bracket != 0 || brace != 0) continue;
            if ((c == '+' || c == '-') && IsBinaryOperator(s, i)) return i;
        }
        return -1;
    }

    private static string TrimBalancedParentheses(string s)
    {
        while (s.Length >= 2 && s[0] == '(' && s[^1] == ')' && IsFullyWrapped(s)) s = s[1..^1].Trim();
        return s;
    }

    private static bool IsFullyWrapped(string s)
    {
        int depth = 0;
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '(') depth++;
            else if (s[i] == ')')
            {
                depth--;
                if (depth == 0 && i < s.Length - 1) return false;
            }
        }
        return depth == 0;
    }

    private static bool IsBinaryOperator(string s, int index)
    {
        int p = index - 1;
        while (p >= 0 && char.IsWhiteSpace(s[p])) p--;
        if (p < 0) return false;
        return s[p] is not ('+' or '-' or '*' or '/' or '%' or '(' or '[' or '{' or ',' or ':' or '?' or '=' or '!' or '<' or '>' or '&' or '|');
    }

    private static bool IsEscaped(string s, int index)
    {
        int slashes = 0;
        for (int p = index - 1; p >= 0 && s[p] == '\\'; p--) slashes++;
        return slashes % 2 == 1;
    }
}
