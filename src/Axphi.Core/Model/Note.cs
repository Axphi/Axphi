using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Timing;

namespace Axphi.Core.Model;

/// <summary>
/// Note 的可动画属性。
/// <para>位置是相对"自然下落位置"的偏移。速度与判定线速度相乘得到最终流速; 速度为负表示从线的另一侧过来 (对应官谱 notesBelow), 为 0 表示停在落点上、完全由偏移驱动。</para>
/// <para>种类可以变化 (动画), 判定以打击时刻的种类为准。</para>
/// </summary>
public sealed class NoteProperties
{
    public AnimatedProperty<NoteKind> Kind { get; } = new(NoteKind.Tap);
    public AnimatedProperty<Vec2> Anchor { get; } = new(Vec2.Zero) { Role = PropertyRole.Anchor };
    public AnimatedProperty<Vec2> Position { get; } = new(Vec2.Zero) { Role = PropertyRole.NotePosition };
    public AnimatedProperty<Vec2> Scale { get; } = new(Vec2.One) { Role = PropertyRole.NoteScale };       // 非法
    public AnimatedProperty<double> Rotation { get; } = new(0) { Role = PropertyRole.Rotation };
    public AnimatedProperty<double> Opacity { get; } = new(1) { Role = PropertyRole.Opacity };          // 非法
    public AnimatedProperty<double> Speed { get; } = new(1);

    /// <summary>假 note 不可被打击。合法模式下导出官谱时由优化器用真 note 冒充。</summary>
    public AnimatedProperty<bool> IsFake { get; } = new(false);
}

public sealed class Note
{
    public Note() { }

    public Note(NoteKind kind, TimeRef hitTime)
    {
        Properties.Kind.InitialValue = kind;
        HitTime = hitTime;
    }

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name { get; set; } = string.Empty;

    /// <summary>打击 (判定) 时间。</summary>
    public TimeRef HitTime { get; set; }

    /// <summary>
    /// Hold 的结束时间。存结束时间而不是时长: 跨 BPM 变化或跨尺子时"时长"在尺子语义下说不清。
    /// 非 Hold 时忽略。
    /// </summary>
    public TimeRef? HoldEnd { get; set; }

    public NoteAnchorMode AnchorMode { get; set; } = NoteAnchorMode.Self;

    public NoteProperties Properties { get; } = new();

    /// <summary>判定用的种类 (打击时刻的种类)。</summary>
    public NoteKind JudgedKind(ITimeResolver time) => Properties.Kind.Evaluate(time.ToMs(HitTime), time);
}
