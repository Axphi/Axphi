using System.Globalization;

namespace Axphi.Core.Scene;

/// <summary>
/// 游戏界面 (HUD) 叠加层的纯计算: 进度条、全 Perfect 时的分数与连击、文本格式。布局见 <see cref="GameHudLayout"/>。
/// <para>编辑器里没有真正的判定: 分数与连击按"到当前时刻为止的 note 全部 Perfect"计算。</para>
/// </summary>
public static class GameHud
{
    /// <summary>满分 (所有 note Perfect 且全连)。</summary>
    public const int MaxScore = 1_000_000;

    /// <summary>连击数达到这个值才显示 (游戏里 1、2 连击不显示)。</summary>
    public const int ComboThreshold = 3;

    /// <summary>连击数下方的文字。</summary>
    public const string ComboLabel = "COMBO";

    /// <summary>
    /// 进度条的进度 (0~1): 当前时间 / 合成总长度 (同旧版: 旧版用谱面总长度, 不是音频长度)。
    /// </summary>
    public static double Progress(double timeMs, double durationMs) =>
        durationMs > 0 && double.IsFinite(timeMs) ? Math.Clamp(timeMs / durationMs, 0, 1) : 0;

    /// <summary>
    /// Phigros 的计分: 900000 × (Perfect + 0.65 × Good) / 总数 + 100000 × 最大连击 / 总数, 四舍五入取整。
    /// 全部 Perfect 时固定为 <see cref="MaxScore"/> (避免浮点误差差 1 分)。
    /// </summary>
    public static int Score(int perfect, int good, int maxCombo, int total)
    {
        if (total <= 0) return 0;
        if (perfect >= total) return MaxScore;
        double s = 900_000.0 * (perfect + 0.65 * good) / total + 100_000.0 * maxCombo / total;
        return (int)Math.Clamp(Math.Round(s, MidpointRounding.AwayFromZero), 0, MaxScore);
    }

    /// <summary>到当前时刻已判定 <paramref name="judged"/> 个 note 且全部 Perfect (连击 = 已判定数) 时的分数。</summary>
    public static int AllPerfectScore(int judged, int total) =>
        Score(Math.Clamp(judged, 0, Math.Max(total, 0)), 0, Math.Clamp(judged, 0, Math.Max(total, 0)), total);

    /// <summary>分数显示: 7 位, 不足补 0 (如 0123456)。</summary>
    public static string FormatScore(int score) => Math.Max(score, 0).ToString("D7", CultureInfo.InvariantCulture);

    /// <summary>连击数是否显示。</summary>
    public static bool ShowsCombo(int combo) => combo >= ComboThreshold;

    /// <summary>
    /// 右下角的难度与等级, 如 "IN Lv.15"。等级显示定数的整数部分 (游戏里显示整数等级); 没有定数 (≤ 0) 时显示 "?"。
    /// </summary>
    public static string LevelText(string? difficulty, double level)
    {
        string lv = double.IsFinite(level) && level > 0
            ? Math.Floor(level).ToString("0", CultureInfo.InvariantCulture)
            : "?";
        string d = difficulty?.Trim() ?? string.Empty;
        return d.Length == 0 ? $"Lv.{lv}" : $"{d} Lv.{lv}";
    }
}

/// <summary>HUD 上的一个矩形 (像素)。</summary>
public readonly record struct HudRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
}

/// <summary>HUD 文本的位置: <see cref="X"/> 按对齐方式解释 (左对齐为左边缘, 居中为中线, 右对齐为右边缘), <see cref="Baseline"/> 为基线。</summary>
public readonly record struct HudTextSlot(double X, double Baseline, double Size, double MaxWidth);

/// <summary>
/// HUD 布局: 由画面 (16:9) 在屏幕上的矩形算出各元素的位置与字号, 全部随画面大小缩放, 与视口无关。
/// <para>数值以 1920×1080 的画面为参照 (下面的常量都是该画面下的像素), 按画面高度等比缩放;
/// 进度条的高度、头部宽度和头部的位置算法与旧版 (WPF) 一致。</para>
/// </summary>
public readonly record struct GameHudLayout
{
    /// <summary>参照画面高度。</summary>
    public const double ReferenceHeight = 1080;

    // 进度条 (旧版: 高 = 画面高 / 90, 头宽 = 画面高 / 360)
    public const double ProgressHeightRef = 12;
    public const double ProgressHeadWidthRef = 3;

    // 暂停按钮: 两条竖条
    public const double PauseLeftRef = 36;
    public const double PauseTopRef = 38;
    public const double PauseBarWidthRef = 14;
    public const double PauseBarHeightRef = 46;
    public const double PauseGapRef = 14;

    /// <summary>左右边距 (分数、曲名、难度)。</summary>
    public const double MarginRef = 38;

    public const double ScoreSizeRef = 56;
    public const double ScoreBaselineRef = 80;

    public const double ComboSizeRef = 72;
    public const double ComboBaselineRef = 80;
    public const double ComboLabelSizeRef = 30;
    public const double ComboLabelBaselineRef = 116;

    public const double InfoSizeRef = 38;
    /// <summary>曲名、难度的基线到画面底边的距离。</summary>
    public const double InfoBaselineFromBottomRef = 36;

    public static GameHudLayout For(double x, double y, double width, double height)
    {
        double k = height / ReferenceHeight;
        double margin = MarginRef * k;
        // 曲名、难度各占半边, 太长时缩小字号
        double infoMax = Math.Max(0, width / 2 - 2 * margin);
        double barW = PauseBarWidthRef * k, barH = PauseBarHeightRef * k;
        double pauseX = x + PauseLeftRef * k, pauseY = y + PauseTopRef * k;
        return new GameHudLayout
        {
            Frame = new HudRect(x, y, width, height),
            ProgressHeight = ProgressHeightRef * k,
            ProgressHeadWidth = ProgressHeadWidthRef * k,
            PauseLeftBar = new HudRect(pauseX, pauseY, barW, barH),
            PauseRightBar = new HudRect(pauseX + barW + PauseGapRef * k, pauseY, barW, barH),
            Score = new HudTextSlot(x + width - margin, y + ScoreBaselineRef * k, ScoreSizeRef * k, width / 2 - margin),
            Combo = new HudTextSlot(x + width / 2, y + ComboBaselineRef * k, ComboSizeRef * k, width / 3),
            ComboLabel = new HudTextSlot(x + width / 2, y + ComboLabelBaselineRef * k, ComboLabelSizeRef * k, width / 3),
            SongName = new HudTextSlot(x + margin, y + height - InfoBaselineFromBottomRef * k, InfoSizeRef * k, infoMax),
            Level = new HudTextSlot(x + width - margin, y + height - InfoBaselineFromBottomRef * k, InfoSizeRef * k, infoMax),
        };
    }

    /// <summary>画面在屏幕上的矩形。</summary>
    public HudRect Frame { get; init; }

    public double ProgressHeight { get; init; }

    public double ProgressHeadWidth { get; init; }

    public HudRect PauseLeftBar { get; init; }

    public HudRect PauseRightBar { get; init; }

    /// <summary>右上角分数 (右对齐)。</summary>
    public HudTextSlot Score { get; init; }

    /// <summary>上方正中的连击数 (居中)。</summary>
    public HudTextSlot Combo { get; init; }

    /// <summary>连击数下方的 "COMBO" (居中)。</summary>
    public HudTextSlot ComboLabel { get; init; }

    /// <summary>左下角曲名 (左对齐)。</summary>
    public HudTextSlot SongName { get; init; }

    /// <summary>右下角难度与等级 (右对齐)。</summary>
    public HudTextSlot Level { get; init; }

    /// <summary>进度条已播放部分: 从画面左边缘到 进度 × 画面宽。</summary>
    public HudRect ProgressFill(double progress)
    {
        double p = Math.Clamp(progress, 0, 1);
        return new HudRect(Frame.X, Frame.Y, Frame.Width * p, ProgressHeight);
    }

    /// <summary>
    /// 进度条的亮头 (旧版算法): 头的右边缘 = 进度 × (画面宽 + 头宽), 即旧版的 进度像素 × 1923/1920 (1080p 下头宽 3 像素)。
    /// 这样进度 0 时头正好藏在画面左边外, 进度 1 时正好移出右边, 头尾都不会露出半截。
    /// </summary>
    public HudRect ProgressHead(double progress)
    {
        double p = Math.Clamp(progress, 0, 1);
        double right = p * (Frame.Width + ProgressHeadWidth);
        return new HudRect(Frame.X + right - ProgressHeadWidth, Frame.Y, ProgressHeadWidth, ProgressHeight);
    }
}

/// <summary>某一时刻 HUD 要显示的内容 (由视图模型算好交给渲染器)。</summary>
/// <param name="Progress">进度 0~1。</param>
/// <param name="Score">分数 (0 ~ 1000000)。</param>
/// <param name="Combo">连击数 (低于 <see cref="GameHud.ComboThreshold"/> 时不显示)。</param>
/// <param name="SongName">曲名。</param>
/// <param name="LevelText">难度与等级, 如 "IN Lv.15"。</param>
public sealed record GameHudState(double Progress, int Score, int Combo, string SongName, string LevelText);
