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

    /// <summary>
    /// 画一个横向位置会变的 Hold (判定线编辑区: 每个高度上身体在那一刻的横向位置)。<paramref name="path"/> 是身体的中线,
    /// note 局部坐标 (X = 相对打击点的横向偏移, Y = 沿时间的长度, 向上), 第一个点是打击点 (0, 0), Y 递增, 最后一个是结束。
    /// 头画在打击点 (不随身体歪), 身体每一段画成平行四边形 (贴图沿这一段斜着拉), 尾画在身体末端的横向位置。
    /// 布局 (头、身体、尾占的长度) 同 <see cref="Draw"/>; 调用后画布已翻转为 Y 向下, 返回的轮廓是外接矩形 (Y 向下)。
    /// </summary>
    public SKRect DrawHoldAlong(SKCanvas canvas, bool multi, ReadOnlySpan<SKPoint> path, float opacity)
    {
        _image.Color = SKColors.White.WithAlpha((byte)Math.Clamp(opacity * 255, 0, 255));
        var img = multi ? _sprites.HoldHL : _sprites.Hold;
        var (tailImg, bodyImg, headImg) = multi ? _sprites.HoldHLParts : _sprites.HoldParts;
        var (topPad, tailPx, headPx, botPad) = NoteSprites.HoldSlices(multi);
        float w = (float)SceneMetrics.NoteWidth * img.Width / NoteSprites.ReferenceWidth;
        float k = w / img.Width;
        float headH = headPx * k, tailH = tailPx * k;
        float len = Math.Max(path.Length > 0 ? path[^1].Y : 0, headH + tailH);
        float tailStart = len - tailH, bodyStart = headH;

        canvas.Scale(1, -1); // 之后 Y 向下: 局部 +Y 对应 -Y
        float hw = w / 2, minX = 0, maxX = 0;
        // 身体: 每段 [a, b] 和 [bodyStart, tailStart] 的交集画成平行四边形; 段与段的边正好重合, 不开抗锯齿免得接缝处透出细线
        _image.IsAntialias = false;
        for (int i = 0; i + 1 < path.Length; i++)
        {
            var a = path[i];
            var b = path[i + 1];
            float lo = Math.Max(a.Y, bodyStart), hi = Math.Min(b.Y, tailStart);
            if (!(hi > lo) || !(b.Y > a.Y)) continue;
            float xa = a.X + (b.X - a.X) * (lo - a.Y) / (b.Y - a.Y);
            float xb = a.X + (b.X - a.X) * (hi - a.Y) / (b.Y - a.Y);
            canvas.Save();
            canvas.Translate(xa, -lo);
            canvas.Skew(-(xb - xa) / (hi - lo), 0); // 往上 (Y 变小) 每单位横移 (xb - xa) / (hi - lo)
            // 贴图按整条身体铺开 (贴图上端对着尾), 这一段取它对应的那一截
            float v0 = bodyImg.Height * (tailStart - hi) / (tailStart - bodyStart), v1 = bodyImg.Height * (tailStart - lo) / (tailStart - bodyStart);
            canvas.DrawImage(bodyImg, new SKRect(0, v0, bodyImg.Width, v1), new SKRect(-hw, -(hi - lo), hw, 0), _sampling, _image);
            canvas.Restore();
            minX = Math.Min(minX, Math.Min(xa, xb));
            maxX = Math.Max(maxX, Math.Max(xa, xb));
        }
        _image.IsAntialias = true;
        // 尾: 在身体末端的横向位置
        float tx = XAt(path, tailStart);
        canvas.DrawImage(tailImg, new SKRect(tx - hw, -len - topPad * k, tx + hw, -tailStart), _sampling, _image);
        canvas.DrawImage(headImg, new SKRect(-hw, -headH, hw, botPad * k), _sampling, _image);
        minX = Math.Min(minX, tx);
        maxX = Math.Max(maxX, tx);
        float bw = (float)SceneMetrics.NoteWidth / 2;
        return new SKRect(minX - bw, -len, maxX + bw, 0);
    }

    /// <summary>中线在长度 <paramref name="y"/> 处的横向位置 (超出两端时取端点)。</summary>
    private static float XAt(ReadOnlySpan<SKPoint> path, float y)
    {
        if (path.Length == 0) return 0;
        if (y <= path[0].Y) return path[0].X;
        for (int i = 0; i + 1 < path.Length; i++)
            if (y <= path[i + 1].Y)
            {
                var a = path[i];
                var b = path[i + 1];
                return b.Y > a.Y ? a.X + (b.X - a.X) * (y - a.Y) / (b.Y - a.Y) : b.X;
            }
        return path[^1].X;
    }

    public void Dispose() => _image.Dispose();
}
