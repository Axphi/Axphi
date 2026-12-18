namespace Axphi.Core.History;

/// <summary>可撤销的操作。</summary>
public interface IUndoableCommand
{
    /// <summary>显示在"撤销 xxx"菜单里的描述。</summary>
    string Description { get; }

    void Execute();

    void Undo();

    /// <summary>
    /// 尝试把紧随其后的 <paramref name="next"/> 合并进自己 (仅在事务内调用)。
    /// 合并成功时 <paramref name="next"/> 已经执行过, 合并后撤销自己要撤销两者。
    /// </summary>
    bool TryMerge(IUndoableCommand next) => false;

    /// <summary>
    /// 是否改动谱面内容。为 false 的命令 (例如工作区) 仍然算作未保存的修改,
    /// 但不会让依赖谱面计算结果的缓存失效。
    /// </summary>
    bool AffectsModel => true;
}

/// <summary>命令是怎么生效的: 执行、撤销 (包括事务回滚)、重做。</summary>
public enum HistoryDirection
{
    /// <summary>执行 (包括事务进行中的每一步)。</summary>
    Do,

    /// <summary>撤销; 事务回滚也是 (撤销事务里已经执行的全部命令)。</summary>
    Undo,

    /// <summary>重做。</summary>
    Redo,
}

/// <summary><see cref="UndoStack.Applied"/> 的参数: 刚生效的命令和方向。</summary>
public sealed class HistoryAppliedEventArgs(IUndoableCommand command, HistoryDirection direction) : EventArgs
{
    /// <summary>
    /// 刚执行 / 撤销 / 重做的命令。事务进行中是刚执行的那一步 (即使它已经合并进了前一步);
    /// 撤销、重做事务时是整个事务 (<see cref="CompositeCommand"/> 或唯一的那条); 回滚时是事务里执行过的全部 (<see cref="CompositeCommand"/>)。
    /// </summary>
    public IUndoableCommand Command { get; } = command;

    public HistoryDirection Direction { get; } = direction;

    /// <summary>是否改动谱面内容 (见 <see cref="IUndoableCommand.AffectsModel"/>)。</summary>
    public bool AffectsModel => Command.AffectsModel;
}

/// <summary>
/// 撤销/重做栈 (命令模式)。
/// <para>拖拽等连续操作用 <see cref="BeginTransaction"/> 包起来: 过程中每一步都立即生效 (画面连贯),
/// 能合并的步骤会被合并 (相当于覆盖栈顶), 提交后在栈里只占一条; 取消则全部回滚。</para>
/// </summary>
public sealed class UndoStack(int capacity = 500)
{
    private readonly LinkedList<IUndoableCommand> _undo = new();
    private readonly Stack<IUndoableCommand> _redo = new();
    private readonly Stack<Transaction> _transactions = new();

    public int Capacity { get; } = capacity > 0 ? capacity : 500;

    public bool CanUndo => _undo.Count > 0 && !InTransaction;
    public bool CanRedo => _redo.Count > 0 && !InTransaction;
    public bool InTransaction => _transactions.Count > 0;

    /// <summary>可撤销的步数。</summary>
    public int UndoCount => _undo.Count;

    public string? UndoDescription => CanUndo ? _undo.Last!.Value.Description : null;
    public string? RedoDescription => CanRedo ? _redo.Peek().Description : null;

    /// <summary>撤销栈或重做栈发生变化。</summary>
    public event EventHandler? Changed;

    /// <summary>模型被修改了 (执行、撤销、重做、事务回滚, 包括事务进行中的每一步)。界面据此刷新; 参数说明是哪个命令、哪个方向。</summary>
    public event EventHandler<HistoryAppliedEventArgs>? Applied;

    /// <summary>最近一次 <see cref="Applied"/> 对应的修改是否涉及谱面内容 (见 <see cref="IUndoableCommand.AffectsModel"/>)。</summary>
    public bool LastAppliedAffectsModel { get; private set; } = true;

    /// <summary>撤销栈顶的命令。保存时记下它, 之后比较即可判断工程是否有未保存的修改。</summary>
    public IUndoableCommand? Top => _undo.Last?.Value;

    /// <summary>执行命令并记录。在事务内时记录到事务里。</summary>
    public void Execute(IUndoableCommand command)
    {
        command.Execute();
        if (_transactions.TryPeek(out var tx))
            tx.Append(command);
        else
            Push(command);
        RaiseApplied(command, HistoryDirection.Do);
    }

    public bool Undo()
    {
        if (!CanUndo) return false;
        var cmd = _undo.Last!.Value;
        _undo.RemoveLast();
        cmd.Undo();
        _redo.Push(cmd);
        Changed?.Invoke(this, EventArgs.Empty);
        RaiseApplied(cmd, HistoryDirection.Undo);
        return true;
    }

    public bool Redo()
    {
        if (!CanRedo) return false;
        var cmd = _redo.Pop();
        cmd.Execute();
        _undo.AddLast(cmd);
        Changed?.Invoke(this, EventArgs.Empty);
        RaiseApplied(cmd, HistoryDirection.Redo);
        return true;
    }

    private void RaiseApplied(IUndoableCommand command, HistoryDirection direction)
    {
        LastAppliedAffectsModel = command.AffectsModel;
        Applied?.Invoke(this, new HistoryAppliedEventArgs(command, direction));
    }

    public void Clear()
    {
        if (InTransaction) throw new InvalidOperationException("事务进行中不能清空撤销栈。");
        _undo.Clear();
        _redo.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 开始一个事务。可嵌套: 内层提交后作为一条记录并入外层。
    /// 必须调用 <see cref="Transaction.Commit"/> 或 <see cref="Transaction.Rollback"/>;
    /// 只 Dispose 而不提交视为回滚。
    /// </summary>
    public Transaction BeginTransaction(string description)
    {
        var tx = new Transaction(this, description);
        _transactions.Push(tx);
        return tx;
    }

    internal void Complete(Transaction tx, bool commit)
    {
        if (!_transactions.TryPeek(out var top) || !ReferenceEquals(top, tx))
            throw new InvalidOperationException("只能结束最内层的事务。");
        _transactions.Pop();

        if (!commit)
        {
            // 回滚 = 撤销事务里已经执行的全部 (通知里带上它们, 订阅方按撤销处理)
            var undone = tx.IsEmpty ? null : new CompositeCommand(tx.Description, tx.Commands.ToArray());
            tx.UndoAll();
            if (undone is not null) RaiseApplied(undone, HistoryDirection.Undo);
            return;
        }
        if (tx.IsEmpty) return;

        var composite = tx.ToCommand();
        if (_transactions.TryPeek(out var outer)) outer.Append(composite);
        else Push(composite);
    }

    private void Push(IUndoableCommand command)
    {
        _undo.AddLast(command);
        while (_undo.Count > Capacity) _undo.RemoveFirst();
        _redo.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

public sealed class Transaction : IDisposable
{
    private readonly UndoStack _owner;
    private readonly List<IUndoableCommand> _commands = [];
    private bool _completed;

    internal Transaction(UndoStack owner, string description)
    {
        _owner = owner;
        Description = description;
    }

    public string Description { get; }

    internal bool IsEmpty => _commands.Count == 0;

    /// <summary>事务里已经执行的命令 (合并后的), 按执行顺序。</summary>
    internal IReadOnlyList<IUndoableCommand> Commands => _commands;

    internal void Append(IUndoableCommand command)
    {
        if (_commands.Count > 0 && _commands[^1].TryMerge(command)) return;
        _commands.Add(command);
    }

    internal void UndoAll()
    {
        for (int i = _commands.Count - 1; i >= 0; i--) _commands[i].Undo();
        _commands.Clear();
    }

    internal IUndoableCommand ToCommand() =>
        _commands.Count == 1 && _commands[0].Description == Description
            ? _commands[0]
            : new CompositeCommand(Description, _commands.ToArray());

    public void Commit()
    {
        if (_completed) return;
        _completed = true;
        _owner.Complete(this, commit: true);
    }

    public void Rollback()
    {
        if (_completed) return;
        _completed = true;
        _owner.Complete(this, commit: false);
    }

    public void Dispose() => Rollback();
}

/// <summary>按顺序执行、逆序撤销的一组命令。</summary>
public sealed class CompositeCommand(string description, IReadOnlyList<IUndoableCommand> commands) : IUndoableCommand
{
    public string Description { get; } = description;
    public IReadOnlyList<IUndoableCommand> Commands { get; } = commands;

    public bool AffectsModel => Commands.Any(c => c.AffectsModel);

    public void Execute()
    {
        foreach (var c in Commands) c.Execute();
    }

    public void Undo()
    {
        for (int i = Commands.Count - 1; i >= 0; i--) Commands[i].Undo();
    }
}
