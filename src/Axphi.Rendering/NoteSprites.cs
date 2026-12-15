using Axphi.Core.Model;
using SkiaSharp;

namespace Axphi.Rendering;

/// <summary>内置的 note 贴图与打击特效序列帧 (嵌入资源)。宽 989 像素的贴图对应 <see cref="Core.Scene.SceneMetrics.NoteWidth"/>。</summary>
internal sealed class NoteSprites : IDisposable
{
    public const float ReferenceWidth = 989;

    public NoteSprites()
    {
        Tap = Load("tap");
        TapHL = Load("tapHL");
        Drag = Load("drag");
        DragHL = Load("dragHL");
        Flick = Load("flick");
        FlickHL = Load("flickHL");
        Hold = Load("hold");
        HoldHL = Load("holdHL");
        HitFx = Load("hit_fx");
    }

    public SKImage Tap { get; }
    public SKImage TapHL { get; }
    public SKImage Drag { get; }
    public SKImage DragHL { get; }
    public SKImage Flick { get; }
    public SKImage FlickHL { get; }
    public SKImage Hold { get; }
    public SKImage HoldHL { get; }

    /// <summary>5 列 × 6 行, 每格 256 像素, 共 30 帧。</summary>
    public SKImage HitFx { get; }

    public SKImage For(NoteKind kind, bool multiHit) => kind switch
    {
        NoteKind.Drag => multiHit ? DragHL : Drag,
        NoteKind.Flick => multiHit ? FlickHL : Flick,
        NoteKind.Hold => multiHit ? HoldHL : Hold,
        _ => multiHit ? TapHL : Tap,
    };

    /// <summary>Hold 贴图的切片 (像素): 上方空白、尾、头、下方空白; 中间是身体。</summary>
    public static (int TopPad, int Tail, int Head, int BottomPad) HoldSlices(bool multiHit) =>
        multiHit ? (48, 50, 50, 49) : (0, 50, 50, 0);

    private static SKImage Load(string name)
    {
        using var stream = typeof(NoteSprites).Assembly.GetManifestResourceStream($"Axphi.Rendering.Assets.{name}.png")
            ?? throw new InvalidOperationException($"缺少内置贴图 {name}.png");
        using var data = SKData.Create(stream);
        return SKImage.FromEncodedData(data) ?? throw new InvalidOperationException($"无法解码内置贴图 {name}.png");
    }

    public void Dispose()
    {
        foreach (var img in new[] { Tap, TapHL, Drag, DragHL, Flick, FlickHL, Hold, HoldHL, HitFx }) img.Dispose();
    }
}
