using System.Numerics;
using Axphi.Core.Model;
using Axphi.Core.Scene;
using SkiaSharp;

namespace Axphi.Rendering;

/// <summary>一次绘制的参数 (视口、视图变换、背景、编辑器叠加信息)。</summary>
public sealed record SceneRenderOptions
{
    /// <summary>绘制区域大小 (像素)。</summary>
    public float Width { get; init; }
    public float Height { get; init; }

    /// <summary>世界坐标 → 绘制区域像素坐标。</summary>
    public Matrix3x2 WorldToScreen { get; init; } = Matrix3x2.Identity;

    /// <summary>曲绘 (编码后的图片数据, 按引用缓存模糊结果)。</summary>
    public byte[]? Illustration { get; init; }

    /// <summary>背景变暗程度 0~1。</summary>
    public float BackgroundDim { get; init; } = 0.6f;

    /// <summary>画面 (16:9) 以外的内容变暗显示, 而不是裁掉。</summary>
    public bool DimOutside { get; init; } = true;

    /// <summary>选中的判定线 (下标), 画出轮廓。</summary>
    public IReadOnlySet<int>? SelectedLines { get; init; }

    /// <summary>选中的 note (判定线下标, note 下标), 画出轮廓。</summary>
    public IReadOnlySet<(int Line, int Note)>? SelectedNotes { get; init; }

    /// <summary>辅助 UI: 每条判定线的锚点, 选中判定线在锚点处画出坐标轴。</summary>
    public bool ShowAuxiliaryUi { get; init; }

    /// <summary>在锚点旁写判定线名称 (按判定线下标取 <see cref="LineNames"/>)。</summary>
    public bool ShowLineNames { get; init; }

    /// <summary>每个 note 的中心 (贴图中心, Hold 为头) 画一个点。</summary>
    public bool ShowNoteCenters { get; init; }

    /// <summary>判定线名称 (下标 = 判定线下标)。</summary>
    public IReadOnlyList<string>? LineNames { get; init; }
}

/// <summary>
/// 把 <see cref="SceneFrame"/> 画到 SkiaSharp 画布上: 背景 (模糊曲绘 + 变暗)、判定线、note、打击特效、选中轮廓。
/// 只读取场景数据, 不做任何求值; 每帧不分配对象 (画笔等复用)。同一实例只应在一个线程 (渲染线程) 上使用。
/// </summary>
public sealed class SceneRenderer : IDisposable
{
    private static readonly SKColor LineColor = new(0xFE, 0xFF, 0xA9);
    private static readonly SKColor HitFxColor = new(0xFF, 0xEC, 0xA0, 0xE0);
    private static readonly SKColor SelectionColor = new(0x4D, 0xA3, 0xFF);
    private static readonly SKColor OverlayShadow = new(0, 0, 0, 0xB0);
    private static readonly SKColor AnchorColor = new(0xFF, 0xFF, 0xFF, 0xE0);
    private static readonly SKColor AxisXColor = new(0xFF, 0x5A, 0x5A);
    private static readonly SKColor AxisYColor = new(0x5A, 0xE0, 0x6A);
    private static readonly SKColor NoteCenterColor = new(0xFF, 0x7A, 0xE0);
    private const float AxisLengthPx = 36;
    private const float HitFxWorldSize = 256f * 6 / 8080 * 16;
    private const float ParticleUnit = 6f / 8080 * 16;

    private readonly NoteSprites _sprites = new();
    private readonly SKSamplingOptions _sampling = new(SKFilterMode.Linear, SKMipmapMode.Linear);
    private readonly SKPaint _fill = new() { IsAntialias = true };
    private readonly SKPaint _image = new() { IsAntialias = true };
    private readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke };
    private readonly SKPaint _hitFx = new() { IsAntialias = true, ColorFilter = SKColorFilter.CreateBlendMode(HitFxColor, SKBlendMode.SrcIn) };
    private SKFont? _labelFont;

    private byte[]? _bgSource;
    private SKImage? _bgBlurred;

    public void Render(SKCanvas canvas, SceneFrame frame, SceneRenderOptions o)
    {
        var full = new SKRect(0, 0, o.Width, o.Height);
        canvas.Save();
        canvas.ClipRect(full);
        _fill.Color = new SKColor(0x10, 0x10, 0x10);
        canvas.DrawRect(full, _fill);

        var view = ToSK(o.WorldToScreen);
        var screen = view.MapRect(new SKRect(
            -(float)SceneMetrics.Width / 2, -(float)SceneMetrics.Height / 2,
            (float)SceneMetrics.Width / 2, (float)SceneMetrics.Height / 2));
        DrawBackground(canvas, screen, o);

        canvas.Save();
        canvas.Concat(view);
        if (!o.DimOutside) canvas.ClipRect(view.Invert().MapRect(screen));
        DrawLines(canvas, frame, o);
        DrawNotes(canvas, frame, o);
        DrawHitEffects(canvas, frame);
        canvas.Restore();

        if (o.DimOutside)
        {
            canvas.Save();
            canvas.ClipRect(screen, SKClipOperation.Difference);
            _fill.Color = new SKColor(0, 0, 0, 0xA8);
            canvas.DrawRect(full, _fill);
            canvas.Restore();
            _stroke.Color = new SKColor(0x50, 0x50, 0x50);
            _stroke.StrokeWidth = 1;
            canvas.DrawRect(screen, _stroke);
        }

        if (o.ShowNoteCenters) DrawNoteCenters(canvas, frame, o);
        if (o.ShowAuxiliaryUi || o.ShowLineNames) DrawLineOverlay(canvas, frame, o);
        canvas.Restore();
    }

    // ================= 背景 =================

    private void DrawBackground(SKCanvas canvas, SKRect screen, SceneRenderOptions o)
    {
        _fill.Color = SKColors.Black;
        canvas.DrawRect(screen, _fill);
        if (BlurredBackground(o.Illustration) is { } bg)
        {
            // 铺满 (cover), 超出部分裁掉
            float scale = Math.Max(screen.Width / bg.Width, screen.Height / bg.Height);
            float w = bg.Width * scale, h = bg.Height * scale;
            var dst = SKRect.Create(screen.MidX - w / 2, screen.MidY - h / 2, w, h);
            canvas.Save();
            canvas.ClipRect(screen);
            _image.Color = SKColors.White;
            canvas.DrawImage(bg, dst, _sampling, _image);
            canvas.Restore();
        }
        _fill.Color = new SKColor(0, 0, 0, (byte)(Math.Clamp(o.BackgroundDim, 0, 1) * 255));
        canvas.DrawRect(screen, _fill);
    }

    private SKImage? BlurredBackground(byte[]? source)
    {
        if (ReferenceEquals(source, _bgSource)) return _bgBlurred;
        _bgSource = source;
        _bgBlurred?.Dispose();
        _bgBlurred = null;
        if (source is null) return null;
        using var original = SKBitmap.Decode(source);
        if (original is null) return null;

        // 先缩小再模糊, 模糊后看不出分辨率
        const int MaxSide = 800;
        float k = Math.Min(1f, (float)MaxSide / Math.Max(original.Width, original.Height));
        int w = Math.Max(1, (int)(original.Width * k)), h = Math.Max(1, (int)(original.Height * k));
        using var surface = SKSurface.Create(new SKImageInfo(w, h));
        using var blur = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(25 * k * 2, 25 * k * 2, SKShaderTileMode.Clamp) };
        using var img = SKImage.FromBitmap(original);
        surface.Canvas.DrawImage(img, new SKRect(0, 0, w, h), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), blur);
        _bgBlurred = surface.Snapshot();
        return _bgBlurred;
    }

    // ================= 判定线 =================

    private void DrawLines(SKCanvas canvas, SceneFrame frame, SceneRenderOptions o)
    {
        float halfL = (float)SceneMetrics.LineLength / 2, halfT = (float)SceneMetrics.LineThickness / 2;
        var lineRect = new SKRect(-halfL, -halfT, halfL, halfT);
        foreach (ref readonly var line in frame.Lines.AsSpan())
        {
            bool selected = o.SelectedLines?.Contains(line.LineIndex) == true;
            if (!line.IsActive || (line.Opacity <= 0 && !selected)) continue;
            canvas.Save();
            canvas.Concat(ToSK(line.World));
            _fill.Color = LineColor.WithAlpha((byte)(line.Opacity * 255));
            canvas.DrawRect(lineRect, _fill);
            if (selected) DrawLineSelection(canvas, halfT);
            canvas.Restore();
        }
    }

    private void DrawLineSelection(SKCanvas canvas, float halfT)
    {
        // 线太长, 只在中心附近画一段高亮和锚点十字
        float s = PixelSize(canvas);
        _stroke.Color = SelectionColor;
        _stroke.StrokeWidth = 2 * s;
        canvas.DrawRect(new SKRect(-3, -halfT - 2 * s, 3, halfT + 2 * s), _stroke);
        canvas.DrawLine(-8 * s, 0, 8 * s, 0, _stroke);
        canvas.DrawLine(0, -8 * s, 0, 8 * s, _stroke);
    }

    // ================= note =================

    private void DrawNotes(SKCanvas canvas, SceneFrame frame, SceneRenderOptions o)
    {
        foreach (ref readonly var n in frame.Notes.AsSpan())
        {
            if (n.Opacity <= 0) continue;
            bool multi = (n.Flags & NoteVisualFlags.MultiHit) != 0;
            canvas.Save();
            canvas.Concat(ToSK(frame.Lines[n.LineIndex].World));
            canvas.Concat(ToSK(n.Local));
            _image.Color = SKColors.White.WithAlpha((byte)(n.Opacity * 255));

            SKRect bounds;
            if ((n.Flags & NoteVisualFlags.Hold) != 0)
                bounds = DrawHold(canvas, n, multi);
            else
            {
                var img = _sprites.For(n.Kind, multi);
                float w = (float)SceneMetrics.NoteWidth * img.Width / NoteSprites.ReferenceWidth;
                float h = w * img.Height / img.Width;
                canvas.Scale(1, -1);
                bounds = new SKRect(-w / 2, -h / 2, w / 2, h / 2);
                canvas.DrawImage(img, bounds, _sampling, _image);
                // 选中轮廓只框住本体 (不含多押光晕)
                float bw = (float)SceneMetrics.NoteWidth / 2, bh = h / 2 * (multi ? 0.45f : 1);
                bounds = new SKRect(-bw, -bh, bw, bh);
            }

            if (o.SelectedNotes?.Contains((n.LineIndex, n.NoteIndex)) == true)
            {
                float s = PixelSize(canvas);
                _stroke.Color = SelectionColor;
                _stroke.StrokeWidth = 2 * s;
                var r = bounds;
                r.Inflate(3 * s, 3 * s);
                canvas.DrawRect(r, _stroke);
            }
            canvas.Restore();
        }
    }

    /// <summary>
    /// 画 Hold (note 局部坐标 +Y 向上, 打击点在 0)。与旧版一致: 整条正好占 [0, 长度] —— 头在打击点之上,
    /// 尾的末端对齐结束时刻, 身体填中间; 太短时至少是"头 + 尾"的长度。双押贴图的上方光晕画在尾之外, 下方光晕画在打击点之下。
    /// 按住时 (求值器把它放在判定线上, 长度为剩余部分) 按同样的布局从末端往回排, 再沿判定线裁掉:
    /// 头先被吃掉, 然后是身体, 最后是尾。返回轮廓 (Y 向下的坐标)。
    /// </summary>
    private SKRect DrawHold(SKCanvas canvas, in NoteVisual n, bool multi)
    {
        var img = multi ? _sprites.HoldHL : _sprites.Hold;
        var (tailImg, bodyImg, headImg) = multi ? _sprites.HoldHLParts : _sprites.HoldParts;
        var (topPad, tailPx, headPx, botPad) = NoteSprites.HoldSlices(multi);
        float w = (float)SceneMetrics.NoteWidth * img.Width / NoteSprites.ReferenceWidth;
        float k = w / img.Width;
        float headH = headPx * k, tailH = tailPx * k;
        bool holding = (n.Flags & NoteVisualFlags.Holding) != 0;
        float len = holding ? n.HoldLength : Math.Max(n.HoldLength, headH + tailH);
        float tailStart = len - tailH;                       // 尾从这里到 len
        float bodyStart = holding ? Math.Min(0, tailStart) : headH;

        canvas.Scale(1, -1); // 之后 Y 向下: 局部 +Y 对应 -Y (调用方之后画选中轮廓也用这个坐标)
        canvas.Save();
        if (holding) canvas.ClipRect(new SKRect(-w, -len - (topPad + tailPx) * k - 1, w, 0)); // 判定线以下的部分已经被吃掉
        float x0 = -w / 2, x1 = w / 2;
        // 尾 (双押时含上方光晕)
        canvas.DrawImage(tailImg, new SKRect(x0, -len - topPad * k, x1, -tailStart), _sampling, _image);
        // 身体
        if (tailStart > bodyStart)
            canvas.DrawImage(bodyImg, new SKRect(x0, -tailStart, x1, -bodyStart), _sampling, _image);
        // 头 (双押时含下方光晕)
        if (!holding)
            canvas.DrawImage(headImg, new SKRect(x0, -headH, x1, botPad * k), _sampling, _image);
        canvas.Restore();
        float bw = (float)SceneMetrics.NoteWidth / 2;
        return new SKRect(-bw, -len, bw, 0);
    }

    // ================= 辅助 UI (屏幕坐标, 大小与缩放无关) =================

    private void DrawNoteCenters(SKCanvas canvas, SceneFrame frame, SceneRenderOptions o)
    {
        foreach (ref readonly var n in frame.Notes.AsSpan())
        {
            if (n.Opacity <= 0) continue;
            var p = Vector2.Transform(Vector2.Transform(Vector2.Zero, frame.NoteWorld(n)), o.WorldToScreen);
            if (!float.IsFinite(p.X + p.Y)) continue;
            _fill.Color = OverlayShadow;
            canvas.DrawCircle(p.X, p.Y, 4, _fill);
            _fill.Color = NoteCenterColor;
            canvas.DrawCircle(p.X, p.Y, 2.5f, _fill);
        }
    }

    private void DrawLineOverlay(SKCanvas canvas, SceneFrame frame, SceneRenderOptions o)
    {
        foreach (ref readonly var line in frame.Lines.AsSpan())
        {
            if (!line.IsActive) continue;
            var world = Vector2.Transform(line.Anchor, line.World);
            var p = Vector2.Transform(world, o.WorldToScreen);
            if (!float.IsFinite(p.X + p.Y)) continue;
            bool selected = o.SelectedLines?.Contains(line.LineIndex) == true;

            if (o.ShowAuxiliaryUi)
            {
                if (selected)
                {
                    // 判定线局部 +X / +Y 方向在屏幕上的样子
                    var toScreen = line.World * o.WorldToScreen;
                    DrawAxis(canvas, p, Vector2.TransformNormal(Vector2.UnitX, toScreen), AxisXColor);
                    DrawAxis(canvas, p, Vector2.TransformNormal(Vector2.UnitY, toScreen), AxisYColor);
                }
                DrawAnchorMarker(canvas, p, selected ? SelectionColor : AnchorColor);
            }

            if (o.ShowLineNames && o.LineNames is { } names && line.LineIndex < names.Count && names[line.LineIndex] is { Length: > 0 } name)
            {
                var font = LabelFont();
                _fill.Color = OverlayShadow;
                canvas.DrawText(name, p.X + 9, p.Y - 7, SKTextAlign.Left, font, _fill);
                _fill.Color = selected ? SelectionColor : AnchorColor;
                canvas.DrawText(name, p.X + 8, p.Y - 8, SKTextAlign.Left, font, _fill);
            }
        }
    }

    private void DrawAnchorMarker(SKCanvas canvas, Vector2 p, SKColor color)
    {
        for (int pass = 0; pass < 2; pass++)
        {
            _stroke.Color = pass == 0 ? OverlayShadow : color;
            _stroke.StrokeWidth = pass == 0 ? 3 : 1.5f;
            canvas.DrawCircle(p.X, p.Y, 5, _stroke);
            canvas.DrawLine(p.X - 9, p.Y, p.X - 5, p.Y, _stroke);
            canvas.DrawLine(p.X + 5, p.Y, p.X + 9, p.Y, _stroke);
            canvas.DrawLine(p.X, p.Y - 9, p.X, p.Y - 5, _stroke);
            canvas.DrawLine(p.X, p.Y + 5, p.X, p.Y + 9, _stroke);
        }
    }

    private void DrawAxis(SKCanvas canvas, Vector2 origin, Vector2 direction, SKColor color)
    {
        if (direction.LengthSquared() < 1e-12f) return;
        var d = Vector2.Normalize(direction);
        var tip = origin + d * AxisLengthPx;
        var side = new Vector2(-d.Y, d.X) * 4;
        var back = tip - d * 7;
        for (int pass = 0; pass < 2; pass++)
        {
            _stroke.Color = pass == 0 ? OverlayShadow : color;
            _stroke.StrokeWidth = pass == 0 ? 3.5f : 2;
            canvas.DrawLine(origin.X, origin.Y, tip.X, tip.Y, _stroke);
            canvas.DrawLine(tip.X, tip.Y, back.X + side.X, back.Y + side.Y, _stroke);
            canvas.DrawLine(tip.X, tip.Y, back.X - side.X, back.Y - side.Y, _stroke);
        }
    }

    /// <summary>标签字体: 选一个能显示中文的字体 (判定线名称常是中文)。</summary>
    private SKFont LabelFont()
    {
        if (_labelFont is not null) return _labelFont;
        var typeface = SKFontManager.Default.MatchCharacter('中') ?? SKTypeface.Default;
        return _labelFont = new SKFont(typeface, 12) { Subpixel = true };
    }

    // ================= 打击特效 =================

    private void DrawHitEffects(SKCanvas canvas, SceneFrame frame)
    {
        var frames = _sprites.HitFxFrames;
        float half = HitFxWorldSize / 2;
        foreach (ref readonly var e in frame.Effects.AsSpan())
        {
            float t = e.Progress;
            int index = Math.Min(29, (int)(t * 30));
            canvas.Save();
            canvas.Translate(e.X, e.Y);
            canvas.Scale(1, -1);
            _hitFx.Color = SKColors.White;
            canvas.DrawImage(frames[index], new SKRect(-half, -half, half, half), _sampling, _hitFx);

            // 4 个方形粒子: 方向和距离由种子决定 (拖动游标时结果稳定)
            uint rng = (uint)e.Seed | 1;
            _fill.Color = HitFxColor.WithAlpha((byte)(HitFxColor.Alpha * (1 - t)));
            float size = 30 * (((0.2078f * t - 1.6524f) * t + 1.6399f) * t + 0.4988f) * ParticleUnit;
            for (int i = 0; i < 4; i++)
            {
                float angle = Next(ref rng) * MathF.Tau;
                float j0 = 185 + Next(ref rng) * 80;
                float d = j0 * 9 * t / (8 * t + 1) * ParticleUnit;
                float px = MathF.Cos(angle) * d, py = MathF.Sin(angle) * d;
                canvas.DrawRect(px - size / 2, py - size / 2, size, size, _fill);
            }
            canvas.Restore();
        }
    }

    private static float Next(ref uint state)
    {
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        return (state & 0xFFFFFF) / (float)0x1000000;
    }

    // ================= 工具 =================

    /// <summary>当前变换下 1 像素对应多少局部单位 (用于画固定像素宽的轮廓)。</summary>
    private static float PixelSize(SKCanvas canvas)
    {
        var m = canvas.TotalMatrix;
        float sx = MathF.Sqrt(m.ScaleX * m.ScaleX + m.SkewY * m.SkewY);
        return sx > 1e-6f ? 1 / sx : 1;
    }

    public static SKMatrix ToSK(Matrix3x2 m) => new(m.M11, m.M21, m.M31, m.M12, m.M22, m.M32, 0, 0, 1);

    public void Dispose()
    {
        _sprites.Dispose();
        _bgBlurred?.Dispose();
        _fill.Dispose();
        _image.Dispose();
        _stroke.Dispose();
        _hitFx.Dispose();
        _labelFont?.Dispose();
    }
}
