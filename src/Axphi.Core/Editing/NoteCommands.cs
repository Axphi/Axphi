using Axphi.Core.History;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Core.Editing;

/// <summary>把一批 note 加到各自的判定线上 (末尾)。撤销时移除。</summary>
public sealed class AddNotesCommand(IReadOnlyList<(JudgeLine Line, Note Note)> notes, string description = "添加 note") : IUndoableCommand
{
    public string Description { get; } = description;

    public void Execute()
    {
        foreach (var (line, note) in notes) line.AddNote(note);
    }

    public void Undo()
    {
        for (int i = notes.Count - 1; i >= 0; i--) notes[i].Line.RemoveNote(notes[i].Note);
    }
}

/// <summary>删除一批 note。撤销时按原位置插回。</summary>
public sealed class RemoveNotesCommand(IReadOnlyList<(JudgeLine Line, Note Note)> notes) : IUndoableCommand
{
    private readonly List<(JudgeLine Line, Note Note, int Index)> _removed = [];

    public string Description => "删除 note";

    public void Execute()
    {
        _removed.Clear();
        foreach (var (line, note) in notes)
        {
            int index = line.IndexOfNote(note);
            if (index < 0) continue;
            line.RemoveNote(note);
            _removed.Add((line, note, index));
        }
    }

    public void Undo()
    {
        // 倒序插回, 下标才对得上
        for (int i = _removed.Count - 1; i >= 0; i--)
        {
            var (line, note, index) = _removed[i];
            line.InsertNote(Math.Min(index, line.Notes.Count), note);
        }
    }
}

/// <summary>
/// 修改一批 note 的打击时间和 Hold 结束时间。在事务里连续执行 (拖动) 时合并为一步。
/// </summary>
public sealed class SetNoteTimesCommand : IUndoableCommand
{
    private readonly Dictionary<Note, (TimeRef Hit, TimeRef? End)> _old = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Note, (TimeRef Hit, TimeRef? End)> _new = new(ReferenceEqualityComparer.Instance);

    public SetNoteTimesCommand(IEnumerable<(Note Note, TimeRef Hit, TimeRef? End)> changes, string description = "移动 note")
    {
        Description = description;
        foreach (var (note, hit, end) in changes)
        {
            _old[note] = (note.HitTime, note.HoldEnd);
            _new[note] = (hit, end);
        }
    }

    public string Description { get; }

    public void Execute()
    {
        foreach (var (note, (hit, end)) in _new)
        {
            note.HitTime = hit;
            note.HoldEnd = end;
        }
    }

    public void Undo()
    {
        foreach (var (note, (hit, end)) in _old)
        {
            note.HitTime = hit;
            note.HoldEnd = end;
        }
    }

    public bool TryMerge(IUndoableCommand next)
    {
        if (next is not SetNoteTimesCommand s || s.Description != Description) return false;
        foreach (var (note, old) in s._old) _old.TryAdd(note, old);
        foreach (var (note, value) in s._new) _new[note] = value;
        return true;
    }
}
