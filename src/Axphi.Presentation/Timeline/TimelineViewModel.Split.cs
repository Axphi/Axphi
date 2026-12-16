using Axphi.Core.Animation;
using Axphi.Core.Editing;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.Timeline;

/// <summary>
/// 时间线: 双向关键帧 (同一时刻有进入值和离开值, 在这一时刻瞬间跳变, 见 <see cref="Keyframe{T}.InValue"/>)。
/// 平时放的都是普通关键帧, 需要运动中途跳变时把它转成双向的, 再改进入值。
/// </summary>
public sealed partial class TimelineViewModel
{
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
        ApplyToKeyframes(targets, k => k.WithInValue(k.BoxedValue), "转为双向关键帧");
    }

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
        PromptRequested?.Invoke(this, new TimelinePrompt(row, ValueFormat.Format(current),
            "进入值: 到达这一时刻之前的值 (这一时刻起是离开值, 即游标停在这里时显示的值)",
            text =>
            {
                if (ValueFormat.TryParse(prop.ValueType, text, current, out var v)) SetSelectedInValue(v);
            }));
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
            RaiseSelectionChanged();
        }
        bool anySplittable = _selectedKeyframes.Any(k => k.Property.SupportsSplitKeyframes);
        return
        [
            new("转为双向关键帧", () => SplitKeyframesCommand.Execute(null), CanSplitKeyframes()),
            new("转为普通关键帧", () => UnsplitKeyframesCommand.Execute(null), CanUnsplitKeyframes()),
            new("编辑进入值...", RequestInValueEdit, anySplittable),
            TimelineAction.Separator,
            new("删除", () => DeleteSelectionCommand.Execute(null), CanDeleteSelection()),
        ];
    }
}
