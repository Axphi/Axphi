using Axphi.Core.History;

namespace Axphi.Core.Tests.History;

[TestClass]
public sealed class UndoStackTests
{
    private sealed class Box { public int Value; }

    private static SetValueCommand<int> Set(Box box, int value) =>
        new("改值", box, "Value", v => box.Value = v, box.Value, value);

    [TestMethod]
    public void UndoRedo()
    {
        var box = new Box();
        var stack = new UndoStack();
        stack.Execute(Set(box, 1));
        stack.Execute(Set(box, 2));

        Assert.IsTrue(stack.Undo());
        Assert.AreEqual(1, box.Value);
        Assert.IsTrue(stack.Redo());
        Assert.AreEqual(2, box.Value);
        stack.Undo(); stack.Undo();
        Assert.AreEqual(0, box.Value);
        Assert.IsFalse(stack.Undo());
    }

    [TestMethod]
    public void NewCommandClearsRedo()
    {
        var box = new Box();
        var stack = new UndoStack();
        stack.Execute(Set(box, 1));
        stack.Undo();
        stack.Execute(Set(box, 5));
        Assert.IsFalse(stack.CanRedo);
    }

    [TestMethod]
    public void Drag_MergesIntoSingleEntry()
    {
        var box = new Box();
        var stack = new UndoStack();
        var tx = stack.BeginTransaction("拖动");
        for (int i = 1; i <= 50; i++) stack.Execute(Set(box, i)); // 每一步立刻生效
        Assert.AreEqual(50, box.Value);
        Assert.IsFalse(stack.CanUndo); // 事务中不可撤销
        tx.Commit();

        Assert.AreEqual("拖动", stack.UndoDescription);
        stack.Undo();
        Assert.AreEqual(0, box.Value);
        Assert.IsFalse(stack.CanUndo);
        stack.Redo();
        Assert.AreEqual(50, box.Value);
    }

    [TestMethod]
    public void Transaction_GroupsDifferentCommands()
    {
        var a = new Box();
        var b = new Box();
        var stack = new UndoStack();
        using (var tx = stack.BeginTransaction("一起改"))
        {
            stack.Execute(Set(a, 1));
            stack.Execute(Set(b, 2));
            tx.Commit();
        }
        stack.Undo();
        Assert.AreEqual(0, a.Value);
        Assert.AreEqual(0, b.Value);
    }

    [TestMethod]
    public void Rollback_RestoresEverything()
    {
        var box = new Box();
        var stack = new UndoStack();
        stack.Execute(Set(box, 1));
        using (stack.BeginTransaction("拖动"))
        {
            stack.Execute(Set(box, 7));
            stack.Execute(Set(box, 9));
        } // 未提交 => 回滚 (例如拖动时按 Esc)
        Assert.AreEqual(1, box.Value);
        Assert.AreEqual("改值", stack.UndoDescription);
    }

    [TestMethod]
    public void NestedTransaction_FoldsIntoOuter()
    {
        var box = new Box();
        var stack = new UndoStack();
        var outer = stack.BeginTransaction("外层");
        stack.Execute(Set(box, 1));
        var inner = stack.BeginTransaction("内层");
        stack.Execute(DelegateCmd(box, 10));
        inner.Commit();
        outer.Commit();

        Assert.AreEqual(11, box.Value);
        stack.Undo();
        Assert.AreEqual(0, box.Value);
    }

    [TestMethod]
    public void Capacity_DropsOldest()
    {
        var box = new Box();
        var stack = new UndoStack(capacity: 3);
        for (int i = 1; i <= 5; i++) stack.Execute(Set(box, i));
        int undone = 0;
        while (stack.Undo()) undone++;
        Assert.AreEqual(3, undone);
        Assert.AreEqual(2, box.Value);
    }

    private static DelegateCommand DelegateCmd(Box box, int delta) =>
        new("加", () => box.Value += delta, () => box.Value -= delta);
}
