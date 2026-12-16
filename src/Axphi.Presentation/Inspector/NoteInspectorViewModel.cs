using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Editing;
using Axphi.Presentation.Timeline;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Axphi.Presentation.Inspector;

/// <summary>
/// 属性面板里的 note 属性 (与 UI 框架无关)。跟随 <see cref="NoteSelection"/>, 显示游标处的值。
/// <list type="bullet">
/// <item>选中一个 note: 直接显示和修改它的值。可动画属性的修改同时间线 (AE 自动关键帧):
/// 没有关键帧时改初始值, 否则改 (或新建) 游标处的关键帧。</item>
/// <item>选中多个 note: 数值是"增量"模式, 显示 0, 输入或拖动的量加到每个 note 各自的值上; 种类、开关不一致时显示"混合"。
/// 每次修改 (包括一次拖动) 是一步撤销。</item>
/// </list>
/// </summary>
public sealed class NoteInspectorViewModel : ObservableObject
{
    private readonly NoteSelection _selection;
    private List<Note> _notes = [];

    public NoteInspectorViewModel(DocumentSession session, TimelineViewModel timeline, NoteSelection selection)
    {
        Session = session;
        Timeline = timeline;
        _selection = selection;

        PropertyDescriptor<Note> D(string id) => PropertyCatalog.Note.First(p => p.Id == id);
        Kind = new KindProperty(this, D("kind"));
        IsFake = new BoolProperty(this, D("fake"));
        Anchor = new NumberProperty(this, D("anchor"), 0.02);
        Position = new NumberProperty(this, D("position"), 0.02);
        Scale = new NumberProperty(this, D("scale"), 1);              // 显示为百分比, 每像素 1%
        Rotation = new NumberProperty(this, D("rotation"), 1);
        Opacity = new NumberProperty(this, D("opacity"), 1, 0, 1);    // 显示为百分比, 每像素 1%, 限制在 0~100%
        Speed = new NumberProperty(this, D("speed"), 0.02);
        Properties = [Kind, IsFake, Anchor, Position, Scale, Rotation, Opacity, Speed];
        HitTime = new TimeField(this, isEnd: false);
        HoldEnd = new TimeField(this, isEnd: true);

        selection.Changed += (_, _) => Refresh();
        session.ModelChanged += (_, _) => Refresh();
        timeline.Playhead.PropertyChanged += (_, _) => { if (_notes.Count > 0) Refresh(); };
        // 坐标写法改了: 数值框立刻按新写法显示
        timeline.Preferences.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Services.UserPreferences.Coordinates)) Refresh();
        };
        Refresh();
    }

    internal DocumentSession Session { get; }
    internal TimelineViewModel Timeline { get; }
    internal RulerGraph Rulers => Session.Chart.Rulers;
    internal double PlayheadMs => Timeline.Playhead.Ms;

    /// <summary>选中的 note, 按判定线和 note 的顺序。</summary>
    public IReadOnlyList<Note> Notes => _notes;

    public bool HasSelection => _notes.Count > 0;

    public bool IsDeltaMode => _notes.Count > 1;

    public bool IsIllegalMode => Session.Chart.IsIllegalMode;

    public string Title => _notes.Count switch
    {
        0 => "未选中 note",
        1 => _selection.Locate(_notes[0]) is { } at
            ? $"Note · {(string.IsNullOrEmpty(at.Line.Name) ? "判定线" : at.Line.Name)} #{at.NoteIndex + 1}"
            : "Note",
        _ => $"{_notes.Count} 个 note",
    };

    /// <summary>多选时的提示。</summary>
    public string? Hint => IsDeltaMode ? "数值为增量: 输入或拖动的量加到每个 note 上" : null;

    public KindProperty Kind { get; }
    public BoolProperty IsFake { get; }
    public NumberProperty Anchor { get; }
    public NumberProperty Position { get; }
    public NumberProperty Scale { get; }
    public NumberProperty Rotation { get; }
    public NumberProperty Opacity { get; }
    public NumberProperty Speed { get; }

    public IReadOnlyList<InspectorProperty> Properties { get; }

    public TimeField HitTime { get; }
    public TimeField HoldEnd { get; }

    /// <summary>有 Hold 时显示结束时间。</summary>
    public bool ShowHoldEnd => _notes.Any(n => n.HoldEnd is not null);

    // ---------------- 锚点模式 (不可动画) ----------------

    public static IReadOnlyList<ChoiceOption<NoteAnchorMode>> AnchorModes { get; } =
    [
        new(NoteAnchorMode.Self, "自身"),
        new(NoteAnchorMode.LandingPoint, "落点"),
        new(NoteAnchorMode.LineCenter, "判定线中心"),
    ];

    /// <summary>锚点模式; 各 note 不同时为 null (显示"混合")。</summary>
    public ChoiceOption<NoteAnchorMode>? AnchorMode
    {
        get => Common(n => n.AnchorMode) is { } m ? AnchorModes.First(o => o.Value == m) : null;
        set
        {
            if (value is null || _notes.Count == 0) return;
            var notes = _notes.Where(n => n.AnchorMode != value.Value).ToList();
            if (notes.Count == 0) return;
            const string desc = "修改锚点模式";
            using var tx = Session.BeginTransaction(desc);
            foreach (var n in notes)
                Session.Execute(new SetValueCommand<NoteAnchorMode>(desc, n, nameof(Note.AnchorMode), v => n.AnchorMode = v, n.AnchorMode, value.Value));
            tx.Commit();
        }
    }

    public bool IsAnchorModeMixed => _notes.Count > 1 && AnchorMode is null;

    // ---------------- 刷新 ----------------

    /// <summary>选择、谱面或游标变化后重新读取。</summary>
    public void Refresh()
    {
        _notes = _selection.Items
            .Select(n => (Note: n, At: _selection.Locate(n)))
            .Where(x => x.At is not null)
            .OrderBy(x => x.At!.Value.LineIndex).ThenBy(x => x.At!.Value.NoteIndex)
            .Select(x => x.Note)
            .ToList();
        foreach (var p in Properties) p.Refresh();
        HitTime.Refresh();
        HoldEnd.Refresh();
        OnPropertyChanged(string.Empty);
    }

    // ---------------- 修改 ----------------

    /// <summary>所有选中 note 的某个值相同时返回它, 否则 (或没有选中) 返回 null。</summary>
    internal T? Common<T>(Func<Note, T> get) where T : struct
    {
        if (_notes.Count == 0) return null;
        var first = get(_notes[0]);
        for (int i = 1; i < _notes.Count; i++)
            if (!EqualityComparer<T>.Default.Equals(get(_notes[i]), first)) return null;
        return first;
    }

    /// <summary>把每个选中 note 的某属性在游标处设为同一个值 (一步撤销)。</summary>
    internal void SetAll(InspectorProperty property, object value)
    {
        if (_notes.Count == 0) return;
        var notes = _notes.ToList();
        using var tx = Session.BeginTransaction("修改" + property.Name);
        foreach (var n in notes) Timeline.SetValueAtPlayhead(property.Get(n), property.Name, value);
        tx.Commit();
    }

    /// <summary>设置种类。改成 Hold 而还没有结束时间的 note 补一个 (打击时间后 1 拍)。</summary>
    internal void SetKind(NoteKind kind)
    {
        if (_notes.Count == 0) return;
        var notes = _notes.ToList();
        using var tx = Session.BeginTransaction("修改" + Kind.Name);
        foreach (var n in notes) Timeline.SetValueAtPlayhead(n.Properties.Kind, Kind.Name, kind);
        if (kind == NoteKind.Hold)
        {
            var ends = notes.Where(n => n.HoldEnd is null)
                .Select(n => (n, n.HitTime, (TimeRef?)TimeRef.Beat(Snapper.Normalize(Rulers.ToBeat(n.HitTime) + 1))))
                .ToList();
            if (ends.Count > 0) Session.Execute(new SetNoteTimesCommand(ends, "修改" + Kind.Name));
        }
        tx.Commit();
    }

    /// <summary>
    /// 游标处的关键帧开关: 所有选中的 note 都有关键帧时全部删除, 否则给没有的补上 (取当前值)。一步撤销。
    /// </summary>
    internal void ToggleKeyframe(InspectorProperty property)
    {
        if (_notes.Count == 0) return;
        double ms = PlayheadMs;
        var existing = _notes.Select(n => (Prop: property.Get(n), Key: Timeline.KeyframeAt(property.Get(n), ms))).ToList();
        if (existing.All(e => e.Key is not null))
        {
            Session.Execute(new KeyframesCommand("删除关键帧", existing.Select(e => new KeyframeChange(e.Prop, e.Key, null))));
            return;
        }
        var time = Timeline.PlayheadTimeRef();
        var added = existing.Where(e => e.Key is null)
            .Select(e => new KeyframeChange(e.Prop, null,
                PropertyRules.CreateKeyframe(e.Prop, IsIllegalMode, time, e.Prop.EvaluateBoxed(ms, Rulers), Easing.Linear)))
            .ToList();
        Session.Execute(new KeyframesCommand("添加关键帧", added));
    }
}
