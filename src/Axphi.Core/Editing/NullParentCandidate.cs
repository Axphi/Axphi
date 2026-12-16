using Axphi.Core.Animation;
using Axphi.Core.IO;
using Axphi.Core.Mathematics;
using Axphi.Core.Timing;

namespace Axphi.Core.Editing;

/// <summary>一起运动的线组的类型。</summary>
public enum RigidGroupKind
{
    /// <summary>平移: 线之间的位置差不变 (空对象线只平移)。</summary>
    Translation,

    /// <summary>旋转: 线之间的相对位置随整体一起转 (空对象线放在旋转中心, 带旋转动画)。</summary>
    Rotation,
}

/// <summary>"分析父子关系"的选项。容差与导入官谱一致 (见 <see cref="IO.Official.OfficialImportOptions"/>)。</summary>
public sealed record NullParentOptions
{
    /// <summary>应用后世界运动允许的位置误差 (屏幕比例, 各分量分别算)。</summary>
    public double PositionTolerance { get; init; } = 0.002;

    /// <summary>应用后世界运动允许的角度误差 (度)。</summary>
    public double RotationTolerance { get; init; } = 0.05;

    /// <summary>
    /// 判断"一起动"时允许的相对位置偏差 (世界单位, 16×9)。导入的关键帧各自带着拟合误差
    /// (x 方向最多 0.032, y 方向最多 0.018), 两条线叠加, 所以比应用时的容差宽; 偏差在应用时由组内各线的局部动画补上, 不影响画面。
    /// </summary>
    public double RigidTolerance { get; init; } = 0.06;

    /// <summary>时间窗口 (去掉首尾都不动的部分后) 至少多长 (拍)。</summary>
    public double MinDurationBeats { get; init; } = 0.5;

    /// <summary>组在窗口里至少平移多远 (世界单位), 或者至少转过 <see cref="MinRotation"/>。几乎不动的组不算。</summary>
    public double MinTranslation { get; init; } = 0.3;

    /// <summary>旋转组至少转过的角度 (度)。</summary>
    public double MinRotation { get; init; } = 5;

    /// <summary>用两条线的连线判断旋转时, 两条线至少相距多远 (世界单位); 太近时角度不可靠。</summary>
    public double MinRadius { get; init; } = 0.5;

    /// <summary>至少省下几个关键帧才列为候选。</summary>
    public int MinSavedKeyframes { get; init; } = 2;

    /// <summary>检测时每拍的采样数 (官谱 1 T = 1/32 拍)。线很多、谱面很长时会自动降低。</summary>
    public int SamplesPerBeat { get; init; } = 32;

    /// <summary>进度回报 (可从后台线程调用)。</summary>
    public IProgress<ImportProgress>? Progress { get; init; }

    /// <summary>取消分析 (抛 <see cref="OperationCanceledException"/>)。</summary>
    public CancellationToken CancellationToken { get; init; }

    public static NullParentOptions Default { get; } = new();
}

/// <summary>
/// 一个候选: 若干条在某段时间里一起运动的判定线。应用时新建一条"空对象线" (透明度 0 的普通判定线),
/// 只在时间窗口内运动, 把这些线的父级设为它, 动画换算到它的局部坐标里 (见 <see cref="ApplyNullParentsCommand"/>)。
/// </summary>
public sealed class NullParentCandidate
{
    internal NullParentCandidate(NullParentPlan plan) => Plan = plan;

    public RigidGroupKind Kind { get; init; }

    /// <summary>组里的判定线 (按谱面里的顺序)。</summary>
    public IReadOnlyList<string> LineIds { get; init; } = [];

    /// <summary>组里判定线的名称, 与 <see cref="LineIds"/> 一一对应。</summary>
    public IReadOnlyList<string> LineNames { get; init; } = [];

    /// <summary>时间窗口 (空对象线只在这段时间里运动)。</summary>
    public TimeRef Start { get; init; }
    public TimeRef End { get; init; }
    public double StartMs { get; init; }
    public double EndMs { get; init; }
    public double StartBeat { get; init; }
    public double EndBeat { get; init; }

    /// <summary>空对象线的位置 (窗口开始时, 世界坐标)。旋转组即旋转中心。</summary>
    public Vec2 Center { get; init; }

    /// <summary>旋转中心在窗口内是否不动 (旋转组; 不动时空对象线只有旋转动画)。</summary>
    public bool FixedCenter { get; init; }

    /// <summary>窗口内转过的角度 (度, 带符号; 平移组为 0)。</summary>
    public double RotationDegrees { get; init; }

    /// <summary>窗口内组的最大平移距离 (世界单位)。</summary>
    public double TranslationDistance { get; init; }

    /// <summary>组内各线相对位置的最大偏差 (世界单位), 越小越"刚性"。</summary>
    public double MaxDeviation { get; init; }

    /// <summary>应用前组内各线的位置、旋转关键帧总数。</summary>
    public int KeyframesBefore { get; init; }

    /// <summary>应用后组内各线 + 空对象线的位置、旋转关键帧总数。</summary>
    public int KeyframesAfter { get; init; }

    /// <summary>预计省下的关键帧数。</summary>
    public int SavedKeyframes => KeyframesBefore - KeyframesAfter;

    internal NullParentPlan Plan { get; }

    /// <summary>两个候选是否涉及同一条判定线 (一条线只能有一个父级, 不能同时应用)。</summary>
    public bool ConflictsWith(NullParentCandidate other) =>
        !ReferenceEquals(this, other) && LineIds.Intersect(other.LineIds).Any();
}

/// <summary>应用一个候选需要的全部数据: 空对象线的动画, 以及组内每条线的新动画 (都已换算好, 缓动方向与谱面一致)。</summary>
internal sealed class NullParentPlan
{
    public Vec2 PositionInitial { get; init; }
    public IReadOnlyList<Keyframe<Vec2>> PositionKeys { get; init; } = [];
    public double RotationInitial { get; init; }
    public IReadOnlyList<Keyframe<double>> RotationKeys { get; init; } = [];
    public IReadOnlyList<MemberPlan> Members { get; init; } = [];
}

/// <summary>组内一条线换算到空对象线局部坐标后的动画。</summary>
internal sealed class MemberPlan
{
    public required string LineId { get; init; }
    public Vec2 PositionInitial { get; init; }
    public IReadOnlyList<Keyframe<Vec2>> PositionKeys { get; init; } = [];
    public double RotationInitial { get; init; }
    public IReadOnlyList<Keyframe<double>> RotationKeys { get; init; } = [];
}
