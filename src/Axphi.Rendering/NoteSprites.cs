using Axphi.Core.Model;
using SkiaSharp;

namespace Axphi.Rendering;

/// <summary>内置的 note 贴图与打击特效序列帧 (嵌入资源)。宽 989 像素的贴图对应 <see cref="Core.Scene.SceneMetrics.NoteWidth"/>。</summary>
internal sealed class NoteSprites : IDisposable
{
    public const float ReferenceWidth = 989;

    private static readonly Lazy<NoteSprites> SharedInstance = new(() => new NoteSprites());

    /// <summary>全局共用的一份 (贴图只读, 可在任意线程上绘制; 随进程存在, 不释放)。</summary>
    public static NoteSprites Shared => SharedInstance.Value;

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
        HoldParts = SliceHold(Hold, false);
        HoldHLParts = SliceHold(HoldHL, true);
        HitFxFrames = Enumerable.Range(0, 30).Select(i => Subset(HitFx, SKRectI.Create(i % 5 * 256, i / 5 * 256, 256, 256))).ToArray();
    }

    /// <summary>
    /// Hold 贴图切成的三块 (尾含上方空白、身体、头含下方光晕), 各自是独立的图。
    /// <para>不能每帧用源矩形去画大图的一部分: 带 mipmap 的采样下 Skia 会为源矩形临时复制子图并重建 mipmap,
    /// 一帧几十毫秒, 预览一拖就卡死。打击特效的序列帧同理。</para>
    /// </summary>
    public (SKImage Tail, SKImage Body, SKImage Head) HoldParts { get; }

    public (SKImage Tail, SKImage Body, SKImage Head) HoldHLParts { get; }

    /// <summary>打击特效的 30 帧 (每帧 256 像素见方)。</summary>
    public SKImage[] HitFxFrames { get; }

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

    /// <summary>读取并立即解码成位图 (FromEncodedData 得到的是惰性图, 每次绘制都可能重新解码)。</summary>
    private static SKImage Load(string name)
    {
        using var stream = typeof(NoteSprites).Assembly.GetManifestResourceStream($"Axphi.Rendering.Assets.{name}.png")
            ?? throw new InvalidOperationException($"缺少内置贴图 {name}.png");
        using var data = SKData.Create(stream);
        var encoded = SKImage.FromEncodedData(data) ?? throw new InvalidOperationException($"无法解码内置贴图 {name}.png");
        // 已经是位图时 ToRasterImage 返回同一个对象, 不能把它释放掉
        var raster = encoded.ToRasterImage(ensurePixelData: true);
        if (!ReferenceEquals(raster, encoded)) encoded.Dispose();
        return raster;
    }

    private static (SKImage, SKImage, SKImage) SliceHold(SKImage img, bool multi)
    {
        var (topPad, tail, head, botPad) = HoldSlices(multi);
        int w = img.Width, h = img.Height;
        int bodyTop = topPad + tail, bodyBottom = h - botPad - head;
        // 身体两端各让出 1 像素, 避免采样到尾/头的边缘
        return (Subset(img, new SKRectI(0, 0, w, bodyTop)),
                Subset(img, new SKRectI(0, bodyTop + 1, w, Math.Max(bodyTop + 2, bodyBottom - 1))),
                Subset(img, new SKRectI(0, bodyBottom, w, h)));
    }

    /// <summary>复制出一块独立的位图。</summary>
    private static SKImage Subset(SKImage img, SKRectI rect)
    {
        var info = new SKImageInfo(rect.Width, rect.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        surface.Canvas.Clear(SKColors.Transparent);
        surface.Canvas.DrawImage(img, -rect.Left, -rect.Top);
        return surface.Snapshot(); // 位图表面的快照本身就是位图, 与表面互不影响
    }

    public void Dispose()
    {
        foreach (var img in new[] { Tap, TapHL, Drag, DragHL, Flick, FlickHL, Hold, HoldHL, HitFx }) img.Dispose();
        foreach (var (a, b, c) in new[] { HoldParts, HoldHLParts }) { a.Dispose(); b.Dispose(); c.Dispose(); }
        foreach (var f in HitFxFrames) f.Dispose();
    }
}
