using Axphi.Core.Animation;
using Axphi.Core.History;

namespace Axphi.Core.Editing;

/// <summary>
/// 会改动关键帧的命令: 列出它的关键帧变化 (旧 → 新, 见 <see cref="KeyframeChange"/>)。
/// 关键帧是不可变记录, 改值 / 时间 / 缓动都是换成新对象; 界面据此把指向旧对象的引用 (例如选择) 换成新的。
/// </summary>
public interface IKeyframeChangeSource
{
    /// <summary>执行时的关键帧变化, 按执行顺序 (撤销时反过来)。</summary>
    IEnumerable<KeyframeChange> KeyframeChanges { get; }
}

/// <summary>命令里"一个关键帧换成另一个"的对应 (给选择等跟着换)。</summary>
public static class KeyframeReplacements
{
    /// <summary>
    /// <paramref name="command"/> 按 <paramref name="direction"/> 生效时, 哪些关键帧换成了哪些: 执行 / 重做时 旧 → 新, 撤销时 新 → 旧;
    /// 按发生的先后 (撤销时倒过来), 所以同一个关键帧被连着换了几次时按顺序跟着换就能到最后那个。
    /// 只列替换 (新增、删除的不算)。<see cref="CompositeCommand"/> 里嵌套的命令也算; 不改关键帧的命令什么都不列。
    /// </summary>
    public static IEnumerable<(IAnimatedProperty Property, IKeyframe From, IKeyframe To)> Of(IUndoableCommand command, HistoryDirection direction)
    {
        var changes = new List<KeyframeChange>();
        Collect(command, changes);
        if (direction == HistoryDirection.Undo)
        {
            for (int i = changes.Count - 1; i >= 0; i--)
                if (changes[i] is { Old: { } old, New: { } @new } c) yield return (c.Property, @new, old);
        }
        else
        {
            foreach (var c in changes)
                if (c is { Old: { } old, New: { } @new }) yield return (c.Property, old, @new);
        }
    }

    private static void Collect(IUndoableCommand command, List<KeyframeChange> into)
    {
        switch (command)
        {
            case CompositeCommand composite:
                foreach (var c in composite.Commands) Collect(c, into);
                break;
            case IKeyframeChangeSource source:
                into.AddRange(source.KeyframeChanges);
                break;
        }
    }
}
