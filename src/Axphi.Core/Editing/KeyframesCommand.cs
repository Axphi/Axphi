using Axphi.Core.Animation;
using Axphi.Core.History;

namespace Axphi.Core.Editing;

/// <summary>一处关键帧变化: Old 为 null 表示新增, New 为 null 表示删除, 都有表示替换 (移动、改值、改缓动)。</summary>
public readonly record struct KeyframeChange(IAnimatedProperty Property, IKeyframe? Old, IKeyframe? New);

/// <summary>
/// 一组关键帧变化, 作为一条撤销记录。
/// <para>带 <see cref="MergeKey"/> 的命令在事务里可以链式合并: 上一步产生的关键帧 (New) 正好是下一步要替换的 (Old) 时,
/// 合并成"最初 → 最新"。拖动关键帧时每次移动鼠标都执行一次, 合并后栈里只剩一条。</para>
/// </summary>
public sealed class KeyframesCommand : IUndoableCommand, IKeyframeChangeSource
{
    private readonly List<KeyframeChange> _changes;
    private int[] _removedAt = [];

    public KeyframesCommand(string description, IEnumerable<KeyframeChange> changes, string? mergeKey = null)
    {
        Description = description;
        _changes = changes.ToList();
        MergeKey = mergeKey;
    }

    public string Description { get; }
    public string? MergeKey { get; }
    public IReadOnlyList<KeyframeChange> Changes => _changes;

    IEnumerable<KeyframeChange> IKeyframeChangeSource.KeyframeChanges => _changes;

    public void Execute()
    {
        _removedAt = new int[_changes.Count];
        for (int i = 0; i < _changes.Count; i++)
        {
            var (p, old, @new) = _changes[i];
            if (old is null && @new is not null) p.AddKeyframe(@new);
            else if (old is not null && @new is null)
            {
                _removedAt[i] = p.IndexOfKeyframe(old);
                p.RemoveKeyframe(old);
            }
            else if (old is not null && @new is not null)
            {
                if (!p.ReplaceKeyframe(old, @new)) throw new InvalidOperationException("要替换的关键帧不存在。");
            }
        }
    }

    public void Undo()
    {
        for (int i = _changes.Count - 1; i >= 0; i--)
        {
            var (p, old, @new) = _changes[i];
            if (old is null && @new is not null) p.RemoveKeyframe(@new);
            else if (old is not null && @new is null)
            {
                int at = _removedAt[i];
                if (at >= 0 && at <= p.KeyframeList.Count) p.InsertKeyframe(at, old);
                else p.AddKeyframe(old);
            }
            else if (old is not null && @new is not null) p.ReplaceKeyframe(@new, old);
        }
    }

    public bool TryMerge(IUndoableCommand next)
    {
        if (MergeKey is null || next is not KeyframesCommand k || k.MergeKey != MergeKey) return false;

        // 先确认能完整链接, 再修改自己
        var indexOfNew = new Dictionary<IKeyframe, int>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < _changes.Count; i++)
            if (_changes[i].New is { } n) indexOfNew[n] = i;
        foreach (var c in k._changes)
            if (c.Old is not null && !indexOfNew.ContainsKey(c.Old)) return false;

        var removedAt = _removedAt.ToList();
        for (int j = 0; j < k._changes.Count; j++)
        {
            var c = k._changes[j];
            if (c.Old is null)
            {
                _changes.Add(c);
                removedAt.Add(-1);
                continue;
            }
            int i = indexOfNew[c.Old];
            _changes[i] = _changes[i] with { New = c.New };
            if (c.New is null) removedAt[i] = k._removedAt[j];
        }

        // 新增后又删除的, 等于什么都没发生
        for (int i = _changes.Count - 1; i >= 0; i--)
        {
            if (_changes[i].Old is null && _changes[i].New is null)
            {
                _changes.RemoveAt(i);
                removedAt.RemoveAt(i);
            }
        }
        _removedAt = removedAt.ToArray();
        return true;
    }
}
