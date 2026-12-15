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

/// <summary>音频层。</summary>
public sealed class AudioRow(bool expanded) : TimelineRow
{
    public override bool CanExpand => true;
    public override bool IsExpanded => expanded;
    public override string Name => "音频";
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

/// <summary>一个可动画属性: 判定线的属性, 或谱面级的属性 (BPM, <see cref="Owner"/> 为 null)。</summary>
public sealed class PropertyRow : TimelineRow
{
    public PropertyRow(JudgeLine owner, PropertyDescriptor<JudgeLine> descriptor)
        : this(descriptor.Id, descriptor.DisplayName, descriptor.Get(owner), owner)
    {
    }

    public PropertyRow(string id, string name, IAnimatedProperty property, JudgeLine? owner = null)
    {
        Id = id;
        Name = name;
        Property = property;
        Owner = owner;
    }

    /// <summary>所属判定线; 谱面级属性 (BPM) 为 null。</summary>
    public JudgeLine? Owner { get; }

    /// <summary>属性 Id (例如 "rotation", "bpm")。</summary>
    public string Id { get; }

    public IAnimatedProperty Property { get; }

    public override string Name { get; }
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
