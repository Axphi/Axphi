using Axphi.Core.Model;
using Axphi.Presentation.Documents;

namespace Axphi.Presentation.Editing;

/// <summary>
/// 选中的 note (预览区和判定线编辑区共用)。按引用比较。谱面变化后自动去掉已经不在谱面里的 note。
/// </summary>
public sealed class NoteSelection
{
    private readonly DocumentSession _session;
    private readonly HashSet<Note> _notes = new(ReferenceEqualityComparer.Instance);
    private Dictionary<Note, (JudgeLine Line, int LineIndex, int NoteIndex)>? _index;

    public NoteSelection(DocumentSession session)
    {
        _session = session;
        session.ModelChanged += (_, _) =>
        {
            _index = null;
            if (_notes.Count == 0) return;
            int before = _notes.Count;
            _notes.RemoveWhere(n => Locate(n) is null);
            if (_notes.Count != before) RaiseChanged(additive: true);
        };
    }

    /// <summary>
    /// 选择变化。参数是 <see cref="NoteSelectionChangedEventArgs"/>: 是加选 (保留原来的选择, 如 Ctrl / Shift 单击、按住修饰键框选)
    /// 还是换成新的选择 (不按修饰键单击、框选、放置)。时间线据此决定是否取消选中关键帧。
    /// </summary>
    public event EventHandler? Changed;

    public int Count => _notes.Count;

    public IReadOnlyCollection<Note> Items => _notes;

    public bool Contains(Note note) => _notes.Contains(note);

    /// <summary>
    /// 换成这些 note。<paramref name="additive"/>: 这是在原来的选择上加选 (例如按住 Ctrl / Shift 框选, 新的选择包含原来的),
    /// 同时选中的关键帧不受影响; 否则是新的选择, 时间线会取消选中关键帧 (见 TimelineViewModel)。
    /// </summary>
    public void Set(IEnumerable<Note> notes, bool additive = false)
    {
        var next = new HashSet<Note>(notes, ReferenceEqualityComparer.Instance);
        if (next.SetEquals(_notes)) return;
        _notes.Clear();
        _notes.UnionWith(next);
        RaiseChanged(additive);
    }

    public void Add(IEnumerable<Note> notes)
    {
        bool changed = false;
        foreach (var n in notes) changed |= _notes.Add(n);
        if (changed) RaiseChanged(additive: true);
    }

    public void Toggle(Note note)
    {
        if (!_notes.Remove(note)) _notes.Add(note);
        RaiseChanged(additive: true);
    }

    public void Clear()
    {
        if (_notes.Count == 0) return;
        _notes.Clear();
        RaiseChanged(additive: false);
    }

    /// <summary>note 所在的判定线及下标 (谱面变化前缓存)。不在谱面里返回 null。</summary>
    public (JudgeLine Line, int LineIndex, int NoteIndex)? Locate(Note note)
    {
        if (_index is null)
        {
            _index = new(ReferenceEqualityComparer.Instance);
            var lines = _session.Chart.Lines;
            for (int i = 0; i < lines.Count; i++)
                for (int j = 0; j < lines[i].Notes.Count; j++)
                    _index[lines[i].Notes[j]] = (lines[i], i, j);
        }
        return _index.TryGetValue(note, out var r) ? r : null;
    }

    /// <summary>选中的 note 连同所在判定线。</summary>
    public List<(JudgeLine Line, Note Note)> WithLines() =>
        _notes.Select(n => (Located: Locate(n), Note: n))
              .Where(x => x.Located is not null)
              .Select(x => (x.Located!.Value.Line, x.Note))
              .ToList();

    private void RaiseChanged(bool additive) => Changed?.Invoke(this, additive ? NoteSelectionChangedEventArgs.Additive : NoteSelectionChangedEventArgs.Replaced);
}

/// <summary><see cref="NoteSelection.Changed"/> 的参数。</summary>
public sealed class NoteSelectionChangedEventArgs : EventArgs
{
    public static readonly NoteSelectionChangedEventArgs Additive = new(true), Replaced = new(false);

    private NoteSelectionChangedEventArgs(bool isAdditive) => IsAdditive = isAdditive;

    /// <summary>在原来的选择上加选 / 减选 (而不是换成新的选择)。</summary>
    public bool IsAdditive { get; }
}
