using Axphi.Core.Model;
using Axphi.Presentation.Editing;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.LineEditor;

/// <summary>
/// 编辑区左下角的锚点模式按钮 (自身 / 落点 / 判定线中心): 改选中的 note 的锚点模式 (同属性面板 Note 页, 一步撤销)。
/// 没有选中 note 时不可用 (放置的新 note 总是 "自身"); 选中的 note 模式不一致时三个都不亮。
/// </summary>
public sealed partial class LineEditorViewModel
{
    /// <summary>有选中的 note, 可以改锚点模式。</summary>
    public bool CanSetAnchorMode => Selection.Count > 0;

    /// <summary>选中的 note 共同的锚点模式; 不一致或没有选中时为 null。</summary>
    public NoteAnchorMode? SelectedAnchorMode => NoteAnchorModes.Common(Selection.Items);

    public bool IsAnchorSelf => SelectedAnchorMode == NoteAnchorMode.Self;
    public bool IsAnchorLandingPoint => SelectedAnchorMode == NoteAnchorMode.LandingPoint;
    public bool IsAnchorLineCenter => SelectedAnchorMode == NoteAnchorMode.LineCenter;

    [RelayCommand(CanExecute = nameof(CanSetAnchorMode))]
    private void SetAnchorMode(NoteAnchorMode mode) => NoteAnchorModes.Apply(Session, Selection.Items.ToList(), mode);

    /// <summary>选择或谱面 (包括撤销) 变化后刷新按钮。</summary>
    private void RefreshAnchorMode()
    {
        OnPropertyChanged(nameof(CanSetAnchorMode));
        OnPropertyChanged(nameof(SelectedAnchorMode));
        OnPropertyChanged(nameof(IsAnchorSelf));
        OnPropertyChanged(nameof(IsAnchorLandingPoint));
        OnPropertyChanged(nameof(IsAnchorLineCenter));
        SetAnchorModeCommand.NotifyCanExecuteChanged();
    }
}
