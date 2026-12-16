using System.Runtime.CompilerServices;
using Axphi.Core.Animation;
using Axphi.Core.Editing;

namespace Axphi.Presentation.Timeline;

/// <summary>属性表达式在时间线上的状态。</summary>
public enum ExpressionState
{
    /// <summary>没有表达式。</summary>
    None,
    /// <summary>有表达式文本, 但已停用。</summary>
    Disabled,
    /// <summary>启用且正常求值, 属性值由表达式决定。</summary>
    Active,
    /// <summary>启用但出错 (语法或运行错误)。</summary>
    Error,
}

/// <summary>时间线上的属性表达式 (同 AE): 添加/删除、启用开关、编辑文本、错误提示。</summary>
public sealed partial class TimelineViewModel
{
    /// <summary>表达式行里每行文本的高度。</summary>
    public const double ExpressionLineHeight = 15;

    /// <summary>表达式行最多显示的文本行数 (更多的折叠成一行提示)。</summary>
    public const int MaxExpressionLines = 6;

    /// <summary>新建表达式时预填的文本 (原值, 即不改变属性)。</summary>
    public const string DefaultExpression = "value";

    /// <summary>编辑表达式时显示的简短帮助。</summary>
    public const string ExpressionHelp =
        "value 原值 · time 毫秒 · sec 秒 · beat 拍 · bpm · self / thisLine / parent · line(\"名字\").rotation · at(\"position\", 毫秒)\n" +
        "vec(x, y) add sub mul div lerp clamp len rotate · 多行时用 return · Ctrl+Enter 确定, Esc 取消";

    /// <summary>请求视图打开某表达式行的编辑框。</summary>
    public event EventHandler<ExpressionRow>? ExpressionEditRequested;

    /// <summary>属性有表达式 (启用, 或停用但还有文本)。</summary>
    public static bool HasExpression(IExpressionTarget target) =>
        target.ExpressionEnabled || !string.IsNullOrWhiteSpace(target.ExpressionText);

    /// <summary>属性行下面的表达式行 (没有表达式时为 null)。行高随文本行数增长。</summary>
    private static ExpressionRow? CreateExpressionRow(PropertyRow row)
    {
        if (row.ExpressionTarget is not { } target || !HasExpression(target)) return null;
        var lines = SplitExpressionLines(target.ExpressionText);
        return new ExpressionRow(row, target, lines)
        {
            Depth = row.Depth + 1,
            Height = RowHeight + (lines.Count - 1) * ExpressionLineHeight,
        };
    }

    internal static IReadOnlyList<string> SplitExpressionLines(string text)
    {
        var all = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        if (all.Length <= MaxExpressionLines) return all;
        var shown = all.Take(MaxExpressionLines - 1).ToList();
        shown.Add($"… (共 {all.Length} 行)");
        return shown;
    }

    private readonly ConditionalWeakTable<ExpressionRow, IReadOnlyList<IReadOnlyList<CodeToken>>> _previewTokens = new();

    /// <summary>
    /// 表达式行里每一行文字的语法高亮记号 (与 <see cref="ExpressionRow.Lines"/> 一一对应, 位置相对于行首)。
    /// 按整段文本分析, 所以跨行的块注释也对; 折叠后的提示行 "… (共 N 行)" 当作注释 (暗色)。
    /// </summary>
    public IReadOnlyList<IReadOnlyList<CodeToken>> ExpressionPreviewTokens(ExpressionRow row) =>
        _previewTokens.GetValue(row, static r =>
        {
            var all = ExpressionTokenizer.TokenizeLines(r.Target.ExpressionText);
            bool folded = all.Count > r.Lines.Count;
            var shown = new IReadOnlyList<CodeToken>[r.Lines.Count];
            for (int i = 0; i < shown.Length; i++)
                shown[i] = folded && i == shown.Length - 1 ? [new CodeToken(0, r.Lines[i].Length, CodeTokenKind.Comment)]
                    : i < all.Count ? all[i] : [];
            return shown;
        });

    /// <summary>某属性的表达式行 (当前可见的行里)。</summary>
    public ExpressionRow? ExpressionRowOf(IAnimatedProperty property) =>
        Rows.OfType<ExpressionRow>().FirstOrDefault(r => ReferenceEquals(r.Property, property));

    /// <summary>
    /// 属性的表达式错误 (语法或运行错误), 没有错误或没有启用时为 null。
    /// 运行错误只在求值时才知道, 所以先在游标处求一次值 (轨道头本来也要显示这个值)。
    /// </summary>
    public string? ExpressionErrorOf(PropertyRow row)
    {
        if (row.ExpressionTarget is not { ExpressionEnabled: true }) return null;
        row.Property.EvaluateBoxed(Playhead.Ms, Rulers);
        return Session.Expressions.ErrorOf(row.Property);
    }

    public ExpressionState ExpressionStateOf(PropertyRow row)
    {
        if (row.ExpressionTarget is not { } t || !HasExpression(t)) return ExpressionState.None;
        if (!t.ExpressionEnabled) return ExpressionState.Disabled;
        return ExpressionErrorOf(row) is not null ? ExpressionState.Error : ExpressionState.Active;
    }

    /// <summary>表达式行的悬停提示: 有错误时是完整的错误信息, 否则是帮助。</summary>
    public string ExpressionTooltip(ExpressionRow row) =>
        ExpressionErrorOf(row.PropertyRow) is { } error ? error : ExpressionHelp;

    /// <summary>只检查语法 (编辑框输入时提示用), 没问题返回 null。</summary>
    public string? CheckExpressionSyntax(string text) =>
        string.IsNullOrWhiteSpace(text) || Session.Expressions.TryCompile(text, out var error) ? null : error;

    /// <summary>AE 的 Alt+单击码表: 没有表达式就添加 (并打开编辑框), 已有就删除。</summary>
    public void ToggleExpression(PropertyRow row)
    {
        if (row.ExpressionTarget is not { } t) return;
        if (HasExpression(t)) RemoveExpression(row);
        else AddExpression(row);
    }

    /// <summary>添加 (或重新启用) 表达式: 没有文本时预填 <see cref="DefaultExpression"/>; 然后打开编辑框。</summary>
    public void AddExpression(PropertyRow row)
    {
        if (row.ExpressionTarget is not { } t) return;
        if (!t.ExpressionEnabled || string.IsNullOrWhiteSpace(t.ExpressionText))
        {
            string text = string.IsNullOrWhiteSpace(t.ExpressionText) ? DefaultExpression : t.ExpressionText;
            Session.Execute(new SetExpressionCommand(t, true, text, "添加表达式"));
        }
        RequestExpressionEdit(row.Property);
    }

    /// <summary>删除表达式 (停用并清空文本), 表达式行随之消失。</summary>
    public void RemoveExpression(PropertyRow row)
    {
        if (row.ExpressionTarget is not { } t || !HasExpression(t)) return;
        Session.Execute(new SetExpressionCommand(t, false, string.Empty, "删除表达式"));
    }

    /// <summary>启用/停用表达式 (保留文本)。启用时没有文本则预填 <see cref="DefaultExpression"/>。</summary>
    public void SetExpressionEnabled(PropertyRow row, bool enabled)
    {
        if (row.ExpressionTarget is not { } t || t.ExpressionEnabled == enabled) return;
        string text = enabled && string.IsNullOrWhiteSpace(t.ExpressionText) ? DefaultExpression : t.ExpressionText;
        Session.Execute(new SetExpressionCommand(t, enabled, text, enabled ? "启用表达式" : "停用表达式"));
    }

    /// <summary>
    /// 提交编辑框里的表达式文本。文本为空等于删除表达式; 没有变化时什么都不做。保持原来的启用状态。
    /// 返回是否修改了谱面。
    /// </summary>
    public bool CommitExpression(PropertyRow row, string text)
    {
        if (row.ExpressionTarget is not { } t) return false;
        text = text.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd();
        if (string.IsNullOrWhiteSpace(text))
        {
            if (!HasExpression(t)) return false;
            RemoveExpression(row);
            return true;
        }
        if (text == t.ExpressionText) return false;
        Session.Execute(new SetExpressionCommand(t, t.ExpressionEnabled, text, "修改表达式"));
        return true;
    }

    /// <summary>请求打开某属性的表达式编辑框 (属性行可见且有表达式时)。</summary>
    public void RequestExpressionEdit(IAnimatedProperty property)
    {
        if (ExpressionRowOf(property) is { } er) ExpressionEditRequested?.Invoke(this, er);
    }

    /// <summary>右键菜单里的表达式项 (属性行、表达式行)。</summary>
    private IEnumerable<TimelineAction> ExpressionActions(TimelineRow? row)
    {
        var p = row switch
        {
            PropertyRow pr => pr,
            ExpressionRow er => er.PropertyRow,
            _ => null,
        };
        if (p?.ExpressionTarget is not { } t) yield break;
        yield return TimelineAction.Separator;
        if (!HasExpression(t))
        {
            yield return new("添加表达式", () => AddExpression(p));
            yield break;
        }
        yield return new("编辑表达式", () => RequestExpressionEdit(p.Property));
        yield return new(t.ExpressionEnabled ? "停用表达式" : "启用表达式", () => SetExpressionEnabled(p, !t.ExpressionEnabled));
        yield return new("删除表达式", () => RemoveExpression(p));
    }

    // ---------------- 浮动编辑框与滚动范围 ----------------

    /// <summary>浮动编辑框底边下面留出的空白 (内容坐标)。</summary>
    public const double OverlayMargin = 8;

    /// <summary>
    /// 盖在时间线上的浮动编辑框 (表达式编辑框) 的底边, 内容坐标 (不减滚动); 没有编辑框时为 0。
    /// 编辑框可能比它盖住的行高很多: 竖直滚动范围要包含它 (见 <see cref="MaxScrollY"/>),
    /// 否则编辑框靠近时间线底部时下半截既看不到也滚不过去。
    /// </summary>
    public double OverlayBottom { get; private set; }

    /// <summary>视图设置浮动编辑框的底边 (内容坐标, 0 表示没有编辑框); 滚动范围随之变化。</summary>
    public void SetOverlayBottom(double bottom)
    {
        bottom = Math.Max(0, bottom);
        if (Math.Abs(bottom - OverlayBottom) < 0.5) return;
        OverlayBottom = bottom;
        ClampScroll();
        Invalidate();
    }

    /// <summary>
    /// 竖直滚动到刚好能看见内容坐标 [<paramref name="top"/>, <paramref name="bottom"/>] (已经看得见就不动)。
    /// 比视口高时优先顶边。
    /// </summary>
    public void ScrollIntoView(double top, double bottom)
    {
        double y = ScrollY;
        if (bottom > y + ViewportHeight) y = bottom - ViewportHeight;
        if (top < y) y = top;
        if (Math.Abs(y - ScrollY) > 0.01) ScrollTo(y: y);
    }
}
