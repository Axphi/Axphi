using Axphi.Core.Animation;
using Axphi.Core.History;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Presentation.Timeline;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.Inspector;

/// <summary>属性面板里 note 的一个可动画属性: 关键帧开关 + 值 (由子类提供)。</summary>
public abstract partial class InspectorProperty : ObservableObject
{
    protected InspectorProperty(NoteInspectorViewModel owner, PropertyDescriptor<Note> descriptor)
    {
        Owner = owner;
        Descriptor = descriptor;
    }

    protected NoteInspectorViewModel Owner { get; }

    public PropertyDescriptor<Note> Descriptor { get; }

    public string Name => Descriptor.DisplayName;

    public IAnimatedProperty Get(Note note) => Descriptor.Get(note);

    /// <summary>非法属性只在非法模式下显示。</summary>
    public bool IsVisible => !Descriptor.IsIllegal || Owner.IsIllegalMode;

    /// <summary>选中的 note 里有没有设了关键帧的 (决定菱形是否点亮外框)。</summary>
    public bool IsAnimated { get; private set; }

    /// <summary>游标处的关键帧情况。</summary>
    public KeyframeState KeyframeState { get; private set; }

    /// <summary>游标处添加或删除关键帧 (同时间线轨道头的菱形)。</summary>
    [RelayCommand]
    private void ToggleKeyframe() => Owner.ToggleKeyframe(this);

    internal virtual void Refresh()
    {
        var notes = Owner.Notes;
        int with = 0;
        bool animated = false;
        foreach (var n in notes)
        {
            var p = Get(n);
            animated |= p.IsAnimated;
            if (p.IsAnimated && Owner.Timeline.KeyframeAt(p, Owner.PlayheadMs) is not null) with++;
        }
        IsAnimated = animated;
        KeyframeState = with == 0 ? KeyframeState.None : with == notes.Count ? KeyframeState.All : KeyframeState.Partial;
        OnPropertyChanged(string.Empty);
    }
}

/// <summary>
/// 数值属性 (double 一个分量, Vec2 两个分量)。显示、输入、拖动都按属性的显示方式 (<see cref="Display"/>: 不透明度、缩放为百分比,
/// 角度为 °, 锚点、位置、角度按设置里的坐标写法换算); <see cref="Step"/> 是每像素变化的显示单位数 (百分比的属性 1 = 1%;
/// 像素单位的坐标固定每像素 1 像素), <see cref="Min"/> / <see cref="Max"/> 是存储值的范围。
/// </summary>
public sealed class NumberProperty : InspectorProperty
{
    public NumberProperty(NoteInspectorViewModel owner, PropertyDescriptor<Note> descriptor, double step,
        double min = double.NegativeInfinity, double max = double.PositiveInfinity)
        : base(owner, descriptor)
    {
        Step = step;
        Min = min;
        Max = max;
        var sample = descriptor.Get(new Note());
        _sample = sample;
        Unit = ValueFormat.UnitOf(sample);
        // note 的属性都在判定线的局部坐标里 (位置、锚点是偏移), 与判定线有没有父线无关
        Kind = CoordinateDisplay.KindOf(sample.Role, parented: false);
        var type = sample.ValueType;
        Components = type == typeof(Vec2)
            ? [new NumberComponent(owner, this, 0, "X"), new NumberComponent(owner, this, 1, "Y")]
            : [new NumberComponent(owner, this, 0, "")];
    }

    private readonly IAnimatedProperty _sample;

    public double Step { get; }
    public ValueUnit Unit { get; }

    /// <summary>坐标类别 (锚点、位置为局部偏移, 角度)。</summary>
    public CoordinateKind Kind { get; }

    /// <summary>当前的显示方式 (单位 + 坐标写法)。</summary>
    public ValueDisplay Display => Owner.Timeline.Coordinates.DisplayOf(_sample, parented: false);

    /// <summary>拖动时每像素变化的显示值。</summary>
    public double ScrubStep => Owner.Timeline.Coordinates.ScrubStep(Kind, Step);
    public double Min { get; }
    public double Max { get; }

    public IReadOnlyList<NumberComponent> Components { get; }

    public NumberComponent X => Components[0];

    /// <summary>第二个分量 (只有 Vec2 才有, 否则同 <see cref="X"/>)。</summary>
    public NumberComponent Y => Components[^1];

    internal override void Refresh()
    {
        base.Refresh();
        foreach (var c in Components) c.Refresh();
    }

    internal static double GetComponent(object value, int component) => value switch
    {
        double d => d,
        Vec2 v => component == 0 ? v.X : v.Y,
        _ => 0,
    };

    internal static object WithComponent(object value, int component, double x) => value switch
    {
        double => x,
        Vec2 v => component == 0 ? v with { X = x } : v with { Y = x },
        _ => value,
    };
}

/// <summary>
/// 数值属性的一个分量。选中一个 note 时显示并修改它的值; 选中多个时是"增量"模式:
/// 显示 0, 输入或拖动的量加到每个 note 各自的值上 (同旧版)。
/// </summary>
public sealed class NumberComponent : ObservableObject, IScrubValue
{
    private const string ScrubMergeKey = "inspector-scrub";

    private readonly NoteInspectorViewModel _owner;
    private readonly NumberProperty _property;
    private readonly int _index;
    private List<(Note Note, object Start)>? _scrub;
    private Transaction? _tx;
    private double _scrubDelta;

    internal NumberComponent(NoteInspectorViewModel owner, NumberProperty property, int index, string label)
    {
        _owner = owner;
        _property = property;
        _index = index;
        Label = label;
    }

    /// <summary>分量名 ("X"、"Y"; 单分量为空)。</summary>
    public string Label { get; }

    public bool HasLabel => Label.Length > 0;

    /// <summary>单选时为 note 在游标处的值; 多选时为 0 (增量)。</summary>
    public double Value =>
        _owner.Notes.Count == 1
            ? NumberProperty.GetComponent(_property.Get(_owner.Notes[0]).EvaluateBoxed(_owner.PlayheadMs, _owner.Rulers), _index)
            : 0;

    public string DisplayText
    {
        get
        {
            if (_owner.Notes.Count == 0) return "-";
            if (_owner.IsDeltaMode)
                return _scrub is null ? "0" : (_scrubDelta >= 0 ? "+" : "") + TimeFormat.Number(Math.Round(_scrubDelta, 4));
            return ValueFormat.Number(Value, _property.Display, _index);
        }
    }

    /// <summary>单位符号 (百分比 %、角度 °), 视图画成暗色。</summary>
    public string DisplayUnit => _owner.Notes.Count == 0 ? "" : ValueFormat.Symbol(_property.Unit);

    public string EditText => _owner.IsDeltaMode ? "0" : ValueFormat.Number(Value, _property.Display, _index);

    /// <summary>每像素变化的显示单位数 (百分比的属性 1 = 1%, 像素单位的坐标 1 像素)。</summary>
    public double ScrubStep => _property.ScrubStep;

    public void BeginScrub()
    {
        if (_owner.Notes.Count == 0 || _scrub is not null) return;
        _tx = _owner.Session.BeginInteractiveEdit("修改" + _property.Name); // 先暂停播放, 再取起始值
        _scrub = _owner.Notes.Select(n => (n, _property.Get(n).EvaluateBoxed(_owner.PlayheadMs, _owner.Rulers))).ToList();
        _scrubDelta = 0;
    }

    public void ScrubTo(double delta)
    {
        if (_scrub is null) return;
        _scrubDelta = delta; // 显示单位
        // 按显示的数加减 (坐标写法换算后的数), 向右拖总是让显示的数变大; 显示的数取整到 4 位小数
        var display = _property.Display;
        foreach (var (note, start) in _scrub)
        {
            double shown = Math.Round(display.ToDisplay(NumberProperty.GetComponent(start, _index), _index) + delta, 4);
            Apply(note, start, display.FromDisplay(shown, _index), ScrubMergeKey);
        }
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

    /// <summary>
    /// 单选: 输入的是新值 (支持 "+=2"); 多选: 输入的是增量。都按显示的数 (百分比 "50" 或 "50%" = 0.5, 坐标按设置里的写法)。
    /// </summary>
    public bool TryCommitText(string text)
    {
        var notes = _owner.Notes;
        if (notes.Count == 0) return false;
        var display = _property.Display;
        if (_owner.IsDeltaMode)
        {
            if (!ValueFormat.TryDisplayNumber(text, 0, _property.Unit, out double delta)) return false;
            if (delta == 0) return true;
            using var tx = _owner.Session.BeginTransaction("修改" + _property.Name);
            foreach (var n in notes)
            {
                var start = _property.Get(n).EvaluateBoxed(_owner.PlayheadMs, _owner.Rulers);
                double shown = Math.Round(display.ToDisplay(NumberProperty.GetComponent(start, _index), _index) + delta, 9);
                Apply(n, start, display.FromDisplay(shown, _index), null);
            }
            tx.Commit();
            return true;
        }

        var note = notes[0];
        var current = _owner.Timeline.EditBaseValue(_property.Get(note)); // 关键帧表达式: 输入的是存的常量
        double cur = display.ToDisplay(NumberProperty.GetComponent(current, _index), _index);
        if (!ValueFormat.TryDisplayNumber(text, cur, _property.Unit, out double typed)) return false;
        double v = display.FromDisplay(typed, _index);
        if (!double.IsFinite(v)) return false;
        Apply(note, current, v, null);
        return true;
    }

    private void Apply(Note note, object start, double x, string? mergeKey)
    {
        x = Math.Clamp(x, _property.Min, _property.Max);
        var value = NumberProperty.WithComponent(start, _index, x);
        _owner.Timeline.SetValueAtPlayhead(_property.Get(note), _property.Name, value, mergeKey);
    }

    internal void Refresh() => OnPropertyChanged(string.Empty);
}

/// <summary>种类。多选且种类不同时显示"混合"; 选择后应用到所有选中的 note。</summary>
public sealed class KindProperty : InspectorProperty
{
    public KindProperty(NoteInspectorViewModel owner, PropertyDescriptor<Note> descriptor) : base(owner, descriptor)
    {
    }

    public static IReadOnlyList<ChoiceOption<NoteKind>> Options { get; } =
        Enum.GetValues<NoteKind>().Select(k => new ChoiceOption<NoteKind>(k, ValueFormat.KindName(k))).ToList();

    /// <summary>游标处的种类; 各 note 不同时为 null (显示"混合")。</summary>
    public ChoiceOption<NoteKind>? Selected
    {
        get => Owner.Common(n => n.Properties.Kind.Evaluate(Owner.PlayheadMs, Owner.Rulers)) is { } k ? Options.First(o => o.Value == k) : null;
        set
        {
            if (value is null) return;
            Owner.SetKind(value.Value);
        }
    }

    public bool IsMixed => Owner.Notes.Count > 1 && Selected is null;
}

/// <summary>开关 (假 note)。多选且不一致时为 null (三态)。</summary>
public sealed class BoolProperty : InspectorProperty
{
    public BoolProperty(NoteInspectorViewModel owner, PropertyDescriptor<Note> descriptor) : base(owner, descriptor)
    {
    }

    public bool? Value
    {
        get => Owner.Common(n => (bool)Get(n).EvaluateBoxed(Owner.PlayheadMs, Owner.Rulers));
        set
        {
            if (value is not { } v) return;
            Owner.SetAll(this, v);
        }
    }
}
