using Axphi.Core.Animation;
using Axphi.Core.Model;

namespace Axphi.Presentation.Timeline;

/// <summary>时间线上的一行 (已展开、可见的)。<see cref="Top"/> 是内容坐标 (未减去垂直滚动)。</summary>
public abstract class TimelineRow
{
    public int Depth { get; init; }
    public double Top { get; internal set; }
    public double Height { get; init; } = TimelineViewModel.RowHeight;
    public double Bottom => Top + Height;

    /// <summary>可以展开/折叠 (有小三角)。</summary>
    public virtual bool CanExpand => false;
    public virtual bool IsExpanded => false;
    public abstract string Name { get; }
}

/// <summary>
/// 音频层: 轨道头是锁定开关和偏移, 关键帧区域是音频条。展开后下面依次是 <see cref="AudioVolumeRow"/> (音量和波形)、
/// BPM (<see cref="PropertyRow"/>, Id 为 <see cref="TimelineViewModel.BpmRowId"/>) 和 <see cref="MeterRow"/> (拍号), 都缩进一级。
/// </summary>
public sealed class AudioRow(bool expanded) : TimelineRow
{
    public override bool CanExpand => true;
    public override bool IsExpanded => expanded;
    public override string Name => "音频";
}

/// <summary>音频展开后的第一行: 轨道头是音量 (可拖动、可点击输入), 关键帧区域是波形 (按音量缩放)。</summary>
public sealed class AudioVolumeRow : TimelineRow
{
    public override string Name => "音量";
}

/// <summary>
/// 拍号 (谱面级, 在音频展开后的 BPM 下面): 轨道头显示游标处的拍号 (点击输入) 和拍号点导航 (◀ ◆ ▶),
/// 关键帧区域在每个拍号点处标出拍号。右键菜单里有设置拍号、变成 N 连音等命令。
/// </summary>
public sealed class MeterRow : TimelineRow
{
    public override string Name => "拍号";
}

/// <summary>线组 (文件夹)。</summary>
public sealed class GroupRow(LineGroup group) : TimelineRow
{
    public LineGroup Group { get; } = group;
    public override bool CanExpand => true;
    public override bool IsExpanded => Group.IsExpanded;
    public override string Name => string.IsNullOrEmpty(Group.Name) ? "线组" : Group.Name;
}

/// <summary>判定线 (图层)。</summary>
public sealed class LineRow(JudgeLine line, LineTrack track, int labelIndex, bool expanded) : TimelineRow
{
    public JudgeLine Line { get; } = line;
    public LineTrack Track { get; } = track;

    /// <summary>标签颜色下标 (按判定线创建顺序)。</summary>
    public int LabelIndex { get; } = labelIndex;
    public override bool CanExpand => true;
    public override bool IsExpanded => expanded;
    public override string Name => string.IsNullOrEmpty(Line.Name) ? "判定线" : Line.Name;
}

/// <summary>
/// 判定线的 note 行 (同旧版): 关键帧区域列出这条线上的所有 note (打击时刻为菱形, Hold 画出持续区间), 可以点选、拖动改时间、拖 Hold 尾巴改长度。
/// 判定线展开或线上有选中的 note 时显示; 恰好选中一个 note 时 (<see cref="Note"/>), 展开后下面是它的属性。
/// 行高每条线单独设置 (拖动下边缘, 见 <see cref="TimelineViewModel.NoteRowHeightOf"/>), 轨道头的内容在第一行。
/// </summary>
public sealed class NoteRow(JudgeLine line, Note? note, bool expanded) : TimelineRow
{
    public JudgeLine Line { get; } = line;

    /// <summary>恰好选中的那一个 note (在这条线上时); 否则 null。</summary>
    public Note? Note { get; } = note;
    public override bool CanExpand => Note is not null;
    public override bool IsExpanded => Note is not null && expanded;
    public override string Name => Note is null || string.IsNullOrEmpty(Note.Name) ? "Note" : Note.Name;
}

/// <summary>
/// 一个可动画属性: 判定线的属性, note 的属性 (<see cref="NoteOwner"/> 非空), 或谱面级的属性 (BPM, <see cref="Owner"/> 为 null, 在音频展开后显示)。
/// </summary>
public sealed class PropertyRow : TimelineRow
{
    public PropertyRow(JudgeLine owner, PropertyDescriptor<JudgeLine> descriptor)
        : this(descriptor.Id, descriptor.DisplayName, descriptor.Get(owner), owner)
    {
    }

    public PropertyRow(JudgeLine line, Note note, PropertyDescriptor<Note> descriptor)
        : this(descriptor.Id, descriptor.DisplayName, descriptor.Get(note), line)
    {
        NoteOwner = note;
    }

    public PropertyRow(string id, string name, IAnimatedProperty property, JudgeLine? owner = null)
    {
        Id = id;
        Name = name;
        Property = property;
        Owner = owner;
    }

    /// <summary>所属判定线 (note 属性为 note 所在的线); 谱面级属性 (BPM) 为 null。</summary>
    public JudgeLine? Owner { get; }

    /// <summary>note 属性所属的 note; 判定线属性和谱面级属性为 null。</summary>
    public Note? NoteOwner { get; }

    /// <summary>属性 Id (例如 "rotation", "bpm")。</summary>
    public string Id { get; }

    public IAnimatedProperty Property { get; }

    /// <summary>可以挂表达式时为属性本身 (判定线和 note 的属性); 谱面级属性 (BPM) 为 null。</summary>
    public IExpressionTarget? ExpressionTarget => Owner is null ? null : Property as IExpressionTarget;

    public override string Name { get; }
}

/// <summary>
/// 属性的表达式 (属性有表达式时显示在属性行下面, 同 AE): 轨道头是启用开关, 关键帧区域显示表达式文本, 点击编辑。
/// </summary>
public sealed class ExpressionRow(PropertyRow property, IExpressionTarget target, IReadOnlyList<string> lines) : TimelineRow
{
    /// <summary>表达式所属的属性行。</summary>
    public PropertyRow PropertyRow { get; } = property;
    public IAnimatedProperty Property => PropertyRow.Property;
    public IExpressionTarget Target { get; } = target;

    /// <summary>要显示的文本行 (建行时拆好; 太长时最后一行是省略提示)。</summary>
    public IReadOnlyList<string> Lines { get; } = lines;

    public override string Name => "表达式: " + PropertyRow.Name;
}

/// <summary>选中的关键帧 (按引用区分)。</summary>
public readonly record struct KeyframeRef(IAnimatedProperty Property, IKeyframe Keyframe)
{
    public bool Equals(KeyframeRef other) =>
        ReferenceEquals(Property, other.Property) && ReferenceEquals(Keyframe, other.Keyframe);

    public override int GetHashCode() =>
        HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Property),
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Keyframe));
}
