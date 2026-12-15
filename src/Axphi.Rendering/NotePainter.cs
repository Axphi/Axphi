using Axphi.Core.Model;
using Axphi.Core.Scene;
using SkiaSharp;

namespace Axphi.Rendering;

/// <summary>
/// 用内置贴图画单个 note (预览和判定线编辑区共用, 保证两边看起来一样)。
/// 坐标: note 局部坐标, 单位是世界单位, +Y 向上, 打击点在原点。一个实例只在一个线程上使用。
/// </summary>
public sealed class NotePainter : IDisposable
{
    private readonly NoteSprites _sprites = NoteSprites.Shared;
    private readonly SKSamplingOptions _sampling = new(SKFilterMode.Linear, SKMipmapMode.Linear);
    private readonly SKPaint _image = new() { IsAntialias = true };

    /// <summary>Hold 的最短显示长度 (头 + 尾, 世界单位)。</summary>
    public static float MinHoldLength(bool multi)
    {
        var (_, tailPx, headPx, _) = NoteSprites.HoldSlices(multi);
        return (float)SceneMetrics.NoteWidth * (tailPx + headPx) / NoteSprites.ReferenceWidth;
    }

    /// <summary>note 本体的轮廓 (与 <see cref="Draw"/> 的返回值相同: Y 向下, 世界单位, 不含双押光晕)。</summary>
    public static SKRect Outline(NoteKind kind, bool hold, bool multi, float holdLength)
    {
        float bw = (float)SceneMetrics.NoteWidth / 2;
        if (hold) return new SKRect(-bw, -Math.Max(holdLength, MinHoldLength(multi)), bw, 0);
        var img = NoteSprites.Shared.For(kind, multi);
        float h = (float)SceneMetrics.NoteWidth * img.Height / NoteSprites.ReferenceWidth;
        float bh = h / 2 * (multi ? 0.45f : 1);
        return new SKRect(-bw, -bh, bw, bh);
    }

    /// <summary>
    /// 画一个 note。调用后画布已翻转为 Y 向下 (返回的轮廓也在这个坐标里, 只框住本体, 不含双押光晕),
    /// 调用方负责 Save / Restore。
    /// </summary>
    /// <param name="hold">按 Hold 画 (身体 + 头尾)。</param>
    /// <param name="holdLength">Hold 从打击点到结束的长度 (按住时为剩余长度)。</param>
    /// <param name="holding">正在按住: 头已被吃掉, 判定线以下的部分裁掉。</param>
    public SKRect Draw(SKCanvas canvas, NoteKind kind, bool hold, bool multi, float holdLength, bool holding, float opacity)
    {
        _image.Color = SKColors.White.WithAlpha((byte)Math.Clamp(opacity * 255, 0, 255));
        if (hold) return DrawHold(canvas, multi, holdLength, holding);

        var img = _sprites.For(kind, multi);
        float w = (float)SceneMetrics.NoteWidth * img.Width / NoteSprites.ReferenceWidth;
        float h = w * img.Height / img.Width;
        canvas.Scale(1, -1);
        canvas.DrawImage(img, new SKRect(-w / 2, -h / 2, w / 2, h / 2), _sampling, _image);
        float bw = (float)SceneMetrics.NoteWidth / 2, bh = h / 2 * (multi ? 0.45f : 1);
        return new SKRect(-bw, -bh, bw, bh);
    }

    /// <summary>
    /// 与旧版一致: 整条正好占 [0, 长度] —— 头在打击点之上, 尾的末端对齐结束时刻, 身体填中间;
    /// 太短时至少是"头 + 尾"的长度。双押贴图的上方光晕画在尾之外, 下方光晕画在打击点之下。
    /// 按住时按同样的布局从末端往回排, 再沿判定线裁掉: 头先被吃掉, 然后是身体, 最后是尾。
    /// </summary>
    private SKRect DrawHold(SKCanvas canvas, bool multi, float holdLength, bool holding)
    {
        var img = multi ? _sprites.HoldHL : _sprites.Hold;
        var (tailImg, bodyImg, headImg) = multi ? _sprites.HoldHLParts : _sprites.HoldParts;
        var (topPad, tailPx, headPx, botPad) = NoteSprites.HoldSlices(multi);
        float w = (float)SceneMetrics.NoteWidth * img.Width / NoteSprites.ReferenceWidth;
        float k = w / img.Width;
        float headH = headPx * k, tailH = tailPx * k;
        float len = holding ? holdLength : Math.Max(holdLength, headH + tailH);
        float tailStart = len - tailH;                       // 尾从这里到 len
        float bodyStart = holding ? Math.Min(0, tailStart) : headH;

        canvas.Scale(1, -1); // 之后 Y 向下: 局部 +Y 对应 -Y
        canvas.Save();
        if (holding) canvas.ClipRect(new SKRect(-w, -len - (topPad + tailPx) * k - 1, w, 0)); // 判定线以下的部分已经被吃掉
        float x0 = -w / 2, x1 = w / 2;
        canvas.DrawImage(tailImg, new SKRect(x0, -len - topPad * k, x1, -tailStart), _sampling, _image);
        if (tailStart > bodyStart)
            canvas.DrawImage(bodyImg, new SKRect(x0, -tailStart, x1, -bodyStart), _sampling, _image);
        if (!holding)
            canvas.DrawImage(headImg, new SKRect(x0, -headH, x1, botPad * k), _sampling, _image);
        canvas.Restore();
        float bw = (float)SceneMetrics.NoteWidth / 2;
        return new SKRect(-bw, -len, bw, 0);
    }

    public void Dispose() => _image.Dispose();
}
