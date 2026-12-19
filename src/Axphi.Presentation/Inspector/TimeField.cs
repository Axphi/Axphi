using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Timeline;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Axphi.Presentation.Inspector;

/// <summary>
/// note 的打击时间或 Hold 结束时间, 以拍显示和输入 ("12+1/4")。
/// 单选时输入新时间 (也接受 "T0:1500" 这类时间引用); 多选时输入的是增加的拍数。
/// 拖动按时间线的节拍细分取整。改打击时间时 Hold 结束时间跟着平移 (长度不变)。
/// </summary>
public sealed class TimeField : ObservableObject, IScrubValue
{
    private readonly NoteInspectorViewModel _owner;
    private readonly bool _isEnd;
    private List<(Note Note, TimeRef Hit, TimeRef? End)>? _scrub;
    private Transaction? _tx;
    private double _scrubDelta;

    internal TimeField(NoteInspectorViewModel owner, bool isEnd)
    {
        _owner = owner;
        _isEnd = isEnd;
    }

    private string Description => _isEnd ? "修改 Hold 结束时间" : "修改打击时间";

    /// <summary>参与编辑的 note: 改结束时间时只有 Hold。</summary>
    private IEnumerable<Note> Targets => _isEnd ? _owner.Notes.Where(n => n.HoldEnd is not null) : _owner.Notes;

    public string DisplayText
    {
        get
        {
            if (_owner.Notes.Count == 0) return "-";
            if (_owner.IsDeltaMode)
                return _scrub is null ? "0" : FormatDelta(_scrubDelta);
            var t = TimeOf(_owner.Notes[0]);
            return t is { } time ? TimeFormat.Beat(_owner.Rulers.ToBeat(time)) : "-";
        }
    }

    /// <summary>单选时的毫秒时间 (提示用)。</summary>
    public string ClockText =>
        _owner.Notes.Count == 1 && TimeOf(_owner.Notes[0]) is { } t ? TimeFormat.Clock(_owner.Rulers.ToMs(t)) : string.Empty;

    public string EditText => _owner.IsDeltaMode ? "0" : DisplayText;

    /// <summary>每像素 1/50 拍 (之后按细分取整)。</summary>
    public double ScrubStep => 0.02;

    private TimeRef? TimeOf(Note n) => _isEnd ? n.HoldEnd : n.HitTime;

    public void BeginScrub()
    {
        if (_scrub is not null || !Targets.Any()) return;
        _scrub = Targets.Select(n => (n, n.HitTime, n.HoldEnd)).ToList();
        _scrubDelta = 0;
        _tx = _owner.Session.BeginInteractiveEdit(Description);
    }

    public void ScrubTo(double delta)
    {
        if (_scrub is null) return;
        int div = Math.Max(1, _owner.Grid.Snapper.BeatDivision);
        _scrubDelta = TimePlacement.Normalize(Math.Round(delta * div) / div);
        ApplyDelta(_scrub, _scrubDelta);
        OnPropertyChanged(nameof(DisplayText));
    }

    public void EndScrub()
    {
        _tx?.Commit();
        EndScrubCore();
    }

    public void CancelScrub()
    {
        _tx?.Rollback();
        EndScrubCore();
    }

    private void EndScrubCore()
    {
        _tx = null;
        _scrub = null;
        _scrubDelta = 0;
        OnPropertyChanged(string.Empty);
    }

    public bool TryCommitText(string text)
    {
        if (!Targets.Any()) return false;
        if (_owner.IsDeltaMode)
        {
            if (!TimeFormat.TryParseBeat(text, out double delta)) return false;
            if (delta != 0) ApplyDelta(Targets.Select(n => (n, n.HitTime, n.HoldEnd)).ToList(), delta);
            return true;
        }

        TimeRef target;
        if (TimeFormat.TryParseBeat(text, out double beat)) target = TimeRef.Beat(TimePlacement.Normalize(beat));
        else if (TimeRef.TryParse(text.Trim(), out var r) && _owner.Rulers.Contains(r.Ruler)) target = r;
        else return false;

        var note = _owner.Notes[0];
        var rulers = _owner.Rulers;
        if (!_owner.Timeline.CanPlaceAnimation(target)) return false;
        if (_isEnd)
        {
            if (rulers.ToMs(target) <= rulers.ToMs(note.HitTime)) return false;
            if (note.HoldEnd == target) return true;
            _owner.Session.Execute(new SetNoteTimesCommand([(note, note.HitTime, target)], Description));
        }
        else
        {
            if (note.HitTime == target) return true;
            var end = note.HoldEnd is { } e ? TimePlacement.Shift(e, note.HitTime, target, rulers) : (TimeRef?)null;
            if (!_owner.Timeline.CanPlaceAnimation(target, end)) return false;
            _owner.Session.Execute(new SetNoteTimesCommand([(note, target, end)], Description));
        }
        return true;
    }

    /// <summary>每个 note 从起始时间平移 <paramref name="delta"/> 拍。结束时间不能早于打击时间, 这样的 note 不改。</summary>
    private void ApplyDelta(IReadOnlyList<(Note Note, TimeRef Hit, TimeRef? End)> start, double delta)
    {
        var rulers = _owner.Rulers;
        var changes = new List<(Note, TimeRef, TimeRef?)>();
        foreach (var (note, hit, end) in start)
        {
            if (_isEnd)
            {
                if (end is not { } e) continue;
                var ne = ShiftBeats(e, delta, rulers);
                if (rulers.ToMs(ne) <= rulers.ToMs(hit)) ne = e;
                changes.Add((note, hit, ne));
            }
            else
            {
                var nh = ShiftBeats(hit, delta, rulers);
                changes.Add((note, nh, end is { } e ? TimePlacement.Shift(e, hit, nh, rulers) : null));
            }
        }
        if (changes.Any(c => !_owner.Timeline.CanPlaceAnimation(c.Item2, c.Item3))) return;
        if (changes.Any(c => c.Item1.HitTime != c.Item2 || c.Item1.HoldEnd != c.Item3))
            _owner.Session.Execute(new SetNoteTimesCommand(changes, Description));
    }

    /// <summary>"+1/4", "+2+1/2", "-3/4"; 负数带整数部分时用小数 ("-1.5"), 免得读成 -1 + 1/2。</summary>
    private static string FormatDelta(double delta)
    {
        string s = TimeFormat.Beat(Math.Abs(delta));
        if (s.StartsWith("0+", StringComparison.Ordinal)) s = s[2..];
        if (delta < 0 && s.Contains('+')) return TimeFormat.Number(delta);
        return (delta < 0 ? "-" : "+") + s;
    }

    private static TimeRef ShiftBeats(TimeRef t, double delta, RulerGraph rulers)
    {
        double b = rulers.ToBeat(t);
        return TimePlacement.Shift(t, TimeRef.Beat(b), TimeRef.Beat(b + delta), rulers);
    }

    internal void Refresh() => OnPropertyChanged(string.Empty);
}
