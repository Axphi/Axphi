using Axphi.Core.History;
using Axphi.Core.Model;
using Axphi.Core.Timing;

namespace Axphi.Core.Editing;

/// <summary>
/// 修改工作区起止 (null 表示合成开头 / 结尾)。只影响播放范围, 不影响谱面内容, 所以不会让帧缓存失效。
/// </summary>
public sealed class SetWorkAreaCommand(ProjectMetadata metadata, TimeRef? oldStart, TimeRef? oldEnd, TimeRef? newStart, TimeRef? newEnd,
    string description = "修改工作区") : IUndoableCommand
{
    public string Description { get; } = description;

    public bool AffectsModel => false;

    public void Execute()
    {
        metadata.WorkAreaStart = newStart;
        metadata.WorkAreaEnd = newEnd;
    }

    public void Undo()
    {
        metadata.WorkAreaStart = oldStart;
        metadata.WorkAreaEnd = oldEnd;
    }
}
