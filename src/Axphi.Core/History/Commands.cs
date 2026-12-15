namespace Axphi.Core.History;

/// <summary>用两个委托定义的命令。</summary>
public sealed class DelegateCommand(string description, Action execute, Action undo) : IUndoableCommand
{
    public string Description { get; } = description;
    public void Execute() => execute();
    public void Undo() => undo();
}

/// <summary>
/// "把某个对象的某个值从 A 改成 B"。同一对象同一键的连续修改可合并:
/// 合并后保留最初的旧值和最新的新值, 这就是拖拽时"栈顶不断被覆盖"。
/// </summary>
public sealed class SetValueCommand<T>(string description, object target, string key, Action<T> apply, T oldValue, T newValue)
    : IUndoableCommand
{
    public string Description { get; } = description;
    public object Target { get; } = target;
    public string Key { get; } = key;
    public T OldValue { get; } = oldValue;
    public T NewValue { get; private set; } = newValue;

    public void Execute() => apply(NewValue);

    public void Undo() => apply(OldValue);

    public bool TryMerge(IUndoableCommand next)
    {
        if (next is not SetValueCommand<T> s || !ReferenceEquals(s.Target, Target) || s.Key != Key) return false;
        NewValue = s.NewValue;
        return true;
    }
}
