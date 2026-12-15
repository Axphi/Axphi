using Axphi.Core.History;
using Axphi.Core.Model;

namespace Axphi.Core.Editing;

/// <summary>新建判定线。</summary>
public sealed class AddLineCommand(Chart chart, JudgeLine line, LineGroup? group = null, int? indexInGroup = null) : IUndoableCommand
{
    private LineTrack? _track;

    public string Description => "新建判定线";
    public JudgeLine Line { get; } = line;

    public void Execute()
    {
        chart.AddLine(Line, group, indexInGroup, track: _track);
        _track = chart.Layout.FindTrack(Line.Id);
    }

    public void Undo() => chart.RemoveLine(Line.Id);
}

/// <summary>删除判定线。撤销时恢复它在列表和布局中的位置, 以及子线的父级。</summary>
public sealed class RemoveLineCommand(Chart chart, JudgeLine line) : IUndoableCommand
{
    private int _lineIndex;
    private LineTrack? _track;
    private LineGroup? _group;
    private int _indexInGroup;
    private List<JudgeLine> _children = [];

    public string Description => "删除判定线";

    public void Execute()
    {
        _lineIndex = chart.Lines.ToList().IndexOf(line);
        _track = chart.Layout.FindTrack(line.Id);
        _group = _track?.Parent;
        _indexInGroup = _track is null ? 0 : _group!.IndexOf(_track);
        _children = chart.Lines.Where(l => l.ParentId == line.Id).ToList();
        chart.RemoveLine(line.Id);
    }

    public void Undo()
    {
        chart.AddLine(line, _group, _indexInGroup, _lineIndex, _track);
        foreach (var c in _children) c.ParentId = line.Id;
    }
}

/// <summary>
/// 在布局里移动轨道或线组。<paramref name="index"/> 是插入位置在移动前的下标 (即拖放指示线的位置),
/// 同一组内向后移动时会自动扣掉自身。
/// </summary>
public sealed class MoveTrackNodeCommand(TrackNode node, LineGroup target, int index) : IUndoableCommand
{
    private LineGroup? _oldParent;
    private int _oldIndex;

    public string Description => "移动图层";

    public void Execute()
    {
        _oldParent = node.Parent;
        _oldIndex = _oldParent?.IndexOf(node) ?? 0;
        int i = index;
        if (ReferenceEquals(_oldParent, target) && _oldIndex < i) i--;
        target.Insert(Math.Clamp(i, 0, target.Children.Count - (ReferenceEquals(_oldParent, target) ? 1 : 0)), node);
    }

    public void Undo()
    {
        if (_oldParent is null) node.Parent?.Remove(node);
        else _oldParent.Insert(_oldIndex, node);
    }
}

/// <summary>新建线组 (或把已有的空线组放回布局)。</summary>
public sealed class AddGroupCommand(LineGroup parent, LineGroup group, int index) : IUndoableCommand
{
    public string Description => "新建线组";
    public LineGroup Group { get; } = group;

    public void Execute() => parent.Insert(Math.Clamp(index, 0, parent.Children.Count), Group);

    public void Undo() => parent.Remove(Group);
}

/// <summary>删除一个空线组。需要先把里面的东西移走或删掉 (由上层组合成事务)。</summary>
public sealed class RemoveEmptyGroupCommand(LineGroup group) : IUndoableCommand
{
    private LineGroup? _parent;
    private int _index;

    public string Description => "删除线组";

    public void Execute()
    {
        if (group.Children.Count > 0) throw new InvalidOperationException("线组不为空。");
        _parent = group.Parent;
        _index = _parent?.IndexOf(group) ?? 0;
        _parent?.Remove(group);
    }

    public void Undo() => _parent?.Insert(_index, group);
}
