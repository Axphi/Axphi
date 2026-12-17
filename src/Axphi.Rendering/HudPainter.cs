using Axphi.Core.Scene;
using SkiaSharp;

namespace Axphi.Rendering;

/// <summary>
/// 游戏界面 (HUD) 叠加层: 顶部进度条、左上暂停按钮、右上分数、上方正中连击、左下曲名、右下难度与等级。
/// 位置按画面 (16:9) 在屏幕上的矩形计算 (<see cref="GameHudLayout"/>), 视图缩放、平移时跟着画面走。
/// <para>文字用内置的 Saira 字体 (游戏界面同款字体族, OFL 许可); 曲名里有 Saira 没有的字 (如中文) 时整段换用内置的思源黑体
/// (Noto Sans SC, OFL 许可), 这样各台电脑上显示一样; 思源黑体也没有的字才退回系统字体。</para>
/// <para>每段文字的排版结果 (字形串与宽度) 缓存起来, 只有内容或字号变了才重新排版, 播放时不会每帧排版。只在渲染线程上使用。</para>
/// </summary>
internal sealed class HudPainter : IDisposable
{
    private const string SairaResource = "Axphi.Rendering.Assets.Fonts.Saira-Regular.ttf";
    private const string CjkResource = "Axphi.Rendering.Assets.Fonts.NotoSansSC-Regular.otf";

    /// <summary>进度条已播放部分的颜色 (同旧版)。</summary>
    private static readonly SKColor ProgressColor = new(0x91, 0x91, 0x91);
    private static readonly SKColor ProgressHeadColor = SKColors.White;
    private static readonly SKColor TextColor = SKColors.White;

    private static readonly Lazy<SKTypeface> SairaTypeface = new(() => LoadFont(SairaResource) ?? SKTypeface.Default);
    private static readonly Lazy<SKTypeface?> CjkTypeface = new(() => LoadFont(CjkResource));

    private readonly SKPaint _fill = new() { IsAntialias = true };
    private readonly SKPaint _text = new() { IsAntialias = true, Color = TextColor };
    private readonly HudText _score = new();
    private readonly HudText _combo = new();
    private readonly HudText _comboLabel = new();
    private readonly HudText _songName = new();
    private readonly HudText _level = new();
    private int _scoreValue = -1;
    private string _scoreText = GameHud.FormatScore(0);
    private int _comboValue = -1;
    private string _comboText = "0";

    public void Draw(SKCanvas canvas, SKRect frame, GameHudState hud)
    {
        if (frame.Width <= 1 || frame.Height <= 1) return;
        var layout = GameHudLayout.For(frame.Left, frame.Top, frame.Width, frame.Height);
        canvas.Save();
        canvas.ClipRect(frame);

        // 进度条 + 亮头
        _fill.Color = ProgressColor;
        canvas.DrawRect(ToSK(layout.ProgressFill(hud.Progress)), _fill);
        _fill.Color = ProgressHeadColor;
        canvas.DrawRect(ToSK(layout.ProgressHead(hud.Progress)), _fill);

        // 暂停按钮
        _fill.Color = TextColor;
        canvas.DrawRect(ToSK(layout.PauseLeftBar), _fill);
        canvas.DrawRect(ToSK(layout.PauseRightBar), _fill);

        // 分数 / 连击: 数值不变就不重新格式化
        if (hud.Score != _scoreValue)
        {
            _scoreValue = hud.Score;
            _scoreText = GameHud.FormatScore(hud.Score);
        }
        DrawText(canvas, _score, _scoreText, layout.Score, TextAlign.Right);

        if (GameHud.ShowsCombo(hud.Combo))
        {
            if (hud.Combo != _comboValue)
            {
                _comboValue = hud.Combo;
                _comboText = hud.Combo.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            DrawText(canvas, _combo, _comboText, layout.Combo, TextAlign.Center);
            DrawText(canvas, _comboLabel, GameHud.ComboLabel, layout.ComboLabel, TextAlign.Center);
        }

        DrawText(canvas, _songName, hud.SongName, layout.SongName, TextAlign.Left);
        DrawText(canvas, _level, hud.LevelText, layout.Level, TextAlign.Right);
        canvas.Restore();
    }

    private enum TextAlign { Left, Center, Right }

    private void DrawText(SKCanvas canvas, HudText cache, string text, HudTextSlot slot, TextAlign align)
    {
        if (string.IsNullOrEmpty(text)) return;
        cache.Update(text, (float)slot.Size, (float)slot.MaxWidth);
        if (cache.Blob is not { } blob) return;
        float x = align switch
        {
            TextAlign.Left => (float)slot.X,
            TextAlign.Center => (float)slot.X - cache.Width / 2,
            _ => (float)slot.X - cache.Width,
        };
        canvas.DrawText(blob, x, (float)slot.Baseline, _text);
    }

    private static SKRect ToSK(HudRect r) => SKRect.Create((float)r.X, (float)r.Y, (float)r.Width, (float)r.Height);

    private static SKTypeface? LoadFont(string resource)
    {
        using var stream = typeof(HudPainter).Assembly.GetManifestResourceStream(resource);
        return stream is null ? null : SKTypeface.FromStream(stream);
    }

    /// <summary>
    /// 整段文字用哪个字体: Saira 全都有就用 Saira; 否则思源黑体全都有就用思源黑体;
    /// 否则用系统里能显示思源黑体所缺的第一个字的字体 (不分配: 逐个码位检查)。
    /// </summary>
    internal static SKTypeface TypefaceFor(string text)
    {
        var saira = SairaTypeface.Value;
        if (FirstMissing(saira, text) is not { } missing) return saira;
        if (CjkTypeface.Value is not { } cjk) return SKFontManager.Default.MatchCharacter(missing) ?? saira;
        if (FirstMissing(cjk, text) is not { } cjkMissing) return cjk;
        return SKFontManager.Default.MatchCharacter(cjkMissing) ?? cjk;
    }

    private static int? FirstMissing(SKTypeface typeface, string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            int cp = char.IsSurrogatePair(text, i) ? char.ConvertToUtf32(text[i], text[++i]) : text[i];
            if (cp > ' ' && typeface.GetGlyph(cp) == 0) return cp;
        }
        return null;
    }

    public void Dispose()
    {
        _fill.Dispose();
        _text.Dispose();
        _score.Dispose();
        _combo.Dispose();
        _comboLabel.Dispose();
        _songName.Dispose();
        _level.Dispose();
    }

    /// <summary>一段 HUD 文字的排版缓存: 内容、字号、最大宽度都没变就直接复用上次的字形串。</summary>
    private sealed class HudText : IDisposable
    {
        private readonly SKFont _font = new() { Subpixel = true, Edging = SKFontEdging.Antialias };
        private string? _text;
        private float _size = -1;
        private float _maxWidth = -1;

        public SKTextBlob? Blob { get; private set; }

        public float Width { get; private set; }

        public void Update(string text, float size, float maxWidth)
        {
            if (size == _size && maxWidth == _maxWidth && string.Equals(text, _text, StringComparison.Ordinal)) return;
            _text = text;
            _size = size;
            _maxWidth = maxWidth;
            _font.Typeface = TypefaceFor(text);
            _font.Size = Math.Max(1, size);
            float width = _font.MeasureText(text);
            // 太长时按比例缩小字号, 放进最大宽度
            if (maxWidth > 0 && width > maxWidth)
            {
                _font.Size = Math.Max(1, _font.Size * maxWidth / width);
                width = _font.MeasureText(text);
            }
            Width = width;
            Blob?.Dispose();
            Blob = SKTextBlob.Create(text, _font);
        }

        public void Dispose()
        {
            Blob?.Dispose();
            _font.Dispose();
        }
    }
}
