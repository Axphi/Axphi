using Axphi.Core.Model;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Timeline;
using K = Axphi.Presentation.Timeline.CodeTokenKind;

namespace Axphi.Presentation.Tests;

/// <summary>表达式语法高亮的词法分析, 以及表达式行的高亮记号和编辑框的滚动范围。</summary>
[TestClass]
public sealed class ExpressionTokenizerTests
{
    /// <summary>(文字, 种类) 列表, 便于断言。</summary>
    private static List<(string Text, K Kind)> Lex(string text) =>
        ExpressionTokenizer.Tokenize(text).Select(t => (text.Substring(t.Start, t.Length), t.Kind)).ToList();

    private static K KindOf(string text, string word, int occurrence = 0) =>
        Lex(text).Where(t => t.Text == word).Skip(occurrence).First().Kind;

    [TestMethod]
    public void SimpleExpression_SplitsIntoKinds_SkipsWhitespace()
    {
        CollectionAssert.AreEqual(
            new List<(string, K)>
            {
                ("value", K.Variable), ("+", K.Operator), ("Math", K.Math), (".", K.Punctuation), ("sin", K.Math),
                ("(", K.Punctuation), ("sec", K.Variable), ("*", K.Operator), ("2", K.Number), (")", K.Punctuation),
                ("*", K.Operator), ("30", K.Number),
            },
            Lex("value + Math.sin(sec * 2) * 30"));
    }

    [TestMethod]
    public void Keywords_Literals_BuiltinFunctions_UserIdentifiers()
    {
        var src = "var a = this ? true : null; if (a) { return lerp(vec(0, 0), b, 0.5); } else return undefined";
        Assert.AreEqual(K.Keyword, KindOf(src, "var"));
        Assert.AreEqual(K.Keyword, KindOf(src, "if"));
        Assert.AreEqual(K.Keyword, KindOf(src, "return"));
        Assert.AreEqual(K.Keyword, KindOf(src, "else"));
        Assert.AreEqual(K.Literal, KindOf(src, "this"));
        Assert.AreEqual(K.Literal, KindOf(src, "true"));
        Assert.AreEqual(K.Literal, KindOf(src, "null"));
        Assert.AreEqual(K.Literal, KindOf(src, "undefined"));
        Assert.AreEqual(K.Function, KindOf(src, "lerp"));
        Assert.AreEqual(K.Function, KindOf(src, "vec"));
        Assert.AreEqual(K.Identifier, KindOf(src, "a"));
        Assert.AreEqual(K.Identifier, KindOf(src, "b"));
        Assert.AreEqual(K.Operator, KindOf(src, "?"));
        Assert.AreEqual(K.Operator, KindOf(src, ":"));
        Assert.AreEqual(K.Punctuation, KindOf(src, ";"));
    }

    [TestMethod]
    public void AllRuntimeNames_AreRecognised()
    {
        foreach (var v in new[] { "value", "time", "sec", "beat", "bpm", "self", "thisLine", "parent" })
            Assert.AreEqual(K.Variable, KindOf(v, v), v);
        foreach (var f in new[] { "line", "vec", "add", "sub", "mul", "div", "lerp", "clamp", "len", "rotate" })
            Assert.AreEqual(K.Function, KindOf(f + "(1)", f), f);
    }

    [TestMethod]
    public void AfterDot_IsMember_EvenForBuiltinNames()
    {
        var src = "line(\"判定线 1\").rotation + self.parent.position.x + thisLine?.at(\"scale\", time).y";
        Assert.AreEqual(K.Function, KindOf(src, "line"));
        Assert.AreEqual(K.String, KindOf(src, "\"判定线 1\""));
        Assert.AreEqual(K.Member, KindOf(src, "rotation"));
        Assert.AreEqual(K.Variable, KindOf(src, "self"));
        Assert.AreEqual(K.Member, KindOf(src, "parent"), "self.parent 的 parent 是成员");
        Assert.AreEqual(K.Member, KindOf(src, "position"));
        Assert.AreEqual(K.Member, KindOf(src, "x"));
        Assert.AreEqual(K.Operator, KindOf(src, "?."));
        Assert.AreEqual(K.Member, KindOf(src, "at"));
        Assert.AreEqual(K.Variable, KindOf(src, "time"));
        Assert.AreEqual(K.Math, KindOf("Math.PI * Math.max(1, 2)", "PI"));
        Assert.AreEqual(K.Math, KindOf("Math.PI * Math.max(1, 2)", "max"));
    }

    [TestMethod]
    public void Numbers()
    {
        foreach (var n in new[] { "0", "42", "1.5", ".5", "1e3", "2.5E-3", "0xFF", "0b1010", "0o17", "1_000", "10n" })
            CollectionAssert.AreEqual(new List<(string, K)> { (n, K.Number) }, Lex(n), n);
        // 1e 后面不是数字: e 不算数字的一部分
        CollectionAssert.AreEqual(new List<(string, K)> { ("1", K.Number), ("em", K.Identifier) }, Lex("1em"));
        // a?.5:1 是三元运算
        CollectionAssert.AreEqual(
            new List<(string, K)> { ("a", K.Identifier), ("?", K.Operator), (".5", K.Number), (":", K.Operator), ("1", K.Number) },
            Lex("a?.5:1"));
    }

    [TestMethod]
    public void Strings_WithEscapes_UnterminatedStopsAtLineEnd()
    {
        CollectionAssert.AreEqual(new List<(string, K)> { ("'it\\'s'", K.String), ("+", K.Operator), ("\"a\\\"b\"", K.String) },
            Lex("'it\\'s' + \"a\\\"b\""));
        CollectionAssert.AreEqual(new List<(string, K)> { ("\"abc", K.String), ("x", K.Identifier) }, Lex("\"abc\nx"));
    }

    [TestMethod]
    public void TemplateString_SpansLines()
    {
        var lines = ExpressionTokenizer.TokenizeLines("a = `one\ntwo` + 1");
        Assert.HasCount(2, lines);
        Assert.AreEqual(new CodeToken(4, 4, K.String), lines[0][^1]);
        Assert.AreEqual(new CodeToken(0, 4, K.String), lines[1][0]);
        Assert.AreEqual(K.Operator, lines[1][1].Kind);
        Assert.AreEqual(K.Number, lines[1][2].Kind);
    }

    [TestMethod]
    public void Comments_LineAndBlock()
    {
        CollectionAssert.AreEqual(
            new List<(string, K)> { ("value", K.Variable), ("// 原值 * 2", K.Comment) },
            Lex("value // 原值 * 2"));
        CollectionAssert.AreEqual(
            new List<(string, K)> { ("/* a */", K.Comment), ("1", K.Number), ("/* 没闭合", K.Comment) },
            Lex("/* a */ 1 /* 没闭合"));
    }

    [TestMethod]
    public void TokenizeLines_SplitsBlockCommentAcrossLines_HandlesCrLf()
    {
        var lines = ExpressionTokenizer.TokenizeLines("var x = 1; /* a\r\nb\r\n c */ return x;\n// end");
        Assert.HasCount(4, lines);
        Assert.AreEqual(new CodeToken(11, 4, K.Comment), lines[0][^1]);
        CollectionAssert.AreEqual(new[] { new CodeToken(0, 1, K.Comment) }, lines[1].ToArray());
        Assert.AreEqual(new CodeToken(0, 5, K.Comment), lines[2][0]);
        Assert.AreEqual(new CodeToken(6, 6, K.Keyword), lines[2][1]);
        CollectionAssert.AreEqual(new[] { new CodeToken(0, 6, K.Comment) }, lines[3].ToArray());
    }

    [TestMethod]
    public void TokenizeLines_EmptyLinesAndTrailingNewline()
    {
        var lines = ExpressionTokenizer.TokenizeLines("a\n\nb\n");
        Assert.HasCount(4, lines);
        Assert.HasCount(1, lines[0]);
        Assert.IsEmpty(lines[1]);
        Assert.HasCount(1, lines[2]);
        Assert.IsEmpty(lines[3]);
        Assert.HasCount(1, ExpressionTokenizer.TokenizeLines(""));
    }

    [TestMethod]
    public void Slash_DivisionVsRegex()
    {
        CollectionAssert.AreEqual(
            new List<(string, K)> { ("a", K.Identifier), ("/", K.Operator), ("b", K.Identifier), ("/", K.Operator), ("2", K.Number) },
            Lex("a / b / 2"));
        CollectionAssert.AreEqual(
            new List<(string, K)> { ("(", K.Punctuation), ("x", K.Identifier), (")", K.Punctuation), ("/", K.Operator), ("2", K.Number) },
            Lex("(x)/2"));
        Assert.AreEqual(K.String, KindOf("var r = /a[/]b+/gi;", "/a[/]b+/gi"));
        Assert.AreEqual(K.String, KindOf("return /x/.test(s)", "/x/"));
        // 同一行没有闭合的 "/": 当作除号
        Assert.AreEqual(K.Operator, KindOf("= /\n2", "/"));
    }

    [TestMethod]
    public void Operators_LongestMatch()
    {
        var ops = Lex("a === b !== c => d >>>= e ?? f ** g ... h &&= i").Where(t => t.Kind == K.Operator).Select(t => t.Text).ToList();
        CollectionAssert.AreEqual(new[] { "===", "!==", "=>", ">>>=", "??", "**", "...", "&&=" }, ops);
    }

    [TestMethod]
    public void UnknownCharacters_AreSkipped_UnicodeIdentifiers()
    {
        CollectionAssert.AreEqual(new List<(string, K)> { ("角度", K.Identifier), ("=", K.Operator), ("1", K.Number) }, Lex("# 角度 = 1 @"));
    }

    // ---------------- 时间线 ----------------

    private static (DocumentSession S, TimelineViewModel T, JudgeLine Line) Create(double viewportHeight = 2000)
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        t.SetViewport(1000, viewportHeight);
        t.ScrollTo(ms: 0, y: 0);
        var line = s.Chart.Lines[0];
        t.ExpandLine(line);
        return (s, t, line);
    }

    [TestMethod]
    public void ExpressionPreviewTokens_MatchShownLines_BlockCommentCarriesOver_FoldLineIsComment()
    {
        var (s, t, line) = Create();
        var p = line.Properties.Rotation;
        var text = string.Join("\n", ["/* 开始", "仍是注释 */ var a = 1;", "a += 2;", "a += 3;", "a += 4;", "a += 5;", "return a;"]);
        t.AddExpression(t.Rows.OfType<PropertyRow>().First(r => r.Id == "rotation" && r.NoteOwner is null));
        t.CommitExpression(t.Rows.OfType<PropertyRow>().First(r => r.Id == "rotation" && r.NoteOwner is null), text);
        var er = t.ExpressionRowOf(p)!;
        var tokens = t.ExpressionPreviewTokens(er);

        Assert.HasCount(er.Lines.Count, tokens);
        Assert.HasCount(TimelineViewModel.MaxExpressionLines, er.Lines);
        Assert.AreEqual(new CodeToken(0, 5, K.Comment), tokens[0][0]);
        Assert.AreEqual(new CodeToken(0, 7, K.Comment), tokens[1][0], "第二行开头仍在块注释里");
        Assert.AreEqual(K.Keyword, tokens[1][1].Kind);
        var fold = tokens[^1];
        Assert.HasCount(1, fold);
        Assert.AreEqual(new CodeToken(0, er.Lines[^1].Length, K.Comment), fold[0]);
        Assert.AreSame(tokens, t.ExpressionPreviewTokens(er), "同一行缓存");
    }

    [TestMethod]
    public void OverlayBottom_ExtendsScrollRange_AndIsClampedBackWhenRemoved()
    {
        var (_, t, _) = Create(viewportHeight: 200);
        double baseMax = t.MaxScrollY;
        Assert.AreEqual(Math.Max(0, t.ContentHeight + TimelineViewModel.RowHeight - 200), baseMax, 1e-9);

        // 编辑框伸出内容底部 300 像素: 能滚到它的底边 (留一点空白)
        double bottom = t.ContentHeight + 300;
        t.SetOverlayBottom(bottom);
        Assert.AreEqual(bottom + TimelineViewModel.OverlayMargin - 200, t.MaxScrollY, 1e-9);
        t.ScrollTo(y: 1e9);
        Assert.AreEqual(t.MaxScrollY, t.ScrollY, 1e-9);

        // 编辑框比内容短: 不影响
        t.SetOverlayBottom(10);
        Assert.AreEqual(baseMax, t.MaxScrollY, 1e-9);
        Assert.AreEqual(baseMax, t.ScrollY, 1e-9, "范围缩小后滚动位置收回");
        t.SetOverlayBottom(0);
        Assert.AreEqual(baseMax, t.MaxScrollY, 1e-9);
    }

    [TestMethod]
    public void ScrollIntoView_ScrollsMinimally_PrefersTop()
    {
        var (_, t, _) = Create(viewportHeight: 100);
        t.SetOverlayBottom(5000);
        t.ScrollIntoView(50, 90);
        Assert.AreEqual(0, t.ScrollY, "已经看得见: 不动");
        t.ScrollIntoView(400, 420);
        Assert.AreEqual(320, t.ScrollY, 1e-9, "在下面: 底边对齐视口底边");
        t.ScrollIntoView(200, 220);
        Assert.AreEqual(200, t.ScrollY, 1e-9, "在上面: 顶边对齐视口顶边");
        t.ScrollIntoView(1000, 1500);
        Assert.AreEqual(1000, t.ScrollY, 1e-9, "比视口高: 顶边优先");
    }
}
