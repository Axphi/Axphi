namespace Axphi.Core.Model;

/// <summary>
/// 时间轴轨道头里的一项: 一条判定线, 或一个"线组"。
/// 线组只用于整理 (像资源管理器的文件夹), 不影响变换, 与父子关系无关。
/// </summary>
public abstract class TrackNode
{
    public LineGroup? Parent { get; internal set; }
}

public sealed class LineTrack(string lineId) : TrackNode
{
    public string LineId { get; } = lineId;
}

public sealed class LineGroup : TrackNode
{
    private readonly List<TrackNode> _children = [];

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public bool IsExpanded { get; set; } = true;

    public IReadOnlyList<TrackNode> Children => _children;

    public void Add(TrackNode node) => Insert(_children.Count, node);

    public void Insert(int index, TrackNode node)
    {
        if (node is LineGroup g && (ReferenceEquals(g, this) || IsDescendantOf(g)))
            throw new InvalidOperationException("不能把线组移进它自己或它的子线组里。");
        node.Parent?.Remove(node);
        _children.Insert(index, node);
        node.Parent = this;
    }

    public bool Remove(TrackNode node)
    {
        if (!_children.Remove(node)) return false;
        node.Parent = null;
        return true;
    }

    public int IndexOf(TrackNode node) => _children.IndexOf(node);

    /// <summary>本组是否位于 <paramref name="ancestor"/> 之下。</summary>
    public bool IsDescendantOf(LineGroup ancestor)
    {
        for (var p = Parent; p is not null; p = p.Parent)
            if (ReferenceEquals(p, ancestor)) return true;
        return false;
    }

    /// <summary>深度优先遍历所有节点 (不含自身)。</summary>
    public IEnumerable<TrackNode> Descendants()
    {
        foreach (var c in _children)
        {
            yield return c;
            if (c is LineGroup g)
                foreach (var d in g.Descendants()) yield return d;
        }
    }

    public LineTrack? FindTrack(string lineId) =>
        Descendants().OfType<LineTrack>().FirstOrDefault(t => t.LineId == lineId);
}
