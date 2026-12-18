using Axphi.Core.History;
using Axphi.Core.Model;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Inspector;

namespace Axphi.Presentation.Editing;

/// <summary>
/// note 的锚点模式 (不可动画): 可选的值和修改。属性面板的 Note 页和时间线上 note 锚点行的模式开关共用。
/// </summary>
public static class NoteAnchorModes
{
    public static IReadOnlyList<ChoiceOption<NoteAnchorMode>> Options { get; } =
    [
        new(NoteAnchorMode.Self, "自身"),
        new(NoteAnchorMode.LandingPoint, "落点"),
        new(NoteAnchorMode.LineCenter, "判定线中心"),
    ];

    /// <summary>短名 (时间线开关上的文字): 自身 / 落点 / 线中心。</summary>
    public static string ShortName(NoteAnchorMode mode) => mode switch
    {
        NoteAnchorMode.LandingPoint => "落点",
        NoteAnchorMode.LineCenter => "线中心",
        _ => "自身",
    };

    /// <summary>单击切换的下一个: 自身 → 落点 → 线中心 → 自身。</summary>
    public static NoteAnchorMode Next(NoteAnchorMode mode) => mode switch
    {
        NoteAnchorMode.Self => NoteAnchorMode.LandingPoint,
        NoteAnchorMode.LandingPoint => NoteAnchorMode.LineCenter,
        _ => NoteAnchorMode.Self,
    };

    /// <summary>说明三种模式 (当前是哪一种) 的提示。</summary>
    public static string Tooltip(NoteAnchorMode mode) =>
        $"锚点模式: {ShortName(mode)} (单击切换: 自身 → 落点 → 线中心; 选中了多个 note 时一起改)\n"
        + "锚点是 note 缩放、旋转的原点, 锚点属性是相对它的偏移:\n"
        + "自身: note 自己的中心\n"
        + "落点: note 在判定线上的垂直落点 (跟着 note 的横向位置走)\n"
        + "线中心: 判定线中心";

    /// <summary>这些 note 的锚点模式都相同时返回它; 不同或没有 note 时返回 null。</summary>
    public static NoteAnchorMode? Common(IEnumerable<Note> notes)
    {
        NoteAnchorMode? common = null;
        foreach (var n in notes)
        {
            if (common is null) common = n.AnchorMode;
            else if (common != n.AnchorMode) return null;
        }
        return common;
    }

    /// <summary>把这些 note 的锚点模式改成 <paramref name="mode"/> (一步撤销; 已经是它的不动)。有改动时返回 true。</summary>
    public static bool Apply(DocumentSession session, IEnumerable<Note> notes, NoteAnchorMode mode)
    {
        var changed = notes.Where(n => n.AnchorMode != mode).ToList();
        if (changed.Count == 0) return false;
        const string desc = "修改锚点模式";
        using var tx = session.BeginTransaction(desc);
        foreach (var n in changed)
            session.Execute(new SetValueCommand<NoteAnchorMode>(desc, n, nameof(Note.AnchorMode), v => n.AnchorMode = v, n.AnchorMode, mode));
        tx.Commit();
        return true;
    }
}
