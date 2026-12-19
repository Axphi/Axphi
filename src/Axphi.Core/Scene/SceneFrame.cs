using System.Numerics;
using Axphi.Core.Model;

namespace Axphi.Core.Scene;

/// <summary>
/// 预览画面的世界坐标: 宽 16、高 9, 原点在画面中心, +Y 向上, 角度逆时针为正 (判定线与 note 一致)。
/// 与官谱的换算: note 的 positionX 1 = 0.9 单位; 流速 1 = 每秒 5.4 单位 (0.6 个屏高)。
/// </summary>
public static class SceneMetrics
{
    public const double Width = 16;
    public const double Height = 9;

    /// <summary>编辑器的线速按拍，保留默认 120 BPM 下原有的距离。</summary>
    public const double FlowPerBeat = FlowPerSecond / Animation.SpeedIntegrator.BeatsPerUnit;

    /// <summary>官谱流速为 1 时每秒走过的距离。</summary>
    public const double FlowPerSecond = 5.4;

    /// <summary>Tap 贴图的宽度 (其他贴图按像素宽度等比)。</summary>
    public const double NoteWidth = 1.95;

    public const double LineLength = 5.76 * Height;
    public const double LineThickness = 0.0075 * Height;

    /// <summary>打击特效持续时间。</summary>
    public const double HitEffectMs = 500;

    /// <summary>
    /// 求值时保留的范围默认是画面的几倍 (宽、高各 3 倍, 画面居中), 以外的 note 不计算 (预览可以缩小视图看画面外)。
    /// 用户可以在 显示 面板里改 (见 <see cref="SceneEvaluator.CullScale"/>), 夹到 <see cref="MinCullScale"/>~<see cref="MaxCullScale"/>。
    /// </summary>
    public const double DefaultCullScale = 3, MinCullScale = 1.2, MaxCullScale = 50;

    /// <summary>各种 note 贴图本体的半高 (不含多押光晕), 用于命中测试。</summary>
    public static double NoteHalfHeight(NoteKind kind) => kind switch
    {
        NoteKind.Drag => NoteWidth * 60 / 989 / 2,
        NoteKind.Flick => NoteWidth * 200 / 989 / 2,
        _ => NoteWidth * 100 / 989 / 2,
    };

    /// <summary>Hold 头 / 尾贴图的高度。</summary>
    public const double HoldCapHeight = NoteWidth * 50 / 989;
}

[Flags]
public enum NoteVisualFlags : byte
{
    None = 0,
    Fake = 1,
    /// <summary>与其他 note 同时打击 (多押), 用高亮贴图。</summary>
    MultiHit = 2,
    /// <summary>Hold 正在被按住 (头已经到线上)。</summary>
    Holding = 4,
    /// <summary>从线的另一侧过来 (流速为负), 贴图上下翻转。</summary>
    Below = 8,
    Hold = 16,
}

/// <summary>一条判定线在某一时刻的状态。</summary>
public struct LineVisual
{
    public int LineIndex;
    /// <summary>判定线局部坐标 → 世界坐标。</summary>
    public Matrix3x2 World;
    /// <summary>锚点 (判定线局部坐标; 缩放、旋转绕它进行)。世界坐标为 <c>Vector2.Transform(Anchor, World)</c>。</summary>
    public Vector2 Anchor;
    public float Opacity;
    /// <summary>在存在区间内 (区间外不画, 它的 note 也不画)。</summary>
    public bool IsActive;
}

/// <summary>一个 note 在某一时刻的状态。</summary>
public struct NoteVisual
{
    public int LineIndex;
    public int NoteIndex;
    /// <summary>note 局部坐标 (贴图中心为原点; Hold 为头的位置, 身体沿 +Y 延伸) → 所属判定线局部坐标。</summary>
    public Matrix3x2 Local;
    /// <summary>
    /// 锚点 (缩放、旋转绕它进行), 所属判定线局部坐标; 按 note 的锚点模式 (自身 / 落点 / 判定线中心) 取。
    /// 世界坐标为 <c>Vector2.Transform(Anchor, Lines[LineIndex].World)</c>。
    /// </summary>
    public Vector2 Anchor;
    public float Opacity;
    /// <summary>Hold 身体的长度 (note 局部坐标)。</summary>
    public float HoldLength;
    /// <summary>当前显示的种类。</summary>
    public NoteKind Kind;
    public NoteVisualFlags Flags;
}

/// <summary>打击特效 (世界坐标, 不随判定线旋转)。</summary>
public struct HitEffectVisual
{
    public float X;
    public float Y;
    /// <summary>0~1。</summary>
    public float Progress;
    public int Seed;
}

/// <summary>
/// 某一时刻求出的整个场景 (帧缓存存的就是它, 不是位图)。数组按绘制顺序排列。
/// </summary>
public sealed class SceneFrame(double timeMs, LineVisual[] lines, NoteVisual[] notes, HitEffectVisual[] effects, int judgedNotes = 0, int totalNotes = 0)
{
    public double TimeMs { get; } = timeMs;

    /// <summary>到这一时刻已判定的真 note 数 (Hold 在尾部判定), 即全 Perfect 时的连击数。</summary>
    public int JudgedNotes { get; } = judgedNotes;

    /// <summary>真 note 总数 (假 note 不计)。</summary>
    public int TotalNotes { get; } = totalNotes;

    /// <summary>按判定线序号排列 (下标 = <see cref="LineVisual.LineIndex"/>)。</summary>
    public LineVisual[] Lines { get; } = lines;

    public NoteVisual[] Notes { get; } = notes;

    public HitEffectVisual[] Effects { get; } = effects;

    /// <summary>大致占用的内存 (字节), 帧缓存据此控制总量。</summary>
    public long EstimatedBytes => 64
        + (long)Lines.Length * (System.Runtime.CompilerServices.Unsafe.SizeOf<LineVisual>())
        + (long)Notes.Length * (System.Runtime.CompilerServices.Unsafe.SizeOf<NoteVisual>())
        + (long)Effects.Length * (System.Runtime.CompilerServices.Unsafe.SizeOf<HitEffectVisual>());

    /// <summary>某个 note 的局部坐标 → 世界坐标。</summary>
    public Matrix3x2 NoteWorld(in NoteVisual n) => n.Local * Lines[n.LineIndex].World;
}
