using Axphi.Core.Animation;
using Axphi.Core.History;

namespace Axphi.Core.Editing;

/// <summary>修改属性的表达式 (开关和/或文本)。同一属性的连续修改在事务里合并。</summary>
public sealed class SetExpressionCommand(IExpressionTarget target, bool enabled, string text, string description = "修改表达式")
    : IUndoableCommand
{
    private readonly bool _oldEnabled = target.ExpressionEnabled;
    private readonly string _oldText = target.ExpressionText;
    private bool _enabled = enabled;
    private string _text = text;

    public string Description { get; } = description;

    public IExpressionTarget Target { get; } = target;

    public void Execute()
    {
        Target.ExpressionEnabled = _enabled;
        Target.ExpressionText = _text;
    }

    public void Undo()
    {
        Target.ExpressionEnabled = _oldEnabled;
        Target.ExpressionText = _oldText;
    }

    public bool TryMerge(IUndoableCommand next)
    {
        if (next is not SetExpressionCommand s || !ReferenceEquals(s.Target, Target)) return false;
        _enabled = s._enabled;
        _text = s._text;
        return true;
    }
}
