using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Timing;

namespace Axphi.Core.Model;

public sealed class LineProperties
{
    public AnimatedProperty<Vec2> Anchor { get; } = new(Vec2.Zero) { Role = PropertyRole.Anchor };
    public AnimatedProperty<Vec2> Position { get; } = new(Vec2.Zero) { Role = PropertyRole.LinePosition };
    /// <summary>缩放。合法模式下只能是 ±1 (翻转, 求值时按正负号取 ±1); 任意缩放属于非法属性。</summary>
    public AnimatedProperty<Vec2> Scale { get; } = new(Vec2.One) { Role = PropertyRole.LineScale };
    public AnimatedProperty<double> Rotation { get; } = new(0) { Role = PropertyRole.Rotation };
    public AnimatedProperty<double> Opacity { get; } = new(1) { Role = PropertyRole.Opacity };

    /// <summary>流速。可为负, 不单独设"下落方向"。</summary>
    public AnimatedProperty<double> Speed { get; } = new(1) { Role = PropertyRole.LineSpeed };
}

/// <summary>判定线 = 一个图层。Note 是它的子对象, 渲染时继承它的变换。</summary>
public sealed class JudgeLine
{
    private readonly List<Note> _notes = [];

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name { get; set; } = string.Empty;

    /// <summary>父判定线 (变换继承)。与"线组"无关, 线组只是界面上的整理方式。</summary>
    public string? ParentId { get; set; }

    /// <summary>图层开始时间; null 表示从头开始。</summary>
    public TimeRef? Start { get; set; }

    /// <summary>图层结束时间; null 表示持续到结尾。</summary>
    public TimeRef? End { get; set; }

    /// <summary>流速模式。新建的线默认积分 (与官谱一致); 工程文件里一定写出这个字段, 省略时 (不该出现) 按实时读, 见 LineDto。</summary>
    public SpeedMode SpeedMode { get; set; } = SpeedMode.Integral;

    /// <summary>实时模式下 Hold 的长度是否随流速变化 (积分模式下不起作用)。</summary>
    public HoldTailMode HoldTail { get; set; } = HoldTailMode.Fixed;

    /// <summary>Hold 的长度跟着当前流速伸缩 (实时模式且 Hold 尾部 = 变化)。</summary>
    public bool HasVaryingHoldTails => SpeedMode == SpeedMode.Realtime && HoldTail == HoldTailMode.Varying;

    public LineProperties Properties { get; } = new();

    public IReadOnlyList<Note> Notes => _notes;

    /// <summary>note 列表的变化计数 (加入、插入、删除 note 时递增; 改 note 自身的内容不变), 供缓存判断。</summary>
    public long NotesRevision { get; private set; }

    public void AddNote(Note note)
    {
        _notes.Add(note);
        NotesRevision++;
    }

    public void InsertNote(int index, Note note)
    {
        _notes.Insert(index, note);
        NotesRevision++;
    }

    public bool RemoveNote(Note note)
    {
        if (!_notes.Remove(note)) return false;
        NotesRevision++;
        return true;
    }

    public int IndexOfNote(Note note) => _notes.IndexOf(note);

    public Note? FindNote(string id) => _notes.Find(n => n.Id == id);

    public bool IsActiveAt(double ms, ITimeResolver time) =>
        (Start is not { } s || ms >= time.ToMs(s)) && (End is not { } e || ms < time.ToMs(e));
}
