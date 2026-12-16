using Axphi.Core.Editing;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.Timeline;

/// <summary>关键帧简化命令。</summary>
public sealed partial class TimelineViewModel
{
    /// <summary>
    /// 把"1 个单位长的线性斜坡"合并成定格关键帧 (见 <see cref="KeyframeSimplifier.MergeUnitRamps"/>)。
    /// 选中了关键帧时只处理选中的 (斜坡起点在选中里); 否则处理选中判定线 (及其 note) 的全部属性。一步撤销。
    /// 导入官谱时不自动做: 有的用户想看官谱的原始结构, 由用户决定。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanMergeUnitRamps))]
    private void MergeUnitRamps()
    {
        var changes = new List<KeyframeChange>();
        if (_selectedKeyframes.Count > 0)
        {
            foreach (var group in _selectedKeyframes.GroupBy(k => k.Property, ReferenceEqualityComparer.Instance))
            {
                var prop = (Axphi.Core.Animation.IAnimatedProperty)group.Key!;
                var chosen = group.Select(k => k.Keyframe).ToHashSet(ReferenceEqualityComparer.Instance);
                changes.AddRange(KeyframeSimplifier.MergeUnitRamps(prop, Rulers, chosen.Contains));
            }
        }
        else
        {
            foreach (var line in SelectedLines)
                foreach (var prop in AllProperties(line))
                    changes.AddRange(KeyframeSimplifier.MergeUnitRamps(prop, Rulers));
        }
        LastMergedRamps = changes.Count / 2;
        if (changes.Count == 0) return;
        foreach (var ch in changes)
            if (ch.Old is { } o && ch.New is { } n) ReplaceSelected(ch.Property, o, n);
        Session.Execute(new KeyframesCommand($"合并 {LastMergedRamps} 处 1 单位斜坡为定格", changes));
    }

    private bool CanMergeUnitRamps() => _selectedKeyframes.Count > 0 || _selectedNodes.Count > 0;

    /// <summary>上一次合并了几处 (界面提示用)。</summary>
    public int LastMergedRamps { get; private set; }
}
