using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.Model;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.Timeline;

/// <summary>
/// 时间线: 双向关键帧 (同一时刻有进入值和离开值, 在这一时刻瞬间跳变, 见 <see cref="Keyframe{T}.InValue"/>)。
/// 平时放的都是普通关键帧, 需要运动中途跳变时把它转成双向的, 再改进入值。
/// <para>游标停在双向关键帧上时, 属性行的数值区显示 "进入值 → 离开值", 两边都可以直接拖动或单击输入;
/// 关键帧导航 (◀ ◆ ▶) 的右键菜单可以把游标处的关键帧转成双向 / 普通的; 关键帧区域里 Alt+单击关键帧直接切换。</para>
/// </summary>
public sealed partial class TimelineViewModel
{
    /// <summary>请求视图在属性行的进入值 (第几个分量) 上显示输入框。</summary>
    public event EventHandler<(PropertyRow Row, int Component)>? InValueEditRequested;

    /// <summary>
    /// 游标处的双向关键帧 (属性行的数值区要分成 "进入值 → 离开值" 时); 不是双向的、属性不支持双向 (离散类型、BPM)
    /// 或表达式启用 (显示的是表达式的结果) 时为 null。
    /// </summary>
    public IKeyframe? SplitKeyframeAtPlayhead(PropertyRow row)
    {
        if (!row.Property.SupportsSplitKeyframes || !row.Property.IsAnimated) return null;
        if (KeyframeAtPlayhead(row) is not { IsSplit: true } k) return null;
        return ExpressionStateOf(row) == ExpressionState.Active ? null : k;
    }

    /// <summary>
    /// 改游标处双向关键帧的进入值 (普通关键帧先转成双向)。<paramref name="mergeKey"/> 非空时可在事务中链式合并 (拖动数值)。
    /// 返回是否修改。
    /// </summary>
    public bool SetInValueAtPlayhead(PropertyRow row, object value, string? mergeKey = null)
    {
        var prop = row.Property;
        if (!prop.SupportsSplitKeyframes || value.GetType() != prop.ValueType) return false;
        value = PropertyRules.Constrain(prop, Chart.IsIllegalMode, value);
        if (KeyframeAtPlayhead(row) is not { } existing || Equals(existing.BoxedInValue, value)) return false;
        var replaced = existing.WithInValue(value);
        ReplaceSelected(prop, existing, replaced); // 先改选择: 执行后会清理失效的选择
        Session.Execute(new KeyframesCommand("修改" + row.Name + "进入值", [new KeyframeChange(prop, existing, replaced)], mergeKey));
        return true;
    }

    /// <summary>输入游标处双向关键帧的进入值 (Vec2 可以只输入一个分量)。无法解析时返回 false。</summary>
    public bool TrySetInValueFromText(PropertyRow row, string text, int component = -1)
    {
        if (SplitKeyframeAtPlayhead(row)?.BoxedInValue is not { } current) return false;
        var type = row.Property.ValueType;
        var display = DisplayOf(row);
        object value;
        if (component >= 0 && ValueFormat.ScrubComponents(type) == 2)
        {
            string composed = component == 0 ? text : ", " + text;
            if (!ValueFormat.TryParse(type, composed, current, display, out value)) return false;
        }
        else if (!ValueFormat.TryParse(type, text, current, display, out value)) return false;
        SetInValueAtPlayhead(row, value);
        return true;
    }

    /// <summary>
    /// 属性行数值框的位置 (视图坐标 x 与宽度): 游标在双向关键帧上时分成进入值 / 离开值两半, 否则整块 (Vec2 两个分量)。
    /// <paramref name="component"/> 为 -1 时是整个数值区 (离散类型的输入框)。
    /// </summary>
    public (double X, double Width) ValueBoxOf(PropertyRow row, bool inValue, int component)
    {
        var l = Layout;
        int comps = ValueFormat.ScrubComponents(row.Property.ValueType);
        if (component < 0 || comps == 0) return (l.ValueX, l.ValueWidth);
        if (inValue || SplitKeyframeAtPlayhead(row) is not null) return l.SplitValueComponent(inValue, component, comps);
        return l.ValueComponent(component, comps);
    }

    /// <summary>输入框里的初始文本: 某个分量 (Vec2) 或整个值。</summary>
    public static string ComponentText(object value, int component) =>
        component >= 0 && value is Core.Mathematics.Vec2 v ? TimeFormat.Number(component == 0 ? v.X : v.Y) : ValueFormat.Format(value);

    /// <summary>输入框里的初始文本, 按属性的显示方式 (百分比显示 ×100、坐标写法, 不带单位符号)。</summary>
    public string ComponentText(PropertyRow row, object value, int component) =>
        ValueFormat.EditText(value, component, DisplayOf(row));

    /// <summary>
    /// 游标处的关键帧转成双向 / 转回普通的 (一步撤销); 游标处没有关键帧时添加一个双向关键帧 (进入值与离开值都取当前值)。
    /// 属性不支持双向时什么都不做。返回是否修改。
    /// </summary>
    public bool ToggleSplitAtPlayhead(PropertyRow row)
    {
        var prop = row.Property;
        if (!prop.SupportsSplitKeyframes) return false;
        if (KeyframeAtPlayhead(row) is { } k)
            return ApplyToKeyframes([new KeyframeRef(prop, k)], x => x.IsSplit ? x.WithInValue(null) : SplitOf(x),
                k.IsSplit ? "转为普通关键帧" : "转为双向关键帧");
        var value = CurrentValue(row);
        var nk = PropertyRules.CreateKeyframe(prop, Chart.IsIllegalMode, PlayheadTimeRef(), value, Easing.Linear).WithInValue(value);
        Session.Execute(new KeyframesCommand("添加双向关键帧", [new KeyframeChange(prop, null, nk)]));
        _selectedKeyframes.Clear();
        _selectedKeyframes.Add(new KeyframeRef(prop, nk));
        RaiseSelectionChanged();
        return true;
    }

    /// <summary>"转为双向" 菜单项的文字 (随游标处关键帧的状态变化); 属性不支持双向时为 null。</summary>
    public string? SplitAtPlayheadHeader(PropertyRow row)
    {
        if (!row.Property.SupportsSplitKeyframes) return null;
        return KeyframeAtPlayhead(row) switch
        {
            null => "在游标处添加双向关键帧",
            { IsSplit: true } => "转为普通关键帧",
            _ => "转为双向关键帧 (进入值 → 离开值)",
        };
    }

    /// <summary>属性行关键帧导航 (◀ ◆ ▶) 的右键菜单: 游标处关键帧的添加 / 删除, 转为双向 / 普通。</summary>
    public IReadOnlyList<TimelineAction> PlayheadKeyframeActions(PropertyRow row)
    {
        var list = new List<TimelineAction>
        {
            new(KeyframeAtPlayhead(row) is null ? "在游标处添加关键帧" : "删除游标处的关键帧", () => ToggleKeyframeAtPlayhead(row)),
        };
        if (SplitAtPlayheadHeader(row) is { } header) list.Add(new(header, () => ToggleSplitAtPlayhead(row)));
        if (KeyframeAtPlayhead(row) is { } k && KeyframeExpressionActions(row, k) is { Count: > 0 } exprActions)
        {
            list.Add(TimelineAction.Separator);
            list.AddRange(exprActions);
        }
        return list;
    }

    /// <summary>轨道头的右键菜单: 在属性行的关键帧导航上时只列出游标处关键帧的操作, 否则是图层菜单。</summary>
    public IReadOnlyList<TimelineAction> HeaderContextActions(double x, double y)
    {
        var hit = HitTestHeader(x, y);
        if (hit.Row is PropertyRow p && hit.Zone is HeaderZone.KeyframePrev or HeaderZone.KeyframeToggle or HeaderZone.KeyframeNext)
            return PlayheadKeyframeActions(p);
        return ContextActions(hit.Row);
    }

    /// <summary>选中的关键帧里有能转成双向的 (属性支持, 还不是双向)。</summary>
    private bool CanSplitKeyframes() => _selectedKeyframes.Any(k => k.Property.SupportsSplitKeyframes && !k.Keyframe.IsSplit);

    /// <summary>选中的关键帧里有双向的。</summary>
    private bool CanUnsplitKeyframes() => _selectedKeyframes.Any(k => k.Keyframe.IsSplit);

    /// <summary>
    /// 把选中的关键帧转成双向的: 进入值先取它现在的值 (画面不变), 之后可以单独修改 (<see cref="RequestInValueEdit"/>)。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSplitKeyframes))]
    private void SplitKeyframes()
    {
        var targets = _selectedKeyframes.Where(k => k.Property.SupportsSplitKeyframes && !k.Keyframe.IsSplit).ToList();
        ApplyToKeyframes(targets, SplitOf, "转为双向关键帧");
    }

    /// <summary>普通关键帧转成双向的: 进入值取它的值, 离开值的表达式也复制给进入值 (求值结果不变)。</summary>
    private static IKeyframe SplitOf(IKeyframe k) => k.WithInValue(k.BoxedValue).WithExpression(true, k.ValueExpression);

    /// <summary>把选中的双向关键帧转回普通的: 去掉进入值, 前一段缓动改为直接到达离开值 (不再跳变)。</summary>
    [RelayCommand(CanExecute = nameof(CanUnsplitKeyframes))]
    private void UnsplitKeyframes()
    {
        var targets = _selectedKeyframes.Where(k => k.Keyframe.IsSplit).ToList();
        ApplyToKeyframes(targets, k => k.WithInValue(null), "转为普通关键帧");
    }

    /// <summary>
    /// 设置选中的双向关键帧的进入值 (同一类型的值)。不是双向的关键帧先转成双向。返回是否修改。
    /// </summary>
    public bool SetSelectedInValue(object value)
    {
        var type = value.GetType();
        var targets = _selectedKeyframes.Where(k => k.Property.SupportsSplitKeyframes && k.Property.ValueType == type).ToList();
        return ApplyToKeyframes(targets, k => Equals(k.BoxedInValue, value) ? k : k.WithInValue(value), "修改进入值");
    }

    /// <summary>
    /// 请求输入进入值: 选中的关键帧里第一个能双向的作为参照 (输入框显示它的进入值, 普通关键帧显示它的值),
    /// 应用到选中的所有同类型关键帧。
    /// </summary>
    public void RequestInValueEdit()
    {
        var first = _selectedKeyframes.FirstOrDefault(k => k.Property.SupportsSplitKeyframes);
        if (first.Property is null) return;
        var prop = first.Property;
        var current = first.Keyframe.BoxedInValue ?? first.Keyframe.BoxedValue;
        var row = Rows.OfType<PropertyRow>().FirstOrDefault(r => ReferenceEquals(r.Property, prop))
                  ?? Rows.FirstOrDefault();
        if (row is null) return;
        if (row.Top < ScrollY) ScrollTo(y: row.Top);
        else if (row.Bottom > ScrollY + ViewportHeight) ScrollTo(y: row.Bottom - ViewportHeight);
        // 参照的属性行 (找不到时退回第一行, 那时按属性本身的单位显示)
        ValueDisplay display = row is PropertyRow pr && ReferenceEquals(pr.Property, prop) ? DisplayOf(pr) : ValueFormat.UnitOf(prop);
        PromptRequested?.Invoke(this, new TimelinePrompt(row, ValueFormat.EditText(current, -1, display),
            "进入值: 到达这一时刻之前的值 (这一时刻起是离开值, 即游标停在这里时显示的值)",
            text =>
            {
                if (ValueFormat.TryParse(prop.ValueType, text, current, display, out var v)) SetSelectedInValue(v);
            }));
    }

    /// <summary>
    /// Alt+单击关键帧区域里的关键帧, 在双向和普通之间切换 (一步撤销, 同右键菜单的"转为双向 / 普通关键帧"):
    /// <list type="bullet">
    /// <item>点的是选中的关键帧之一: 选中的所有能双向的关键帧一起转, 方向按点的这个 (它是双向的 → 全部转为普通, 否则全部转为双向;
    /// 已经是目标状态的不动), 选择不变。</item>
    /// <item>点的是没选中的关键帧: 只选中它 (连同所在图层), 只转它。</item>
    /// </list>
    /// </summary>
    private void ToggleSplitOnClick(KeyframeRef hit, JudgeLine? owner)
    {
        if (_selectedKeyframes.Contains(hit))
        {
            bool unsplit = hit.Keyframe.IsSplit;
            var targets = _selectedKeyframes
                .Where(k => k.Property.SupportsSplitKeyframes && k.Keyframe.IsSplit == unsplit)
                .ToList();
            if (!ApplyToKeyframes(targets, k => unsplit ? k.WithInValue(null) : SplitOf(k), unsplit ? "转为普通关键帧" : "转为双向关键帧"))
                RaiseSelectionChanged();
            return;
        }
        _selectedKeyframes.Clear();
        _selectedMeterBeats.Clear();
        _selectedProperties.Clear();
        _selectedKeyframes.Add(hit);
        if (owner is not null) SelectOwnerLayers([owner], []);
        bool split = hit.Keyframe.IsSplit;
        if (!ApplyToKeyframes([hit], k => k.IsSplit ? k.WithInValue(null) : SplitOf(k), split ? "转为普通关键帧" : "转为双向关键帧"))
            RaiseSelectionChanged();
    }

    /// <summary>对一批关键帧做同样的替换 (一步撤销), 选择跟着换。返回是否有改动。</summary>
    private bool ApplyToKeyframes(IEnumerable<KeyframeRef> targets, Func<IKeyframe, IKeyframe> map, string description)
    {
        var changes = new List<KeyframeChange>();
        foreach (var t in targets)
        {
            var nk = map(t.Keyframe);
            if (ReferenceEquals(nk, t.Keyframe)) continue;
            changes.Add(new KeyframeChange(t.Property, t.Keyframe, nk));
            ReplaceSelected(t.Property, t.Keyframe, nk);
        }
        if (changes.Count == 0) return false;
        Session.Execute(new KeyframesCommand(description, changes));
        RaiseSelectionChanged();
        return true;
    }

    /// <summary>
    /// 关键帧区域的右键菜单: 指针在关键帧上时 (没选中的先单独选中它), 列出关键帧的操作; 不在关键帧上时没有菜单。
    /// </summary>
    public IReadOnlyList<TimelineAction> GraphContextActions(double x, double y)
    {
        if (HitTestKeyframe(x, y) is not { } hit) return [];
        if (!_selectedKeyframes.Contains(hit))
        {
            _selectedKeyframes.Clear();
            _selectedKeyframes.Add(hit);
            _selectedProperties.Clear();
            if ((RowAtY(y) as PropertyRow)?.Owner is { } owner) SelectOwnerLayers([owner], []);
            RaiseSelectionChanged();
        }
        bool anySplittable = _selectedKeyframes.Any(k => k.Property.SupportsSplitKeyframes);
        var list = new List<TimelineAction>
        {
            new("转为双向关键帧", () => SplitKeyframesCommand.Execute(null), CanSplitKeyframes()),
            new("转为普通关键帧", () => UnsplitKeyframesCommand.Execute(null), CanUnsplitKeyframes()),
            new("编辑进入值...", RequestInValueEdit, anySplittable),
        };
        // 关键帧表达式: 编辑的是右键的这个关键帧, 移除作用于选中的全部
        if (PropertyRowOf(hit.Property) is { } row
            && KeyframeExpressionActions(row, hit.Keyframe, _selectedKeyframes.ToList()) is { Count: > 0 } exprActions)
        {
            list.Add(TimelineAction.Separator);
            list.AddRange(exprActions);
        }
        // BPM 关键帧: 烘焙 BPM 曲线 (到下一个 BPM 关键帧)
        if (hit.Keyframe is Core.Timing.TempoKeyframe tempoKey)
        {
            list.Add(TimelineAction.Separator);
            list.Add(BpmBakeAction(tempoKey));
        }
        list.Add(TimelineAction.Separator);
        list.Add(new("删除", () => DeleteSelectionCommand.Execute(null), CanDeleteSelection()));
        return list;
    }
}
