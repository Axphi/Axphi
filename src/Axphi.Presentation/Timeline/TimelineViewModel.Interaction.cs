using Axphi.Core.Timing;
using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.Model;
using Axphi.Presentation.Input;
using Axphi.Presentation.Timeline.Gestures;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.Timeline;

[Flags]
public enum InputModifiers
{
    None = 0,
    Shift = 1,
    Ctrl = 2,
    Alt = 4,
}

public enum PointerButton
{
    Left,
    Right,
    Middle,
}

public enum HeaderZone
{
    None,
    Twirl,
    Name,
    KeyframePrev,
    KeyframeToggle,
    KeyframeNext,
    Value0,
    Value1,
    /// <summary>属性行 (游标在双向关键帧上): 进入值的第一个分量。</summary>
    InValue0,
    /// <summary>属性行 (游标在双向关键帧上): 进入值的第二个分量 (Vec2)。</summary>
    InValue1,
    /// <summary>音频行: 锁定开关。</summary>
    AudioLock,
    /// <summary>音频行: 偏移数值。</summary>
    AudioOffset,
    /// <summary>音量行 (音频展开后): 音量数值。</summary>
    AudioVolume,
    /// <summary>判定线行: 父级关联器 (拖到另一条判定线上设为父级)。</summary>
    ParentWhip,
    /// <summary>判定线行: 父级下拉。</summary>
    ParentMenu,
    /// <summary>判定线行: "编辑判定线" 按钮 (打开判定线编辑区, 在里面放 note)。</summary>
    EditLine,
    /// <summary>速度属性行: 流速模式 (积分/实时) 切换。</summary>
    SpeedMode,
    /// <summary>速度属性行 (实时模式): Hold 尾部 (不变/变化) 切换, 在流速模式按钮左边。</summary>
    HoldTail,
    /// <summary>note 的锚点属性行: 锚点模式 (自身/落点/线中心) 切换。</summary>
    NoteAnchorMode,
    /// <summary>属性行: 表达式按钮 ("=", 没有表达式时添加, 有时启用/停用)。</summary>
    ExpressionToggle,
    /// <summary>表达式行: 启用开关。</summary>
    ExpressionEnable,
}

public readonly record struct HeaderHit(TimelineRow? Row, HeaderZone Zone);

/// <summary>
/// 轨道头上的一个数值 (属性值的一个分量、进入值、音频偏移 / 音量、拍号): 数字和暗色的单位符号,
/// 画在框 [<see cref="X"/>, <see cref="X"/> + <see cref="Width"/>) 里 (靠左, 或靠右 = 进入值), 超出 <see cref="MaxRight"/> 的部分裁掉。
/// 视图按它绘制, 命中测试只认文字本身 (见 <see cref="TimelineViewModel.ValueHitRange"/>)。
/// <see cref="IsExpression"/>: 这个值来自关键帧表达式 (游标在带表达式的关键帧上), 用表达式的颜色画。
/// <see cref="Toggle"/>: 开关 (布尔属性, 如假 note) 的当前值: 文字左边画一个勾选框 (宽 <see cref="ToggleBoxWidth"/>), 单击切换; 不是开关时为 null。
/// </summary>
public readonly record struct HeaderValueSlot(HeaderZone Zone, string Number, string Unit, double X, double Width, double MaxRight,
    bool AlignRight, double FontSize, bool IsExpression = false, bool? Toggle = null)
{
    /// <summary>开关的勾选框占的宽度 (框在 <see cref="X"/> 左边这么宽的地方)。</summary>
    public const double ToggleBoxWidth = 16;

    /// <summary>文字的左边缘 (<paramref name="textWidth"/> 为数字 + 单位的总宽)。</summary>
    public double TextX(double textWidth) => AlignRight ? Math.Max(X, X + Width - 3 - textWidth) : X;
}

/// <summary>轨道头各列的位置 (视图按同样的布局绘制)。</summary>
public readonly record struct HeaderLayout(double Width)
{
    public double TwirlX(int depth) => 6 + depth * TimelineViewModel.IndentWidth;
    public double LabelX(int depth) => TwirlX(depth) + 14;
    public double NameX(int depth) => TwirlX(depth) + 32;
    public double NavX => Width - 196;
    public const double NavButtonWidth = 16;
    public double ValueX => Width - 140;
    public double ValueWidth => 134;

    /// <summary>判定线行的父级关联器 (螺旋图标) 左边缘。</summary>
    public double ParentWhipX => ValueX - 22;

    /// <summary>判定线行的"编辑判定线"按钮左边缘 (在父级关联器左边)。</summary>
    public double EditLineX => ParentWhipX - 22;
    public const double EditLineWidth = 18;

    /// <summary>速度属性行的流速模式按钮。</summary>
    public double SpeedModeX => NavX - 40;
    public const double SpeedModeWidth = 36;

    /// <summary>速度属性行 (实时模式) 的 Hold 尾部按钮, 紧挨在流速模式按钮左边。</summary>
    public double HoldTailX => SpeedModeX - 2 - HoldTailWidth;
    public const double HoldTailWidth = 34;

    public (double X, double Width) ValueComponent(int index, int count) =>
        count <= 1 ? (ValueX, ValueWidth) : (ValueX + index * ValueWidth / 2, ValueWidth / 2);

    /// <summary>双向关键帧的数值区中间 "→" 的宽度。</summary>
    public const double SplitArrowWidth = 14;

    /// <summary>"→" 的左边缘。</summary>
    public double SplitArrowX => ValueX + (ValueWidth - SplitArrowWidth) / 2;

    /// <summary>
    /// 游标在双向关键帧上时的数值框: 左半边是进入值, 中间 "→", 右半边是离开值; Vec2 每边再分成两个分量。
    /// </summary>
    public (double X, double Width) SplitValueComponent(bool inValue, int index, int count)
    {
        double half = (ValueWidth - SplitArrowWidth) / 2;
        double x = inValue ? ValueX : SplitArrowX + SplitArrowWidth;
        return count <= 1 ? (x, half) : (x + index * half / 2, half / 2);
    }
}

/// <summary>拖放目标: 放进 <see cref="Parent"/> 的第 <see cref="Index"/> 个位置; 指示线画在 <see cref="IndicatorY"/> (内容坐标)。</summary>
public sealed record DropTarget(LineGroup Parent, int Index, double IndicatorY, int Depth, GroupRow? IntoGroup);

/// <summary>右键菜单项。<see cref="Execute"/> 和 <see cref="Children"/> 都为 null 表示分隔线; 有 <see cref="Children"/> 的是子菜单。</summary>
public sealed record TimelineAction(string Header, Action? Execute, bool IsEnabled = true, bool IsChecked = false,
    IReadOnlyList<TimelineAction>? Children = null)
{
    public static TimelineAction Separator { get; } = new("-", null);

    public bool IsSeparator => Execute is null && Children is null;

    public static TimelineAction Submenu(string header, IReadOnlyList<TimelineAction> children, bool isEnabled = true) =>
        new(header, null, isEnabled && children.Count > 0, Children: children);
}

public sealed partial class TimelineViewModel
{
    /// <summary>
    /// 当前的指针手势 (每种拖动一个类, 见 <see cref="TimelineGesture"/>): 按下时开始, 松开时结束;
    /// Esc、失去指针捕获走 <see cref="CancelInteraction"/> (回滚), 换了工程走 <see cref="AbandonInteraction"/>。结束后重画。
    /// </summary>
    private readonly GestureSlot<TimelineGesture> _gestures;

    /// <summary>当前的指针手势 (没有时为 null)。</summary>
    internal TimelineGesture? Gesture => _gestures.Current;

    /// <summary>开始一个手势 (还有没结束的先取消)。</summary>
    private void StartGesture(TimelineGesture gesture)
    {
        // 别的操作: 取消等着确认的删除尺子
        RulerService.CancelDelete();
        _gestures.Start(gesture);
    }

    /// <summary>当前手势接收 <paramref name="surface"/> 来的移动、松开时返回它。</summary>
    private TimelineGesture? GestureOn(TimelineSurface surface) =>
        Gesture is { } g && (g.Surface & surface) != 0 ? g : null;

    /// <summary>正在 (或准备) 拖动表头的数值 (属性值、音频偏移/音量): 视图据此让光标在屏幕边缘回环。</summary>
    public bool IsHeaderScrubbing => Gesture is { IsHeaderScrub: true };

    public HeaderLayout Layout => new(HeaderWidth);

    /// <summary>
    /// 量文字宽度 (文字, 字号) → 像素。视图设成和绘制相同的字体; 默认按每个字符 0.6 个字号估算 (测试用)。
    /// 轨道头的数值只在文字本身上可以拖动 / 点击, 所以命中测试要知道文字有多宽。
    /// </summary>
    public Func<string, double, double> MeasureText { get; set; } = static (text, size) => text.Length * size * 0.6;

    /// <summary>数字和单位符号之间的空隙。</summary>
    public const double UnitGap = 1;

    /// <summary>数值命中区在文字两边多出的宽度。</summary>
    public const double ValueHitPadding = 3;

    /// <summary>数值命中区的最小宽度 (一位数也好抓)。</summary>
    public const double MinValueHitWidth = 18;

    /// <summary>数字 + 单位符号的总宽。</summary>
    public double ValueTextWidth(string number, string unit, double fontSize) =>
        MeasureText(number, fontSize) + (unit.Length > 0 ? UnitGap + MeasureText(unit, fontSize) : 0);

    /// <summary>数值的命中范围 [From, To): 文字左右各多 <see cref="ValueHitPadding"/>, 至少 <see cref="MinValueHitWidth"/>, 不超出所在的框。</summary>
    public (double From, double To) ValueHitRange(HeaderValueSlot slot)
    {
        double w = ValueTextWidth(slot.Number, slot.Unit, slot.FontSize);
        double left = slot.TextX(w);
        double visible = Math.Min(w, Math.Max(0, slot.MaxRight - left));
        double hw = Math.Max(visible + 2 * ValueHitPadding, MinValueHitWidth);
        double from = slot.AlignRight ? left + visible + ValueHitPadding - hw : left - ValueHitPadding;
        double to = from + hw;
        // 开关: 左边的勾选框也算
        double minFrom = slot.X - ValueHitPadding - (slot.Toggle is null ? 0 : HeaderValueSlot.ToggleBoxWidth);
        if (slot.Toggle is not null) from = minFrom;
        return (Math.Max(from, minFrom), Math.Min(to, slot.X + slot.Width));
    }

    /// <summary>
    /// 一行轨道头上的数值 (绘制和命中测试共用): 属性行每个分量一个 (游标在双向关键帧上时进入值、离开值各一组),
    /// 音频行是偏移, 音量行是音量, 拍号行是游标处的拍号。其他行没有。
    /// </summary>
    public IReadOnlyList<HeaderValueSlot> ValueSlots(TimelineRow row)
    {
        var l = Layout;
        double end = HeaderWidth - 4;
        switch (row)
        {
            case AudioRow:
                return [new(HeaderZone.AudioOffset, (Audio.OffsetMs >= 0 ? "+" : "") + TimeFormat.Number(Audio.OffsetMs), " ms",
                    l.ValueX, l.ValueWidth, end, false, 12)];
            case AudioVolumeRow:
                return [new(HeaderZone.AudioVolume, TimeFormat.Number(Math.Round(Audio.Volume * 100)), "%", l.ValueX, l.ValueWidth, end, false, 12)];
            case MeterRow:
                return [new(HeaderZone.Value0, SignatureAtPlayhead.ToString(), "", l.ValueX, l.ValueWidth, end, false, 12)];
            case PropertyRow p:
            {
                var display = DisplayOf(p);
                string sym = ValueFormat.Symbol(display.Unit);
                int comps = ValueFormat.ScrubComponents(p.Property.ValueType);
                var slots = new List<HeaderValueSlot>(4);
                if (SplitKeyframeAtPlayhead(p) is { BoxedInValue: { } inValue } split)
                {
                    // "进入值 → 离开值": 进入值靠右、离开值靠左, 贴着中间的箭头; Vec2 字号小一点以免挤不下
                    // 带表达式的值槽显示表达式在游标处的结果
                    int n = Math.Max(1, comps);
                    double size = n == 2 ? 11 : 12;
                    for (int side = 0; side < 2; side++)
                    {
                        bool isIn = side == 0;
                        bool expr = split.ExpressionOf(isIn) is not null;
                        var value = expr
                            ? PropertyRules.Effective(p.Property, Chart.IsIllegalMode, p.Property.EvaluateSlotBoxed(split, isIn, Playhead.Ms, Rulers))
                            : isIn ? inValue : split.BoxedValue;
                        for (int i = 0; i < n; i++)
                        {
                            var (x, w) = l.SplitValueComponent(isIn, i, n);
                            var zone = isIn ? (i == 0 ? HeaderZone.InValue0 : HeaderZone.InValue1) : (i == 0 ? HeaderZone.Value0 : HeaderZone.Value1);
                            slots.Add(new(zone, ValueFormat.Number(ValueFormat.Component(value, i), display, i), sym, x, w, x + w - 3, isIn, size, expr));
                        }
                    }
                    return slots;
                }
                var current = CurrentValue(p);
                bool onExpression = ExpressionKeyframeAtPlayhead(p) is not null;
                if (comps == 2)
                {
                    for (int i = 0; i < 2; i++)
                    {
                        var (x, w) = l.ValueComponent(i, 2);
                        slots.Add(new(i == 0 ? HeaderZone.Value0 : HeaderZone.Value1, ValueFormat.Number(ValueFormat.Component(current, i), display, i), sym,
                            x, w, x + w - 4, false, 12, onExpression));
                    }
                }
                else if (comps == 1)
                    slots.Add(new(HeaderZone.Value0, ValueFormat.Number((double)current, display), sym, l.ValueX, l.ValueWidth, end, false, 12, onExpression));
                else if (current is bool on)
                    // 开关 (假 note 等): 勾选框 + 开 / 关, 单击切换
                    slots.Add(new(HeaderZone.Value0, ValueFormat.Format(on), "", l.ValueX + HeaderValueSlot.ToggleBoxWidth,
                        l.ValueWidth - HeaderValueSlot.ToggleBoxWidth, end, false, 12, onExpression, Toggle: on));
                else
                    slots.Add(new(HeaderZone.Value0, ValueFormat.Format(current), "", l.ValueX, l.ValueWidth, end, false, 12));
                return slots;
            }
            default:
                return [];
        }
    }

    /// <summary>落在哪个数值的文字上 (没有返回 <see cref="HeaderZone.None"/>)。</summary>
    private HeaderZone HitValue(TimelineRow row, double x)
    {
        foreach (var slot in ValueSlots(row))
        {
            var (from, to) = ValueHitRange(slot);
            if (x >= from && x < to) return slot.Zone;
        }
        return HeaderZone.None;
    }

    /// <summary>拖动图层时的放置位置 (null 表示无效位置)。</summary>
    public DropTarget? CurrentDrop => (Gesture as RowDragGesture)?.Drop;

    /// <summary>
    /// 框选矩形 (视图坐标)。同 AE: 起点固定在内容坐标 (时刻 + 内容 y) 上, 另一角跟着指针;
    /// 框选中滚动 (滚轮、自动滚动、缩放) 时框随内容伸缩, 画出来的框始终就是选中的范围。
    /// </summary>
    public (double X0, double Y0, double X1, double Y1)? Marquee => (Gesture as MarqueeGesture)?.Rect;

    /// <summary>框选时关键帧图形的半径 (像素): 框碰到菱形就选中, 与画出来的样子一致。</summary>
    public const double MarqueeKeyframeReach = 5;

    /// <summary>正在拖动 (Esc 取消它; 播放时时间轴不跟着滚动, 与时间无关的纵向拖动除外; 不显示悬停提示)。</summary>
    public bool IsInteracting => Gesture is { IsInteraction: true };

    /// <summary>拖动 BPM 关键帧中, 而且是冻结网格的方式: 时间线按拖动开始时的 BPM 画和换算 (网格不动)。</summary>
    public bool IsTempoFrozen => Grid.HasSnapshot;

    /// <summary>
    /// 实时 A (实验功能, 见 <see cref="TempoDragMode.PointerFollowsKeyframe"/>): 上一次移动后要把鼠标横向移动多少像素 (移到被拖的关键帧上);
    /// 取出后清零。视图在每次 <see cref="GraphPointerMoved"/> 之后取, 不为 0 时移动系统光标 (不能移动光标的系统上忽略, 下一次移动照常按鼠标处计算)。
    /// </summary>
    public double TakePointerCorrection() => (Gesture as KeyframeDragGesture)?.TakePointerCorrection() ?? 0;

    internal void RequestAudioValueEdit(HeaderZone zone) => Host?.EditAudioValue(zone);

    /// <summary>请求视图在属性行的数值 (第 <paramref name="component"/> 个分量, -1 表示整个值) 上显示输入框。</summary>
    internal void RequestValueEdit(PropertyRow row, int component) => Host?.EditValue(row, component);

    /// <summary>请求视图在游标处双向关键帧的进入值上显示输入框。</summary>
    internal void RequestInValueEdit(PropertyRow row, int component) => Host?.EditInValue(row, component);

    /// <summary>请求视图在判定线行的父级列弹出父级菜单。</summary>
    internal void RequestParentMenu(LineRow row) => Host?.ShowParentMenu(row);

    // ================= 轨道头 =================

    public HeaderHit HitTestHeader(double x, double y)
    {
        var row = RowAtY(y);
        if (row is null) return new(null, HeaderZone.None);
        var l = Layout;
        double tx = l.TwirlX(row.Depth);
        if (row.CanExpand && x >= tx - 2 && x < tx + 14) return new(row, HeaderZone.Twirl);
        if (row is AudioRow)
        {
            double lockX = l.NavX + HeaderLayout.NavButtonWidth;
            if (x >= lockX && x < lockX + HeaderLayout.NavButtonWidth) return new(row, HeaderZone.AudioLock);
            return new(row, Audio.IsLocked ? HeaderZone.None : HitValue(row, x));
        }
        if (row is AudioVolumeRow)
        {
            // 音量在行的第一行 (下面是波形)
            bool firstLine = y + ScrollY - row.Top < RowHeight;
            return new(row, firstLine ? HitValue(row, x) : HeaderZone.None);
        }
        if (row is LineRow)
        {
            if (x >= l.EditLineX && x < l.EditLineX + HeaderLayout.EditLineWidth) return new(row, HeaderZone.EditLine);
            if (x >= l.ParentWhipX && x < l.ParentWhipX + HeaderLayout.NavButtonWidth) return new(row, HeaderZone.ParentWhip);
            if (x >= l.ValueX && x < l.ValueX + l.ValueWidth) return new(row, HeaderZone.ParentMenu);
            return new(row, HeaderZone.Name);
        }
        if (row is MeterRow)
        {
            for (int i = 0; i < 3; i++)
            {
                double bx = l.NavX + i * HeaderLayout.NavButtonWidth;
                if (x >= bx && x < bx + HeaderLayout.NavButtonWidth)
                    return new(row, i switch { 0 => HeaderZone.KeyframePrev, 1 => HeaderZone.KeyframeToggle, _ => HeaderZone.KeyframeNext });
            }
            return new(row, HitValue(row, x));
        }
        if (row is ExpressionRow)
        {
            if (x >= tx - 2 && x < tx + 14) return new(row, HeaderZone.ExpressionEnable);
            return new(row, HeaderZone.Name);
        }
        if (row is PropertyRow p)
        {
            if (p.ExpressionTarget is not null && x >= tx - 2 && x < tx + 12) return new(row, HeaderZone.ExpressionToggle);
            var switches = HeaderSwitches(p);
            foreach (var s in switches)
                if (x >= s.X && x < s.X + s.Width) return new(row, s.Zone);
            for (int i = 0; i < 3; i++)
            {
                double bx = l.NavX + i * HeaderLayout.NavButtonWidth;
                if (x >= bx && x < bx + HeaderLayout.NavButtonWidth)
                    return new(row, i switch { 0 => HeaderZone.KeyframePrev, 1 => HeaderZone.KeyframeToggle, _ => HeaderZone.KeyframeNext });
            }
            // 数值: 只在文字本身 (含单位) 上, 文字外面的空白照常是行的其他部分
            var valueZone = HitValue(row, x);
            if (valueZone != HeaderZone.None) return new(row, valueZone);
            // 属性名 (左边到导航按钮之间): 单击选中属性 (同 AE)
            bool beforeButtons = x < (switches.Count > 0 ? switches.Min(s => s.X) : l.NavX);
            return new(row, beforeButtons ? HeaderZone.Name : HeaderZone.None);
        }
        return new(row, HeaderZone.Name);
    }

    public void HeaderPointerPressed(double x, double y, InputModifiers mods, PointerButton button, int clickCount)
    {
        // 新的按下: 上一个手势没收到松开 (不应发生) 时取消它
        if (button == PointerButton.Left) _gestures.Cancel();
        var hit = HitTestHeader(x, y);
        // note 行的下边缘: 拖动改行高
        if (button == PointerButton.Left && HitTestNoteRowEdge(y) is { } edge)
        {
            BeginNoteRowResize(edge, clickCount, y);
            return;
        }
        if (hit.Row is null)
        {
            // 图层下面的空白处: 不按 Ctrl / Shift 单击取消全部选择 (图层、属性、关键帧、note; 同 AE)
            if (button == PointerButton.Left && (mods & (InputModifiers.Ctrl | InputModifiers.Shift)) == 0) DeselectAll();
            return;
        }

        if (button == PointerButton.Right)
        {
            if (NodeOf(hit.Row) is { } n && !Selection.IsSelected(n)) SelectRow(hit.Row, false, false);
            return;
        }
        if (button != PointerButton.Left) return;

        if (hit.Row is MeterRow)
        {
            switch (hit.Zone)
            {
                case HeaderZone.KeyframePrev: JumpMeter(-1); break;
                case HeaderZone.KeyframeNext: JumpMeter(1); break;
                case HeaderZone.KeyframeToggle: ToggleMeterAtPlayhead(); break;
                case HeaderZone.Value0: RequestMeterEdit(); break;
            }
            return;
        }

        switch (hit.Zone)
        {
            case HeaderZone.Twirl:
                ToggleExpand(hit.Row);
                return;
            case HeaderZone.KeyframePrev:
                JumpKeyframe((PropertyRow)hit.Row, -1);
                return;
            case HeaderZone.KeyframeNext:
                JumpKeyframe((PropertyRow)hit.Row, 1);
                return;
            case HeaderZone.KeyframeToggle:
                // Alt+单击 (AE 的 Alt+单击码表): 添加/删除表达式
                if (mods.HasFlag(InputModifiers.Alt)) ToggleExpression((PropertyRow)hit.Row);
                else ToggleKeyframeAtPlayhead((PropertyRow)hit.Row);
                return;
            case HeaderZone.ExpressionToggle:
                var er = (PropertyRow)hit.Row;
                if (mods.HasFlag(InputModifiers.Alt) || er.ExpressionTarget is not { } et || !HasExpression(et)) ToggleExpression(er);
                else SetExpressionEnabled(er, !et.ExpressionEnabled);
                return;
            case HeaderZone.ExpressionEnable:
                var en = ((ExpressionRow)hit.Row).PropertyRow;
                SetExpressionEnabled(en, en.ExpressionTarget?.ExpressionEnabled != true);
                return;
            case HeaderZone.AudioLock:
                Audio.ToggleLock();
                return;
            case HeaderZone.SpeedMode:
                ToggleSpeedMode(((PropertyRow)hit.Row).Owner!);
                return;
            case HeaderZone.HoldTail:
                ToggleHoldTail(((PropertyRow)hit.Row).Owner!);
                return;
            case HeaderZone.NoteAnchorMode:
                CycleNoteAnchorMode(((PropertyRow)hit.Row).NoteOwner!);
                return;
            case HeaderZone.EditLine:
                var editRow = (LineRow)hit.Row;
                // 正在编辑的线再点一次: 退出判定线编辑模式 (开关); 别的线: 换成编辑它
                if (ReferenceEquals(EditingLine, editRow.Line))
                {
                    StopEditLineRequested?.Invoke(this, EventArgs.Empty);
                    return;
                }
                if (!IsSelected(editRow)) SelectRow(editRow, false, false);
                RequestEditLine(editRow.Line);
                return;
            case HeaderZone.ParentMenu:
                // 松开时再弹出菜单 (同右键菜单)
                StartGesture(new ParentMenuPressGesture(this, (LineRow)hit.Row, x, y));
                return;
            case HeaderZone.ParentWhip:
                StartGesture(new PickWhipGesture(this, (LineRow)hit.Row, x, y));
                Invalidate();
                return;
            case HeaderZone.AudioOffset or HeaderZone.AudioVolume:
                StartGesture(new AudioScrubGesture(this, hit.Zone, x, y));
                return;
            case HeaderZone.InValue0 or HeaderZone.InValue1:
                StartGesture(new ValueScrubGesture(this, (PropertyRow)hit.Row, hit.Zone == HeaderZone.InValue0 ? 0 : 1, inValue: true, x, y));
                return;
            case HeaderZone.Value0 or HeaderZone.Value1:
                var valueRow = (PropertyRow)hit.Row;
                if (valueRow.Property.ValueType == typeof(bool)) ToggleBoolAtPlayhead(valueRow);
                else if (ValueFormat.ScrubComponents(valueRow.Property.ValueType) > 0)
                    StartGesture(new ValueScrubGesture(this, valueRow, hit.Zone == HeaderZone.Value0 ? 0 : 1, inValue: false, x, y));
                else RequestValueEdit(valueRow, -1);
                return;
            case HeaderZone.Name:
                if (hit.Row is ExpressionRow exprRow)
                {
                    if (clickCount >= 2) Host?.EditExpression(exprRow);
                    return;
                }
                bool toggle = mods.HasFlag(InputModifiers.Ctrl), range = mods.HasFlag(InputModifiers.Shift);
                if (hit.Row is PropertyRow propRow)
                {
                    // 属性名: 选中属性和它的关键帧 (同 AE; 属性不能重命名)
                    SelectProperty(propRow, toggle || range);
                    return;
                }
                if (clickCount >= 2)
                {
                    Host?.EditName(hit.Row);
                    return;
                }
                if (toggle || range || !IsSelected(hit.Row)) SelectRow(hit.Row, toggle, range);
                if (NodeOf(hit.Row) is not null && !toggle && !range) StartGesture(new RowDragGesture(this, x, y));
                return;
        }
    }

    public void HeaderPointerMoved(double x, double y, InputModifiers mods) => GestureOn(TimelineSurface.Header)?.Move(x, y, mods);

    public void HeaderPointerReleased(double x, double y, InputModifiers mods) => ReleaseOn(TimelineSurface.Header, x, y, mods);

    /// <summary>松开: 当前手势是从 <paramref name="surface"/> 开始的就松开它 (提交), 否则只重画。</summary>
    private void ReleaseOn(TimelineSurface surface, double x, double y, InputModifiers mods)
    {
        if (GestureOn(surface) is not null) _gestures.Release(x, y, mods);
        else Invalidate();
    }

    /// <summary>
    /// 开关属性 (假 note 等) 单击切换: 把游标处显示的值取反, 同别的属性改值 (<see cref="SetValue"/>: 没有关键帧时改初始值,
    /// 有关键帧时改 / 新建游标处的关键帧), 每次一步撤销。
    /// </summary>
    public void ToggleBoolAtPlayhead(PropertyRow row)
    {
        if (CurrentValue(row) is not bool on) return;
        SetValue(row, !on);
    }

    /// <summary>
    /// 合法模式的缩放: 单击数值把这个分量翻转 (100% ↔ -100%)。<paramref name="inValue"/> 为 true 时翻转游标处双向关键帧的进入值。
    /// </summary>
    public void ToggleSignAtPlayhead(PropertyRow row, int component, bool inValue = false)
    {
        if (inValue)
        {
            if (SplitKeyframeAtPlayhead(row)?.BoxedInValue is not { } cur) return;
            SetInValueAtPlayhead(row, ValueFormat.WithComponent(cur, component, -SignScale.Sign(ValueFormat.Component(cur, component))));
            return;
        }
        var current = EditBaseValue(row);
        SetValue(row, ValueFormat.WithComponent(current, component, -SignScale.Sign(ValueFormat.Component(current, component))));
    }

    internal DropTarget? ComputeDrop(double y)
    {
        var rows = Rows;
        double cy = y + ScrollY;
        var structural = rows.Where(r => r is LineRow or GroupRow).ToList();
        if (structural.Count == 0) return new DropTarget(Chart.Layout, 0, rows.Count > 0 ? rows[^1].Bottom : 0, 0, null);

        var dragged = Selection.TopLevelNodes();
        if (cy >= structural[^1].Bottom || cy >= rows[^1].Bottom)
            return Valid(new DropTarget(Chart.Layout, Chart.Layout.Children.Count, rows[^1].Bottom, 0, null));

        var row = RowAtY(y);
        // 属性行 (及其表达式行) 算作所属判定线行的一部分
        if (row is ExpressionRow xr) row = xr.PropertyRow;
        if (row is PropertyRow { Owner: { } owner }) row = rows.OfType<LineRow>().First(l => ReferenceEquals(l.Line, owner));
        else if (row is NoteRow nr) row = rows.OfType<LineRow>().First(l => ReferenceEquals(l.Line, nr.Line));
        // 音频和它下面的音量、BPM、拍号: 放到最前面
        if (row is null or AudioRow or AudioVolumeRow or MeterRow or PropertyRow)
            return Valid(new DropTarget(Chart.Layout, 0, structural[0].Top, 0, null));

        var node = NodeOf(row)!;
        var parent = node.Parent!;
        double rel = (cy - row.Top) / row.Height;
        if (row is GroupRow g && rel is > 0.25 and < 0.75)
            return Valid(new DropTarget(g.Group, g.Group.Children.Count, row.Bottom, row.Depth + 1, g));

        if (rel < 0.5) return Valid(new DropTarget(parent, parent.IndexOf(node), row.Top, row.Depth, null));
        if (row is GroupRow eg && eg.Group.IsExpanded)
            return Valid(new DropTarget(eg.Group, 0, row.Bottom, row.Depth + 1, null));

        // 放在该节点之后: 指示线在它 (含展开内容) 的末尾
        double bottom = rows.Where(r => r.Top >= row.Top && (ReferenceEquals(r, row) || IsUnder(r, node))).Max(r => r.Bottom);
        return Valid(new DropTarget(parent, parent.IndexOf(node) + 1, bottom, row.Depth, null));

        DropTarget? Valid(DropTarget t)
        {
            // 不能把线组放进它自己或它的子孙里
            foreach (var d in dragged)
                if (d is LineGroup dg && (ReferenceEquals(t.Parent, dg) || t.Parent.IsDescendantOf(dg))) return null;
            return t;
        }
    }

    private bool IsUnder(TimelineRow r, TrackNode node) => r switch
    {
        PropertyRow { Owner: { } o } => node is LineTrack t && t.LineId == o.Id || node is LineGroup g && IsInGroup(o.Id, g),
        ExpressionRow e => IsUnder(e.PropertyRow, node),
        NoteRow { Line: var o } => node is LineTrack t && t.LineId == o.Id || node is LineGroup g && IsInGroup(o.Id, g),
        LineRow l => node is LineGroup g && l.Track.Parent is { } lp && (ReferenceEquals(lp, g) || lp.IsDescendantOf(g)),
        GroupRow gr => node is LineGroup g && gr.Group.IsDescendantOf(g),
        _ => false,
    };

    private bool IsInGroup(string lineId, LineGroup g) =>
        Chart.Layout.FindTrack(lineId)?.Parent is { } p && (ReferenceEquals(p, g) || p.IsDescendantOf(g));

    internal void MoveSelectedTo(DropTarget drop)
    {
        var nodes = Selection.TopLevelNodes();
        if (nodes.Count == 0) return;
        using var tx = Session.BeginTransaction("移动图层");
        int index = drop.Index;
        foreach (var n in nodes)
        {
            Session.Execute(new MoveTrackNodeCommand(n, drop.Parent, index));
            index = drop.Parent.IndexOf(n) + 1;
        }
        tx.Commit();
        if (drop.IntoGroup is { } g && !g.Group.IsExpanded)
        {
            g.Group.IsExpanded = true;
            _rowsDirty = true;
            Session.NotifyViewStateChanged();
        }
    }

    // ================= 关键帧区域 =================

    /// <summary>命中的关键帧: 显示为菱形, 命中范围是方块 (±6px)。同位置重叠时取后画的那个。</summary>
    public KeyframeRef? HitTestKeyframe(double x, double y)
    {
        if (RowAtY(y) is not PropertyRow row) return null;
        var (kfs, times) = KeyframesOf(row);
        for (int i = times.Count - 1; i >= 0; i--)
            if (Math.Abs(MsToX(times[i]) - x) <= 6) return new KeyframeRef(row.Property, kfs[i]);
        return null;
    }


    public void GraphPointerPressed(double x, double y, InputModifiers mods, PointerButton button, int clickCount)
    {
        _lastX = x;
        _lastY = y;
        _lastMods = mods;
        if (button != PointerButton.Left) return;
        // 新的按下: 上一个手势没收到松开 (不应发生) 时取消它
        _gestures.Cancel();
        bool toggle = mods.HasFlag(InputModifiers.Ctrl), add = mods.HasFlag(InputModifiers.Shift);

        // Alt+单击叠在一起的 note: 轮流选中
        if (mods.HasFlag(InputModifiers.Alt) && NotesStackedAt(x, y) is { Count: >= 2 } stack)
        {
            CycleStackedNotes(stack);
            return;
        }

        if (HitTestNote(x, y) is { } noteHit)
        {
            BeginNotePress(noteHit, x, y, toggle, add);
            return;
        }

        // note 行的下边缘 (没有按在 note 上时): 拖动改行高
        if (HitTestNoteRowEdge(y) is { } edge)
        {
            BeginNoteRowResize(edge, clickCount, y);
            return;
        }

        if (HitTestKeyframe(x, y) is { } hit)
        {
            // 选中关键帧也选中它所在的图层 (同 AE)
            var owner = (RowAtY(y) as PropertyRow)?.Owner;
            // Alt+单击 (只按 Alt): 在双向和普通之间切换 (点在选中的关键帧上时选中的一起转, 否则只选中并转这一个; Ctrl / Shift 是选择, 不拖动)
            if (mods == InputModifiers.Alt && hit.Property.SupportsSplitKeyframes)
            {
                ToggleSplitOnClick(hit, owner);
                return;
            }
            if (toggle)
            {
                if (!Selection.KeyframeSet.Remove(hit))
                {
                    Selection.KeyframeSet.Add(hit);
                    if (owner is not null) Selection.SelectOwnerLayers([owner], Selection.Nodes.ToList());
                }
                Selection.NotifyChanged();
                return;
            }
            if (!Selection.IsSelected(hit))
            {
                if (!add)
                {
                    Selection.KeyframeSet.Clear();
                    Selection.MeterSet.Clear();
                    Selection.PropertySet.Clear();
                }
                Selection.KeyframeSet.Add(hit);
                if (owner is not null) Selection.SelectOwnerLayers([owner], add ? Selection.Nodes.ToList() : []);
                if (!add) Selection.DropNotesForNewKeyframes(); // note 和关键帧同等: 不按修饰键单击换成只选这个关键帧
                Selection.NotifyChanged();
            }
            StartGesture(new KeyframeDragGesture(this, Selection.Keyframes, hit, x, y));
            return;
        }

        // BPM 曲线的连接条: 单击数字改等分数, 双击条身改采样方式
        if (PressBpmRamp(x, y, mods, clickCount)) return;

        if (!toggle && !add && HitTestDurationEnd(x, y))
        {
            StartGesture(new DurationDragGesture(this, x, y));
            return;
        }

        var row = RowAtY(y);
        if (row is AudioRow or AudioVolumeRow && HitTestAudioBar(x))
        {
            if (!Audio.IsLocked) StartGesture(new AudioDragGesture(this, x, y));
            return;
        }
        if (row is MeterRow && MeterMarkerAt(x) is >= 0 and var meterIdx)
        {
            // 拍号点: 同关键帧一样选择 (Delete / X 删除)、拖动; 单击还把游标移到它上面 (轨道头的数值就改它), 双击输入拍号
            PressMeterPoint(meterIdx, x, y, toggle, add, clickCount);
            return;
        }
        if (row is ExpressionRow exprRow)
        {
            // 表达式行: 点击文本区域打开编辑框
            Host?.EditExpression(exprRow);
            return;
        }
        if (row is LineRow lr && !toggle && TryBeginLayerBarDrag(lr, x, y, add, clickCount)) return;
        // Ctrl+单击图层条: 加选 / 取消这条线 (不拖动)
        if (row is LineRow barRow && toggle && HitTestLayerBar(barRow, x) != LayerBarZone.None) SelectRow(row, true, false);
        // 判定线行图层条以外、线组行: 双击展开 / 折叠; 单击同别的空白处 (同 AE)
        if (row is LineRow or GroupRow && clickCount >= 2)
        {
            ToggleExpand(row);
            return;
        }

        // 空白处: 开始框选 (按下时的选择先记在框选里, Ctrl / Shift 时框到的加在上面);
        // 不按修饰键单击 (没拖动) 时松开取消选中图层 (同 AE), 见 MarqueeGesture
        var marquee = new MarqueeGesture(this, additive: toggle || add, x, y);
        if (!toggle && !add)
        {
            Selection.PropertySet.Clear();
            Selection.ClearKeyframes();
            // 不按修饰键在空白处按下: 取消选中 note (和关键帧一样; 否则之前在预览、判定线编辑区选的 note 会和框到的关键帧一起被复制)
            Notes.Clear();
        }
        StartGesture(marquee);
        Invalidate();
    }

    /// <summary>取消全部选择: 图层、属性、关键帧 (连同拍号点) 和 note (在空白处单击, 同 AE)。</summary>
    internal void DeselectAll()
    {
        Selection.NodeSet.Clear();
        Selection.PropertySet.Clear();
        Selection.KeyframeSet.Clear();
        Selection.MeterSet.Clear();
        Selection.NotifyChanged();
        Notes.Clear();
        Invalidate();
    }

    public void GraphPointerMoved(double x, double y, InputModifiers mods)
    {
        _lastX = x;
        _lastY = y;
        _lastMods = mods;
        GestureOn(TimelineSurface.Graph)?.Move(x, y, mods);
    }

    public void GraphPointerReleased(double x, double y, InputModifiers mods) => ReleaseOn(TimelineSurface.Graph, x, y, mods);

    /// <summary>音频条在时间线上的范围 (毫秒)。音频还没解码完时长度未知, 一直延伸到右边。</summary>
    public (double Start, double End)? AudioBarSpan()
    {
        if (Session.Project.Audio is null) return null;
        double start = Audio.OffsetMs;
        return (start, Audio.Clip is { } c ? start + c.DurationMs : double.PositiveInfinity);
    }

    private bool HitTestAudioBar(double x) =>
        AudioBarSpan() is var (s, e) && x >= MsToX(s) && x <= MsToX(e);

    /// <summary>输入音频偏移 (毫秒) 或音量 (百分数), 支持 "+=" 等相对写法。</summary>
    public bool TrySetAudioValueFromText(HeaderZone zone, string text)
    {
        text = text.Trim().TrimEnd('%').Trim();
        if (text.EndsWith("ms", StringComparison.OrdinalIgnoreCase)) text = text[..^2].Trim();
        switch (zone)
        {
            case HeaderZone.AudioOffset:
                if (!ValueFormat.TryParse(typeof(double), text, Audio.OffsetMs, out var off)) return false;
                Audio.SetOffset((double)off);
                return true;
            case HeaderZone.AudioVolume:
                if (!ValueFormat.TryParse(typeof(double), text, Audio.Volume * 100, out var vol)) return false;
                Audio.SetVolume((double)vol / 100);
                return true;
            default:
                return false;
        }
    }

    // ================= 拖动的落点 (手势共用) =================

    /// <summary>
    /// 时间线上整组拖动的落点: 第 <paramref name="grabbed"/> 个 (抓着的) 被指针拖到 <paramref name="grabbedMs"/>。
    /// 吸附哪一个: 给了 <paramref name="mode"/> 时按它, 否则按设置 (<see cref="Services.UserPreferences.GroupDragSnap"/>); 谁近吸谁时只看视图里的。
    /// </summary>
    internal TimeRef[] PlaceGroup(IReadOnlyList<TimeRef> items, int grabbed, double grabbedMs, bool snap, IReadOnlyCollection<TimeRef>? targets,
        GroupDragSnap? mode = null) =>
        GroupTimeDrag.Place(Snapper, Rulers, items, grabbed, grabbedMs, snap, mode ?? Preferences.GroupDragSnap,
            DragSnapOptions(targets) with { IsCandidate = ms => IsVisibleX(MsToX(ms)) });

    /// <summary>时间线上拖动一个时间的落点 (吸附时吸到网格、<paramref name="targets"/>、游标; 否则放到刻度上)。</summary>
    internal TimeRef PlaceTime(double ms, bool snap, IReadOnlyCollection<TimeRef>? targets) =>
        GroupTimeDrag.PlaceOne(Snapper, Rulers, ms, snap, DragSnapOptions(targets));

    /// <summary>时间线上拖动时的吸附参数: 按现在的缩放, 吸附目标是拖动开始时收集的 <paramref name="targets"/> 和游标。</summary>
    internal GroupTimeDrag.SnapOptions DragSnapOptions(IReadOnlyCollection<TimeRef>? targets) =>
        new(PxPerMs, PlayheadMs: Playhead.Ms, Targets: targets);

    // ================= 时间尺 =================

    /// <summary>
    /// 时间尺按下。<paramref name="onWorkAreaBar"/> 为 true 表示按在时间尺底部的工作区条上:
    /// 按住手柄拖动起止, 按住中间整体移动, 双击恢复为整个合成; 其他位置设置游标。
    /// </summary>
    public void RulerPointerPressed(double x, InputModifiers mods, bool onWorkAreaBar = false, int clickCount = 1)
    {
        // 新的按下: 上一个手势没收到松开 (不应发生) 时取消它
        _gestures.Cancel();
        _lastX = x;
        _lastMods = mods;
        // 创建尺子状态: 按在把手上时拖动把手 (工作区条上也是: 把手优先于工作区的手柄)
        if (HitTestRulerHandle(x) is >= 0 and var handle)
        {
            if (RulerService.IsCreating) StartGesture(new RulerHandleGesture(this, handle, x));
            return;
        }
        if (onWorkAreaBar)
        {
            if (clickCount >= 2)
            {
                ResetWorkArea();
                return;
            }
            var zone = HitTestWorkArea(x);
            if (zone != WorkAreaZone.None)
            {
                StartGesture(new WorkAreaDragGesture(this, zone, x));
                return;
            }
        }
        StartGesture(new PlayheadScrubGesture(this, x));
        RulerPointerMoved(x, mods);
    }

    /// <summary>拖动游标 (按住 Shift 吸附)、工作区手柄或创建尺子的把手。</summary>
    public void RulerPointerMoved(double x, InputModifiers mods)
    {
        _lastX = x;
        _lastMods = mods;
        GestureOn(TimelineSurface.Ruler)?.Move(x, 0, mods);
    }

    public void RulerPointerReleased() => ReleaseOn(TimelineSurface.Ruler, _lastX, 0, _lastMods);

    // ================= 通用 =================

    /// <summary>取消当前交互 (Esc、失去鼠标捕获): 拖动中的修改全部回滚。</summary>
    public void CancelInteraction()
    {
        if (!_gestures.Cancel()) Invalidate();
    }

    /// <summary>
    /// 换了工程: 结束当前手势, 只做清理 (解冻网格、恢复滚动范围等), 不回滚 —— 它改的是旧工程, 旧的撤销栈已经丢掉了,
    /// 回滚还会把拖动前的游标、工作区等写到新工程上。
    /// </summary>
    private void AbandonInteraction() => _gestures.End();

    /// <summary>
    /// 滚轮 (同 AE 的时间轴面板): Alt (或在时间尺上) → 以鼠标处为中心缩放时间; Shift → 横向滚动; 不按修饰键 → 纵向滚动。
    /// Ctrl (macOS 上是 ⌘) 没有特殊作用: 当作没按 (Ctrl+滚轮 = 滚轮, Ctrl+Shift+滚轮 = Shift+滚轮, ...)。
    /// 横向滚动用纵向的滚动量; 没有时 (例如 macOS 把 Shift+滚轮变成横向滚动) 用横向的。
    /// </summary>
    public void Wheel(double x, double deltaX, double deltaY, InputModifiers mods, bool overRuler)
    {
        mods &= ~InputModifiers.Ctrl;
        if (mods.HasFlag(InputModifiers.Alt) || overRuler && !mods.HasFlag(InputModifiers.Shift))
            ZoomAt(Math.Pow(1.2, deltaY != 0 ? deltaY : deltaX), x);
        else if (mods.HasFlag(InputModifiers.Shift))
            ScrollBy(-(deltaY != 0 ? deltaY : deltaX) * 60, 0);
        else
            ScrollBy(-deltaX * 60, -deltaY * RowHeight * 2);
        // 拖动 (框选) 中滚动: 指针没动, 但它下面的内容变了 → 被拖的东西跟着指针, 框选范围随内容伸缩
        FollowPointerAfterScroll();
    }

    /// <summary>触摸板双指捏合: 以 <paramref name="x"/> 为中心缩放时间 (同 Alt+滚轮)。</summary>
    public void Magnify(double factor, double x)
    {
        ZoomAt(factor, x);
        FollowPointerAfterScroll();
    }

    /// <summary>请求打开判定线编辑区编辑这条线 (判定线编辑区订阅它)。</summary>
    public event EventHandler<JudgeLine>? EditLineRequested;

    /// <summary>打开判定线编辑区编辑 <paramref name="line"/> (轨道头的编辑按钮、右键菜单)。</summary>
    public void RequestEditLine(JudgeLine line) => EditLineRequested?.Invoke(this, line);

    /// <summary>请求退出判定线编辑模式 (再点一次正在编辑的线的编辑按钮; 判定线编辑区订阅它)。</summary>
    public event EventHandler? StopEditLineRequested;

    /// <summary>判定线编辑区正在编辑的线 (编辑区打开时; 轨道头上它的编辑按钮高亮)。由编辑区设置。</summary>
    public JudgeLine? EditingLine
    {
        get => _editingLine;
        set
        {
            if (ReferenceEquals(_editingLine, value)) return;
            _editingLine = value;
            Invalidate();
        }
    }

    private JudgeLine? _editingLine;

    /// <summary>音频行右键菜单里的 "分析 BPM..." (由主窗口处理)。</summary>
    public event EventHandler? AnalyzeBpmRequested;

    public IReadOnlyList<TimelineAction> ContextActions(TimelineRow? row)
    {
        // 拍号行: 只有拍号相关的项 (没有图层菜单: 它的"删除"会删掉选中的图层)
        if (row is MeterRow) return MeterRowContextActions();
        bool hasNodes = Selection.Nodes.Count > 0;
        bool hasGroup = Selection.Nodes.OfType<LineGroup>().Any();
        var list = new List<TimelineAction>
        {
            new("新建判定线", () => NewLineCommand.Execute(null)),
            new("新建线组", () => NewGroupCommand.Execute(null)),
            TimelineAction.Separator,
            new("重命名", () => { if (row is LineRow or GroupRow) Host?.EditName(row); }, row is LineRow or GroupRow),
            new("删除", () => DeleteSelectionCommand.Execute(null), CanDeleteSelection()),
            TimelineAction.Separator,
            new("编组", () => GroupSelectionCommand.Execute(null), hasNodes),
            new("解散线组", () => UngroupCommand.Execute(null), hasGroup),
        };
        if (row is LineRow lr)
        {
            var line = lr.Line;
            list.Add(TimelineAction.Separator);
            list.Add(new("编辑判定线 (放置 note)", () => RequestEditLine(line)));
            list.Add(TimelineAction.Separator);
            list.Add(new("入点跟随工程开头", () => ResetLineEdge(line, start: true), line.Start is not null));
            list.Add(new("出点跟随工程长度", () => ResetLineEdge(line, start: false), line.End is not null));
        }
        if (row is AudioRow or AudioVolumeRow)
        {
            list.Add(TimelineAction.Separator);
            list.Add(new("分析 BPM...", () => AnalyzeBpmRequested?.Invoke(this, EventArgs.Empty), Audio.Clip is not null));
        }
        if (row is PropertyRow pr)
        {
            // 属性行: 游标处的关键帧 (添加 / 删除, 转为双向 / 普通)
            list.Add(TimelineAction.Separator);
            list.AddRange(PlayheadKeyframeActions(pr));
        }
        list.AddRange(ExpressionActions(row));
        return list;
    }
}
