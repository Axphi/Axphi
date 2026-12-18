using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Axphi.Controls.Timeline;

/// <summary>时间线的画刷、画笔、几何与文字缓存 (全部不可变, 只创建一次)。</summary>
internal static class TimelinePalette
{
    public static readonly IBrush HeaderBg = Brush("#262626");
    public static readonly IBrush HeaderPropertyBg = Brush("#202020");
    public static readonly IBrush SelectedRowBg = Brush("#3B3F46");
    public static readonly IBrush GraphBg = Brush("#1B1B1B");
    public static readonly IBrush GraphLineRowBg = Brush("#202020");
    public static readonly IBrush GraphGroupRowBg = Brush("#242424");
    public static readonly IBrush RulerBg = Brush("#262626");
    public static readonly IBrush OutOfRange = Brush("#59000000");

    /// <summary>把 [x0, x1] 以外的部分变暗 (工作区以外)。</summary>
    public static void DimOutside(DrawingContext dc, double x0, double x1, double width, double height)
    {
        if (x0 > 0) dc.DrawRectangle(OutOfRange, null, new Rect(0, 0, Math.Min(width, x0), height));
        if (x1 < width) dc.DrawRectangle(OutOfRange, null, new Rect(Math.Max(0, x1), 0, width - Math.Max(0, x1), height));
    }
    public static readonly IBrush Text = Brush("#C8C8C8");
    public static readonly IBrush TextDim = Brush("#8A8A8A");
    public static readonly IBrush Value = Brush("#4DA3FF");
    public static readonly IBrush Accent = Brush("#4DA3FF");

    /// <summary>轨道头上开关 (假 note 等布尔属性) 的勾选框: 关时的边框, 开时的白勾 (以框的左上角为原点)。</summary>
    public static readonly IPen ToggleBoxBorder = Pen("#8A8A8A", 1);
    public static readonly IPen ToggleCheckPen = new ImmutablePen(Brushes.White, 1.8, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
    public static readonly Geometry ToggleCheck = Geometry.Parse("M 2.8,6.2 L 5.1,8.6 L 9.4,3.6");
    public static readonly IBrush AccentFaint = Brush("#264DA3FF");
    public static readonly IBrush Keyframe = Brush("#BDBDBD");
    public static readonly IBrush KeyframeSelected = Brush("#4DA3FF");
    public static readonly IBrush Twirl = Brush("#A0A0A0");
    public static readonly IBrush Folder = Brush("#C9A64B");
    public static readonly IBrush NoteTick = Brush("#E6FFFFFF");
    public static readonly IBrush AudioBar = Brush("#2E5E44");
    public static readonly IBrush CacheBar = Brush("#3FBF5A");
    public static readonly IBrush AudioBarLocked = Brush("#2A4236");
    /// <summary>音量行 (波形) 的底色: 音频条的延续, 淡一些。</summary>
    public static readonly IBrush AudioWaveBg = Brush("#99234A35");
    public static readonly IBrush AudioWaveBgLocked = Brush("#99223428");
    public static readonly IBrush Waveform = Brush("#6FD39A");
    public static readonly IBrush ErrorText = Brush("#E07070");
    public static readonly IBrush BarEdge = Brush("#59FFFFFF");
    public static readonly IBrush NoteSpan = Brush("#80E6E6E6");

    // note 行 (颜色同旧版): Tap / Hold 青色菱形, Drag 黄色, Flick 红色 (色相同预览里的 note 贴图, 按时间线的暗色调压低一点);
    // 假 note 半透明。选中为绿色加白边, 中间留一个本色的小菱形 (选中时也看得出种类); Hold 画出持续区间和尾巴把手
    public static readonly IBrush NoteDiamond = Brush("#1CCBE9");
    public static readonly IBrush NoteDiamondFake = Brush("#661CCBE9");
    public static readonly IBrush NoteDrag = Brush("#EAD84E");
    public static readonly IBrush NoteDragFake = Brush("#66EAD84E");
    public static readonly IBrush NoteFlick = Brush("#F0506A");
    public static readonly IBrush NoteFlickFake = Brush("#66F0506A");
    public static readonly IBrush NoteDiamondSelected = Brush("#28E857");

    /// <summary>note 菱形的填充色 (按打击时刻的种类; 假 note 半透明)。</summary>
    public static IBrush NoteFill(Core.Model.NoteKind kind, bool fake) => kind switch
    {
        Core.Model.NoteKind.Drag => fake ? NoteDragFake : NoteDrag,
        Core.Model.NoteKind.Flick => fake ? NoteFlickFake : NoteFlick,
        _ => fake ? NoteDiamondFake : NoteDiamond,
    };

    /// <summary>收起的簇上 "N" (叠在一起的 note 个数) 的底色和文字。</summary>
    public static readonly IBrush NoteCountBg = Brush("#D0141A22");
    public static readonly IBrush NoteCountText = Brush("#E8E8E8");
    public static readonly IBrush NoteHold = Brush("#6651B4FF");
    public static readonly IBrush NoteHoldSelected = Brush("#9951B4FF");
    public static readonly IBrush NoteHoldTail = Brush("#88FFFFFF");
    /// <summary>note 行上 "×N" (叠在一起的 note 个数) 的底色。</summary>
    public static readonly IBrush StackBadgeBg = Brush("#E0202833");
    public static readonly IBrush WorkAreaBarBg = Brush("#1E1E1E");
    public static readonly IBrush WorkArea = Brush("#5C6F8F");
    public static readonly IBrush WorkAreaHandle = Brush("#9FB4D6");
    public static readonly IBrush SpeedModeBg = Brush("#303030");
    public static readonly IBrush EditLineActiveBg = Brush("#2D5A8C");

    // 表达式: 由表达式决定的值用橙红色 (同 AE); 出错是错误 (同问题栏: 红色的错误图标 / 颜色, 见 ProblemIcon)
    public static readonly IBrush ExpressionValue = Brush("#F0704A");
    public static readonly IBrush ExpressionMarkIdle = Brush("#4A4A4A");
    public static readonly IBrush ExpressionWarning = Brush("#F2C14E");
    public static readonly IBrush ExpressionFieldBg = Brush("#141414");
    public static readonly IBrush ExpressionText = Brush("#D8C8A8");

    // 拍号点 (拍号行) 与连音等派生尺子
    public static readonly IBrush MeterMarker = Brush("#C9A64B");
    /// <summary>游标处的拍号点 (未选中时)。选中的用 <see cref="KeyframeSelected"/> 加白边。</summary>
    public static readonly IBrush MeterMarkerActive = Brush("#E8D290");
    public static readonly IBrush MeterText = Brush("#E0C878");
    public static readonly IBrush TupletBar = Brush("#99D08A3C");

    // BPM 曲线: 连接条、条上的刻度 (生成的等分尺)、中间写等分数的小牌子; 浮出小图里精确曲线 (橙) 和实际生效的阶梯 (青绿, 画在上层)
    public static readonly IBrush BpmRampBar = Brush("#7A3F8A7E");
    public static readonly IBrush BpmRampBarHot = Brush("#B04FA898");
    public static readonly IBrush BpmRampLabelBg = Brush("#F0162321");
    public static readonly IBrush BpmRampLabelText = Brush("#DDF5EF");
    public static readonly IPen BpmRampLabelPen = Pen("#6FC2B2", 1);
    public static readonly IPen BpmRampActivePen = Pen("#9FE3D5", 1);
    public static readonly IPen BpmRampTick = Pen("#A0BFE8E0", 1);
    /// <summary>尺子道里生成的等分尺 (淡色, 显示优先级最低)。</summary>
    public static readonly IBrush GeneratedRulerBar = Brush("#3A4FA898");
    public static readonly IPen GeneratedRulerTick = Pen("#7090D0C4", 1);
    public static readonly IBrush GeneratedRulerText = Brush("#A8CFC7");
    public static readonly IBrush BpmPopupBg = Brush("#F2161A1E");
    public static readonly IPen BpmPopupBorder = Pen("#6FC2B2", 1);
    public static readonly IPen BpmPopupGrid = Pen("#30FFFFFF", 1);
    public static readonly IPen BpmPopupCurve = Pen("#F0A040", 1.5);
    public static readonly IPen BpmPopupSteps = Pen("#4FE0C8", 1.6);
    public static readonly IBrush BpmPopupCurveText = Brush("#F0A040");
    public static readonly IBrush BpmPopupStepsText = Brush("#4FE0C8");
    /// <summary>BPM 为 0 的冻结 (拍子不走) 在关键帧区域和时间尺上的淡色。</summary>
    public static readonly IBrush FrozenTint = Brush("#147FB8FF");
    public static readonly IBrush TupletText = Brush("#E0A060");

    public static readonly IPen RowSeparator = Pen("#141414", 1);
    /// <summary>网格线, 按 <c>GridLine.Level</c>: 更细 / 吸附细分 / 拍 / 小节。</summary>
    public static readonly IPen[] Grid = [Pen("#212121", 1), Pen("#262626", 1), Pen("#2D2D2D", 1), Pen("#3A3A3A", 1)];
    public static readonly IPen RulerTick = Pen("#6A6A6A", 1);
    public static readonly IPen RulerTickMinor = Pen("#454545", 1);
    public static readonly IPen Playhead = Pen("#4DA3FF", 1);
    public static readonly IPen KeyframeOutline = Pen("#101010", 1);

    /// <summary>双向关键帧中间的竖缝。</summary>
    public static readonly IPen SplitSeam = Pen("#101010", 2);

    /// <summary>带表达式的关键帧: 表达式颜色的描边 (出错时换成错误的红色, 同问题栏的错误图标), 中间 (双向关键帧是对应的半边) 一个小圆点。</summary>
    public static readonly IPen KeyframeExpressionOutline = Pen("#F0704A", 1.3);
    public static readonly IPen KeyframeExpressionErrorOutline = Pen("#FF3B46", 1.5);
    public static readonly IBrush KeyframeExpressionError = Brush("#FF3B46");
    public static readonly IPen NoteSelectedOutline = Pen("#FFFFFF", 1.5);
    /// <summary>选中的 note 中间本色小菱形的描边 (画的时候缩小一半, 实际约 1 像素), 把它和绿色分开。</summary>
    public static readonly IPen NoteCoreOutline = Pen("#101010", 1.6);
    public static readonly IPen DropIndicator = Pen("#4DA3FF", 2);
    public static readonly IPen AccentPen = Pen("#4DA3FF", 1);
    public static readonly IPen DurationEnd = Pen("#80FFFFFF", 1);
    public static readonly IPen NoteTickPen = Pen("#E6FFFFFF", 1);
    public static readonly IPen WhipPen = Pen("#9A9A9A", 1.2);
    public static readonly IPen ExpressionFieldBorder = Pen("#3A3A3A", 1);
    public static readonly IPen MeterLine = Pen("#80C9A64B", 1);
    public static readonly IPen MeterSelectedOutline = Pen("#FFFFFF", 1);
    public static readonly IPen TupletTick = Pen("#B0D08A3C", 1);
    public static readonly IPen TupletEdge = Pen("#E0D08A3C", 1);
    /// <summary>派生尺子 (连音) 在关键帧区域的刻度线 / 起止线。</summary>
    public static readonly IPen TupletGrid = Pen("#40D08A3C", 1);
    public static readonly IPen TupletGridEdge = Pen("#80D08A3C", 1);

    /// <summary>
    /// 派生尺子的颜色 (按 <c>RulerColors.IndexOf</c>; 第一种同原来的连音橙色)。每种颜色一组画刷、画笔:
    /// 尺子道里的尺子 (亮: 显示尺; 暗: 被别的尺子盖住的部分、没设为显示尺的等分数)、时间尺上的刻度条和刻度,
    /// 关键帧区域里显示段的底色和刻度线 (降低饱和度、很淡, 不抢关键帧和 note 的眼)、创建尺子时的把手。
    /// </summary>
    public sealed class RulerInk(Color c)
    {
        /// <summary>关键帧区域用的颜色: 往灰色里掺一半, 饱和度降下来。</summary>
        private static readonly Color Gray = Color.FromRgb(150, 150, 150);

        public Color Color { get; } = c;
        public IBrush Solid { get; } = new ImmutableSolidColorBrush(c);
        public IBrush Strip { get; } = new ImmutableSolidColorBrush(c, 0.6);
        public IBrush Tint { get; } = new ImmutableSolidColorBrush(Mix(c, Gray, 0.5), 0.045);
        public IBrush RulerTint { get; } = new ImmutableSolidColorBrush(c, 0.13);
        public IPen Tick { get; } = new ImmutablePen(new ImmutableSolidColorBrush(c, 0.7), 1);
        public IPen Edge { get; } = new ImmutablePen(new ImmutableSolidColorBrush(c, 0.88), 1);
        public IPen Grid { get; } = new ImmutablePen(new ImmutableSolidColorBrush(Mix(c, Gray, 0.5), 0.2), 1);
        public IPen GridEdge { get; } = new ImmutablePen(new ImmutableSolidColorBrush(Mix(c, Gray, 0.4), 0.38), 1);

        /// <summary>尺子道: 亮 (显示尺) 和暗 (不是显示尺) 的线, 等分数。</summary>
        public IPen LaneLine { get; } = new ImmutablePen(new ImmutableSolidColorBrush(Mix(c, Colors.White, 0.12)), 1);
        public IPen LaneLineDim { get; } = new ImmutablePen(new ImmutableSolidColorBrush(c, 0.38), 1);
        public IBrush LaneLabel { get; } = new ImmutableSolidColorBrush(Mix(c, Colors.White, 0.25));
        public IBrush LaneLabelDim { get; } = new ImmutableSolidColorBrush(c, 0.5);

        /// <summary>尺子道: 脚落在更上面的尺子上时往上指的细线 (和箭头)。</summary>
        public IPen Helper { get; } = new ImmutablePen(new ImmutableSolidColorBrush(c, 0.7), 1);

        /// <summary>创建尺子: 把手 (像游标)、把手之间的淡底色、松开后的刻度。</summary>
        public IPen Handle { get; } = new ImmutablePen(new ImmutableSolidColorBrush(c), 1);
        public IBrush HandleFill { get; } = new ImmutableSolidColorBrush(c);
        public IBrush DraftTint { get; } = new ImmutableSolidColorBrush(c, 0.09);
        public IPen DraftTick { get; } = new ImmutablePen(new ImmutableSolidColorBrush(c, 0.63), 1);
        public IBrush DraftLabelText { get; } = new ImmutableSolidColorBrush(Mix(c, Colors.White, 0.55));

        private static Color Mix(Color a, Color b, double t) =>
            Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
    }

    private static readonly RulerInk[] RulerInks =
    [
        new(Color.Parse("#D08A3C")), new(Color.Parse("#9A7AE0")), new(Color.Parse("#E070A0")), new(Color.Parse("#7CC050")),
        new(Color.Parse("#5A9AE8")), new(Color.Parse("#D8C048")), new(Color.Parse("#E06A5A")), new(Color.Parse("#C07AD0")),
    ];

    /// <summary>派生尺子的颜色 (序号按尺子的创建顺序轮流)。</summary>
    public static RulerInk RulerColor(int index) => RulerInks[((index % RulerInks.Length) + RulerInks.Length) % RulerInks.Length];

    /// <summary>尺子道里母尺的线 (亮: 母尺是显示尺的段; 暗: 被别的尺子盖住的段)、刻度、左端的名字 (亮: 设为显示尺)。</summary>
    public static readonly IPen MotherLine = Pen("#A0A0A0", 1);
    public static readonly IPen MotherLineCovered = Pen("#4A4A4A", 1);
    public static readonly IPen MotherTick = Pen("#8A8A8A", 1);
    public static readonly IPen MotherTickMinor = Pen("#5A5A5A", 1);
    public static readonly IBrush MotherLabel = Brush("#C8C8C8");
    public static readonly IBrush MotherLabelDim = Brush("#6A6A6A");

    /// <summary>
    /// 尺子道里选中的尺子: 白色实线高亮 (垫在线下面)。受它影响的尺子: 青色的光晕 + 青色虚线 (一样醒目, 但一眼和选中的分开)。
    /// </summary>
    public static readonly IPen RulerSelectedGlow = Pen("#E6FFFFFF", 3);
    public static readonly IPen RulerAffectedHalo = Pen("#5538C8F0", 7);
    public static readonly IPen RulerAffectedGlow = new ImmutablePen(new ImmutableSolidColorBrush(Color.Parse("#F038C8F0")), 3,
        new ImmutableDashStyle([1.4, 1], 0));

    /// <summary>等着确认的删除会删掉的尺子: 红色光晕 + 红色实线 (盖过选中 / 受影响的高亮)。</summary>
    public static readonly IPen RulerDoomedHalo = Pen("#66FF4040", 8);
    public static readonly IPen RulerDoomedGlow = Pen("#F0FF5050", 3);

    /// <summary>BPM 曲线生成的等分尺在尺子道里的线和字。</summary>
    public static readonly IPen GeneratedRulerLine = Pen("#8890D0C4", 1);
    public static readonly IBrush GeneratedRulerLabel = Brush("#9090D0C4");

    /// <summary>左把手上写等分数的小牌子的底色。</summary>
    public static readonly IBrush DraftLabelBg = Brush("#F0201E1A");

    /// <summary>把手头: 左把手是向右的旗子 (┏), 右把手向左 (┓), 一眼看出哪边是起点。</summary>
    public static Geometry DraftHandleGeometry(bool left) => left ? DraftHeadLeft : DraftHeadRight;

    private static readonly Geometry DraftHeadLeft = Geometry.Parse("M -1,-8 L 6,-8 L 6,-2 L 0,3 L -1,3 Z");
    private static readonly Geometry DraftHeadRight = Geometry.Parse("M 1,-8 L -6,-8 L -6,-2 L 0,3 L 1,3 Z");

    /// <summary>AE 的标签色。</summary>
    public static readonly Color[] LabelColors =
    [
        Color.Parse("#B53838"), Color.Parse("#E4D84C"), Color.Parse("#A9CBC7"), Color.Parse("#E5BCC9"),
        Color.Parse("#A9A9CA"), Color.Parse("#E7C19E"), Color.Parse("#B3C7B3"), Color.Parse("#677DE0"),
        Color.Parse("#4AA44C"), Color.Parse("#8E2C9A"), Color.Parse("#E8920D"), Color.Parse("#7F452A"),
        Color.Parse("#F46DD6"), Color.Parse("#3DA2A5"), Color.Parse("#A89677"), Color.Parse("#1E401E"),
    ];

    private static readonly IBrush[] LabelBrushes = LabelColors.Select(c => (IBrush)new ImmutableSolidColorBrush(c)).ToArray();
    private static readonly IBrush[] LabelBarBrushes = LabelColors.Select(c => (IBrush)new ImmutableSolidColorBrush(c, 0.42)).ToArray();
    private static readonly IBrush[] LabelBarSelectedBrushes = LabelColors.Select(c => (IBrush)new ImmutableSolidColorBrush(c, 0.75)).ToArray();

    public static IBrush Label(int i) => LabelBrushes[i % LabelBrushes.Length];
    public static IBrush LabelBar(int i, bool selected) => (selected ? LabelBarSelectedBrushes : LabelBarBrushes)[i % LabelBrushes.Length];

    // 关键帧图形, 以 (0,0) 为中心, 绘制时平移
    public static readonly Geometry Diamond = Geometry.Parse("M 0,-5.5 L 5.5,0 L 0,5.5 L -5.5,0 Z");
    public static readonly Geometry HoldSquare = Geometry.Parse("M -4.5,-4.5 L 4.5,-4.5 L 4.5,4.5 L -4.5,4.5 Z");
    /// <summary>
    /// 缓动 (贝塞尔 / 特殊缓动) 关键帧: 上下两个梯形在平的腰部连成一体的沙漏 (一个闭合图形, 腰部没有分界线);
    /// 宽度同菱形和方块。双向关键帧用同一个图形, 中间的竖缝把它分成左右两半 (进入 / 离开)。
    /// </summary>
    public static readonly Geometry Hourglass = Geometry.Parse("M -5,-5.5 L 5,-5.5 L 2,0 L 5,5.5 L -5,5.5 L -2,0 Z");
    public static readonly Geometry TwirlCollapsed = Geometry.Parse("M 0,-4 L 5,0 L 0,4 Z");
    public static readonly Geometry TwirlExpanded = Geometry.Parse("M -4,-2 L 4,-2 L 0,3 Z");
    public static readonly Geometry NavPrev = Geometry.Parse("M 3,-4 L -3,0 L 3,4 Z");
    public static readonly Geometry NavNext = Geometry.Parse("M -3,-4 L 3,0 L -3,4 Z");
    public static readonly Geometry NavDiamond = Geometry.Parse("M 0,-4.5 L 4.5,0 L 0,4.5 L -4.5,0 Z");
    public static readonly Geometry FolderIcon = Geometry.Parse("M -6,-4 L -2,-4 L -1,-2.5 L 6,-2.5 L 6,4.5 L -6,4.5 Z");
    /// <summary>锁 (闭合)。</summary>
    public static readonly Geometry LockClosed = Geometry.Parse("M -4,-1 L 4,-1 L 4,5 L -4,5 Z M -2.5,-1 L -2.5,-3 A 2.5,2.5 0 0 1 2.5,-3 L 2.5,-1 L 1.5,-1 L 1.5,-3 A 1.5,1.5 0 0 0 -1.5,-3 L -1.5,-1 Z");
    public static readonly Geometry LockOpen = Geometry.Parse("M -4,-1 L 4,-1 L 4,5 L -4,5 Z M -2.5,-1 L -2.5,-3 A 2.5,2.5 0 0 1 2.5,-3 L 2.5,-2 L 1.5,-2 L 1.5,-3 A 1.5,1.5 0 0 0 -1.5,-3 L -1.5,-1 Z");
    /// <summary>铅笔 (判定线行的"编辑判定线"按钮)。</summary>
    public static readonly Geometry Pencil = Geometry.Parse("M -5,5 L -4.2,1.6 L 2.2,-4.8 L 4.8,-2.2 L -1.6,4.2 Z M 3,-5.6 L 3.8,-6.4 L 6.4,-3.8 L 5.6,-3 Z");
    /// <summary>拍号点标记 (向下的小旗)。</summary>
    public static readonly Geometry MeterFlag = Geometry.Parse("M 0,-7 L 6,-7 L 6,-1 L 0,3 Z");
    public static readonly Geometry PlayheadHead = Geometry.Parse("M -6,0 L 6,0 L 6,7 L 0,12 L -6,7 Z");

    private static readonly Typeface UiTypeface = new(FontFamily.Default);
    private static readonly Typeface CodeTypeface = new(new FontFamily("Cascadia Mono, Consolas, Menlo, monospace"));
    private static readonly Dictionary<(string, double, IBrush), FormattedText> TextCache = new();
    private static readonly Dictionary<(string, IBrush), FormattedText> CodeTextCache = new();

    /// <summary>等宽字体的文字 (表达式), 同样缓存。</summary>
    public static FormattedText CodeTextOf(string text, IBrush brush)
    {
        var key = (text, brush);
        if (CodeTextCache.TryGetValue(key, out var ft)) return ft;
        if (CodeTextCache.Count > 1000) CodeTextCache.Clear();
        ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, CodeTypeface, 12, brush);
        CodeTextCache[key] = ft;
        return ft;
    }

    /// <summary>缓存排好版的文字 (时间线每帧都画大量相同的文字)。</summary>
    public static FormattedText TextOf(string text, IBrush brush, double size = 12)
    {
        var key = (text, size, brush);
        if (TextCache.TryGetValue(key, out var ft)) return ft;
        if (TextCache.Count > 4000) TextCache.Clear();
        ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, UiTypeface, size, brush);
        TextCache[key] = ft;
        return ft;
    }

    public static void DrawTextClipped(DrawingContext dc, FormattedText ft, double x, double centerY, double maxRight)
    {
        if (x >= maxRight) return;
        var origin = new Point(x, Math.Round(centerY - ft.Height / 2));
        if (x + ft.Width <= maxRight)
        {
            dc.DrawText(ft, origin);
            return;
        }
        using (dc.PushClip(new Rect(x, centerY - ft.Height, maxRight - x, ft.Height * 2)))
            dc.DrawText(ft, origin);
    }

    /// <summary>
    /// 关键帧表达式的小圆点: 普通关键帧在中心; 双向关键帧画在带表达式的那半边 (左 = 进入值, 右 = 离开值)。
    /// <paramref name="halfOffset"/> 是半边圆点离中心的距离。
    /// </summary>
    public static void DrawExpressionDots(DrawingContext dc, Axphi.Core.Animation.IKeyframe k, bool error, double x, double y, double halfOffset,
        double radius = 1.7)
    {
        var brush = error ? KeyframeExpressionError : ExpressionValue;
        if (!k.IsSplit)
        {
            if (k.ValueExpression is not null) dc.DrawEllipse(brush, null, new Point(x, y), radius, radius);
            return;
        }
        if (k.InValueExpression is not null) dc.DrawEllipse(brush, null, new Point(x - halfOffset, y), radius, radius);
        if (k.ValueExpression is not null) dc.DrawEllipse(brush, null, new Point(x + halfOffset, y), radius, radius);
    }

    public static void DrawAt(DrawingContext dc, Geometry g, IBrush? fill, IPen? pen, double x, double y)
    {
        using (dc.PushTransform(Matrix.CreateTranslation(x, y)))
            dc.DrawGeometry(fill, pen, g);
    }

    private static ImmutableSolidColorBrush Brush(string hex) => new(Color.Parse(hex));
    private static ImmutablePen Pen(string hex, double thickness) => new(Brush(hex), thickness);
}
