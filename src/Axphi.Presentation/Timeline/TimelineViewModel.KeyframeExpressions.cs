using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.Model;

namespace Axphi.Presentation.Timeline;

/// <summary>编辑关键帧表达式的请求: 属性行、关键帧 (按引用) 和值槽 (<see cref="InSlot"/>: 双向关键帧的进入值)。</summary>
public sealed record KeyframeExpressionEdit(PropertyRow Row, IKeyframe Keyframe, bool InSlot);

/// <summary>关键帧表达式在时间线上的状态。</summary>
public enum KeyframeExpressionState
{
    /// <summary>没有表达式。</summary>
    None,
    /// <summary>有表达式, 正常求值。</summary>
    Active,
    /// <summary>有表达式出错 (语法或运行错误, 退回存的常量)。</summary>
    Error,
}

/// <summary>
/// 时间线: 关键帧表达式 (关键帧的值槽是表达式, 见 <see cref="Keyframe{T}.ValueExpression"/>)。
/// <para>右键关键帧 (或游标在关键帧上时右键 ◀ ◆ ▶) → "编辑关键帧表达式…" 打开和属性表达式相同的编辑框, 盖在属性行下面;
/// 双向关键帧的进入值和离开值分开编辑。轨道头拖动 / 输入数值改的是存的常量 (表达式里的 value), 不是表达式。</para>
/// </summary>
public sealed partial class TimelineViewModel
{
    /// <summary>编辑关键帧表达式时显示的简短帮助。</summary>
    public const string KeyframeExpressionHelp =
        "value 关键帧里存的值 · time 毫秒 · sec 秒 · beat 拍 · bpm · self / thisLine / parent · line(\"名字\").rotation\n" +
        "两个关键帧之间按缓动混合两端在当前时刻的结果 · 多行时用 return · Ctrl+Enter 确定, Esc 取消";

    /// <summary>请求视图打开关键帧表达式的编辑框。</summary>
    public event EventHandler<KeyframeExpressionEdit>? KeyframeExpressionEditRequested;

    /// <summary>属性 (当前可见的行里) 的属性行。</summary>
    public PropertyRow? PropertyRowOf(IAnimatedProperty property) =>
        Rows.OfType<PropertyRow>().FirstOrDefault(r => ReferenceEquals(r.Property, property));

    /// <summary>关键帧还在属性里 (按引用; 改过的关键帧是新对象)。</summary>
    public static bool ContainsKeyframe(IAnimatedProperty property, IKeyframe keyframe) => property.IndexOfKeyframe(keyframe) >= 0;

    /// <summary>
    /// 请求编辑关键帧某个值槽的表达式 (编辑框里先填现有的表达式, 没有时填 <see cref="DefaultExpression"/>; 提交时才写进谱面)。
    /// 属性不支持关键帧表达式、关键帧已不在属性里、普通关键帧的进入值槽时什么都不做。
    /// </summary>
    public void RequestKeyframeExpressionEdit(PropertyRow row, IKeyframe keyframe, bool inSlot)
    {
        if (!row.Property.SupportsKeyframeExpressions || !ContainsKeyframe(row.Property, keyframe)) return;
        if (inSlot && !keyframe.IsSplit) return;
        // 属性行滚进可见区域 (编辑框盖在它下面)
        if (row.Top < ScrollY) ScrollTo(y: row.Top);
        else if (row.Bottom > ScrollY + ViewportHeight) ScrollTo(y: row.Bottom - ViewportHeight);
        KeyframeExpressionEditRequested?.Invoke(this, new KeyframeExpressionEdit(row, keyframe, inSlot));
    }

    /// <summary>编辑框里的初始文本。</summary>
    public static string KeyframeExpressionInitialText(IKeyframe keyframe, bool inSlot) => keyframe.ExpressionOf(inSlot) ?? DefaultExpression;

    /// <summary>编辑框标题: "关键帧表达式 · 属性名 · 时间 (进入值 / 离开值)"。</summary>
    public string KeyframeExpressionTitle(KeyframeExpressionEdit edit)
    {
        string slot = edit.Keyframe.IsSplit ? edit.InSlot ? " · 进入值" : " · 离开值" : "";
        return $"关键帧表达式 · {edit.Row.Name} · {TimeFormat.Clock(Rulers.ToMs(edit.Keyframe.Time))}{slot}";
    }

    /// <summary>
    /// 提交关键帧值槽的表达式 (一步撤销)。文本为空等于去掉表达式; 没有变化、关键帧已不在属性里时什么都不做。返回是否修改了谱面。
    /// </summary>
    public bool CommitKeyframeExpression(IAnimatedProperty property, IKeyframe keyframe, bool inSlot, string text)
    {
        if (!property.SupportsKeyframeExpressions || !ContainsKeyframe(property, keyframe)) return false;
        var expression = KeyframeExpressions.Normalize(text);
        var old = keyframe.ExpressionOf(inSlot);
        if (expression == old) return false;
        var replaced = keyframe.WithExpression(inSlot, expression);
        if (ReferenceEquals(replaced, keyframe)) return false;
        string desc = expression is null ? "移除关键帧表达式" : old is null ? "添加关键帧表达式" : "修改关键帧表达式";
        ReplaceSelected(property, keyframe, replaced); // 先改选择: 执行后会清理失效的选择
        Session.Execute(new KeyframesCommand(desc, [new KeyframeChange(property, keyframe, replaced)]));
        RaiseSelectionChanged();
        return true;
    }

    /// <summary>去掉一批关键帧上的全部表达式 (进入值和离开值, 一步撤销)。返回是否修改。</summary>
    public bool RemoveKeyframeExpressions(IEnumerable<KeyframeRef> targets) =>
        ApplyToKeyframes(targets.Where(t => t.Keyframe.HasExpression),
            k => k.WithExpression(false, null).WithExpression(true, null), "移除关键帧表达式");

    /// <summary>
    /// 关键帧表达式的菜单项: 编辑 (双向关键帧的进入值和离开值分开), 移除。
    /// <paramref name="removeTargets"/> 是 "移除" 作用的关键帧 (关键帧区域的右键菜单是选中的全部), 默认只有这一个。
    /// 属性不支持关键帧表达式时没有。
    /// </summary>
    public IReadOnlyList<TimelineAction> KeyframeExpressionActions(PropertyRow row, IKeyframe keyframe, IReadOnlyList<KeyframeRef>? removeTargets = null)
    {
        if (!row.Property.SupportsKeyframeExpressions) return [];
        removeTargets ??= [new KeyframeRef(row.Property, keyframe)];
        var list = new List<TimelineAction>();
        if (keyframe.IsSplit)
        {
            list.Add(new("编辑关键帧表达式 (进入值)…", () => RequestKeyframeExpressionEdit(row, keyframe, true)));
            list.Add(new("编辑关键帧表达式 (离开值)…", () => RequestKeyframeExpressionEdit(row, keyframe, false)));
        }
        else
        {
            list.Add(new("编辑关键帧表达式…", () => RequestKeyframeExpressionEdit(row, keyframe, false)));
        }
        var targets = removeTargets.Where(t => t.Property.SupportsKeyframeExpressions).ToList();
        list.Add(new("移除关键帧表达式", () => RemoveKeyframeExpressions(targets), targets.Any(t => t.Keyframe.HasExpression)));
        return list;
    }

    /// <summary>
    /// 关键帧值槽的表达式错误 (语法或运行错误), 没有表达式或没有错误时为 null。
    /// 运行错误只在求值时才知道, 所以先在关键帧的时刻求一次这个值槽。
    /// </summary>
    public string? KeyframeExpressionErrorOf(IAnimatedProperty property, IKeyframe keyframe, bool inSlot)
    {
        if (keyframe.ExpressionOf(inSlot) is null) return null;
        property.EvaluateSlotBoxed(keyframe, inSlot, Rulers.ToMs(keyframe.Time), Rulers);
        return Session.Expressions.KeyframeErrorOf(property, keyframe, inSlot);
    }

    /// <summary>关键帧的表达式状态 (任一值槽出错即为出错)。</summary>
    public KeyframeExpressionState KeyframeExpressionStateOf(IAnimatedProperty property, IKeyframe keyframe)
    {
        if (!keyframe.HasExpression) return KeyframeExpressionState.None;
        return KeyframeExpressionErrorOf(property, keyframe, false) is not null || KeyframeExpressionErrorOf(property, keyframe, true) is not null
            ? KeyframeExpressionState.Error
            : KeyframeExpressionState.Active;
    }

    /// <summary>
    /// 关键帧的悬停提示 (带表达式时): 每个带表达式的值槽的表达式、存的值 (value) 和错误。没有表达式时为 null。
    /// </summary>
    public string? KeyframeExpressionTooltip(PropertyRow row, IKeyframe keyframe)
    {
        if (!keyframe.HasExpression) return null;
        var display = DisplayOf(row);
        var lines = new List<string>();
        foreach (bool inSlot in new[] { true, false })
        {
            if (keyframe.ExpressionOf(inSlot) is not { } expr) continue;
            string slot = keyframe.IsSplit ? inSlot ? "进入值" : "离开值" : "值";
            var constant = inSlot ? keyframe.BoxedInValue! : keyframe.BoxedValue;
            if (lines.Count > 0) lines.Add("");
            lines.Add($"关键帧表达式 ({slot}): {expr}");
            lines.Add($"存的值 value = {ValueFormat.EditText(constant, -1, display)} (拖动 / 输入数值改的是它)");
            if (KeyframeExpressionErrorOf(row.Property, keyframe, inSlot) is { } error) lines.Add("⚠ " + error + " (按存的值求值)");
        }
        return string.Join("\n", lines);
    }

    /// <summary>游标处的关键帧 (属性行的数值区要标成表达式颜色时)。离开值槽带表达式时才算。</summary>
    public IKeyframe? ExpressionKeyframeAtPlayhead(PropertyRow row) =>
        row.Property.SupportsKeyframeExpressions && row.Property.IsAnimated && KeyframeAtPlayhead(row) is { ValueExpression: not null } k ? k : null;

    /// <summary>
    /// 轨道头上拖动 / 输入数值时的起点: 游标在离开值带表达式的关键帧上时是存的常量 (改的是它, 不是表达式的结果),
    /// 否则就是当前值 (<see cref="CurrentValue"/>)。预览、属性面板里拖动 / 输入也用它。
    /// </summary>
    public object EditBaseValue(IAnimatedProperty property)
    {
        if (property.SupportsKeyframeExpressions && property.IsAnimated && KeyframeAt(property, Playhead.Ms) is { ValueExpression: not null } k)
            return PropertyRules.Effective(property, Chart.IsIllegalMode, k.BoxedValue);
        return PropertyRules.Effective(property, Chart.IsIllegalMode, property.EvaluateBoxed(Playhead.Ms, Rulers));
    }

    /// <summary>属性行上拖动 / 输入数值的起点 (见 <see cref="EditBaseValue(IAnimatedProperty)"/>)。</summary>
    public object EditBaseValue(PropertyRow row) => EditBaseValue(row.Property);
}
