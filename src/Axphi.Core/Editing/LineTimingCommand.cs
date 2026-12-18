using Axphi.Core.History;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Core.Editing;

/// <summary>
/// 在时间上整体移动判定线 (时间线上拖动图层条): 图层起止时间 + 关键帧 + note 时间, 作为一条撤销记录。
/// <para>关键帧部分是带合并键的 <see cref="KeyframesCommand"/>, note 部分是 <see cref="SetNoteTimesCommand"/>;
/// 在事务里连续执行 (拖动) 时整体合并成"最初 → 最新"。</para>
/// </summary>
public sealed class LineTimingCommand : IUndoableCommand, IKeyframeChangeSource
{
    private readonly Dictionary<JudgeLine, (TimeRef? Start, TimeRef? End)> _oldSpans = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<JudgeLine, (TimeRef? Start, TimeRef? End)> _newSpans = new(ReferenceEqualityComparer.Instance);
    private KeyframesCommand? _keyframes;
    private SetNoteTimesCommand? _notes;

    /// <param name="spans">各判定线的新起止时间。</param>
    /// <param name="keyframes">关键帧的变化 (可为 null); 合并键应保持一致才能在拖动中合并。</param>
    /// <param name="notes">note 时间的变化 (可为 null), 描述应与本命令一致。</param>
    public LineTimingCommand(string description, IEnumerable<(JudgeLine Line, TimeRef? Start, TimeRef? End)> spans,
        KeyframesCommand? keyframes, SetNoteTimesCommand? notes)
    {
        Description = description;
        foreach (var (line, start, end) in spans)
        {
            _oldSpans[line] = (line.Start, line.End);
            _newSpans[line] = (start, end);
        }
        _keyframes = keyframes;
        _notes = notes;
    }

    public string Description { get; }

    /// <summary>关键帧部分的变化 (没有关键帧部分时为空)。</summary>
    public IEnumerable<KeyframeChange> KeyframeChanges => _keyframes?.Changes ?? [];

    public void Execute()
    {
        foreach (var (line, (s, e)) in _newSpans)
        {
            line.Start = s;
            line.End = e;
        }
        _keyframes?.Execute();
        _notes?.Execute();
    }

    public void Undo()
    {
        _notes?.Undo();
        _keyframes?.Undo();
        foreach (var (line, (s, e)) in _oldSpans)
        {
            line.Start = s;
            line.End = e;
        }
    }

    public bool TryMerge(IUndoableCommand next)
    {
        if (next is not LineTimingCommand t || t.Description != Description) return false;

        // 关键帧部分先试 (失败时它不会修改自己), 其余部分总能合并
        if (_keyframes is not null && t._keyframes is not null && !_keyframes.TryMerge(t._keyframes)) return false;
        _keyframes ??= t._keyframes;

        if (_notes is not null && t._notes is not null) _notes.TryMerge(t._notes);
        else _notes ??= t._notes;

        foreach (var (line, old) in t._oldSpans) _oldSpans.TryAdd(line, old);
        foreach (var (line, value) in t._newSpans) _newSpans[line] = value;
        return true;
    }
}
