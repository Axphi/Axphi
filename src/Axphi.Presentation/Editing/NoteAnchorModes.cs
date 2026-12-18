using Axphi.Core.History;
using Axphi.Core.Model;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Inspector;

namespace Axphi.Presentation.Editing;

/// <summary>
/// note 的锚点模式 (不可动画): 可选的值和修改。属性面板的 Note 页和判定线编辑区左下角的锚点按钮共用。
/// </summary>
public static class NoteAnchorModes
{
    public static IReadOnlyList<ChoiceOption<NoteAnchorMode>> Options { get; } =
    [
        new(NoteAnchorMode.Self, "自身"),
        new(NoteAnchorMode.LandingPoint, "落点"),
        new(NoteAnchorMode.LineCenter, "判定线中心"),
    ];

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
