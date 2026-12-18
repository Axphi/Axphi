using Axphi.Core.Timing;
using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.Model;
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
/// </summary>
public readonly record struct HeaderValueSlot(HeaderZone Zone, string Number, string Unit, double X, double Width, double MaxRight,
    bool AlignRight, double FontSize, bool IsExpression = false)
{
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
    private const double DragThreshold = 4;

    /// <summary>正在 (或准备) 拖动表头的数值 (属性值、音频偏移/音量): 视图据此让光标在屏幕边缘回环。</summary>
    public bool IsHeaderScrubbing => _drag is DragKind.PendingScrub or DragKind.Scrub or DragKind.PendingAudioScrub or DragKind.AudioScrub;

    private enum DragKind
    {
        None, PendingRowDrag, RowDrag, PendingScrub, Scrub, PendingAudioScrub, AudioScrub,
        PendingKeyframeDrag, KeyframeDrag, Marquee, Playhead, PendingAudioDrag, AudioDrag,
        PendingLayerMove, LayerMove, PendingTrim, Trim, WorkArea, PickWhip,
        PendingNoteDrag, NoteDrag, PendingHoldTail, HoldTail, PendingDurationDrag, DurationDrag, NoteRowResize,
        PendingMeterDrag, MeterDrag, RulerHandle,
    }

    private sealed class DragItem(IAnimatedProperty property, IKeyframe original)
    {
        public IAnimatedProperty Property { get; } = property;
        public IKeyframe Original { get; } = original;
        public IKeyframe Current { get; set; } = original;
    }

    private DragKind _drag;
    private double _pressX, _pressY;
    private Transaction? _tx;
    private TimelineRow? _pressRow;
    private int _scrubComponent;
    /// <summary>拖动的是双向关键帧的进入值。</summary>
    private bool _scrubIn;
    private object? _scrubStart;
    private List<DragItem> _dragItems = [];
    private DragItem? _dragAnchor;
    private double _dragAnchorMs;
    private HashSet<KeyframeRef> _marqueeBase = [];
    private List<TrackNode> _marqueeNodeBase = [];
    private bool _marqueeAdditive;
    private HeaderZone _audioZone;
    private double _audioStart;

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
        return (Math.Max(from, slot.X - ValueHitPadding), Math.Min(to, slot.X + slot.Width));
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
    public DropTarget? CurrentDrop { get; private set; }

    /// <summary>
    /// 框选矩形 (视图坐标)。同 AE: 起点固定在内容坐标 (时刻 + 内容 y) 上, 另一角跟着指针;
    /// 框选中滚动 (滚轮、自动滚动、缩放) 时框随内容伸缩, 画出来的框始终就是选中的范围。
    /// </summary>
    public (double X0, double Y0, double X1, double Y1)? Marquee =>
        _drag == DragKind.Marquee ? (MsToX(_marqueeAnchorMs), _marqueeAnchorY - ScrollY, _lastX, _lastY) : null;

    /// <summary>框选起点: 时刻 (毫秒) 和内容 y (未减滚动)。</summary>
    private double _marqueeAnchorMs, _marqueeAnchorY;

    /// <summary>框选时关键帧图形的半径 (像素): 框碰到菱形就选中, 与画出来的样子一致。</summary>
    public const double MarqueeKeyframeReach = 5;

    public bool IsInteracting => _drag != DragKind.None;

    /// <summary>
    /// 当前的拖动与时间 (横向位置) 无关, 播放时时间轴照常跟着游标滚动:
    /// 拖动 note 行的下边缘改高度、在轨道头上下拖动调整图层顺序 (都只在纵向)。
    /// </summary>
    private bool InteractionIgnoresTime => _drag is DragKind.NoteRowResize or DragKind.PendingRowDrag or DragKind.RowDrag;

    /// <summary>请求视图在音频行的偏移或音量上显示数值输入框。</summary>
    public event EventHandler<HeaderZone>? AudioValueEditRequested;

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
            if (IsSpeedModeRow(p) && x >= l.SpeedModeX && x < l.SpeedModeX + HeaderLayout.SpeedModeWidth)
                return new(row, HeaderZone.SpeedMode);
            if (ShowsHoldTail(p) && x >= l.HoldTailX && x < l.HoldTailX + HeaderLayout.HoldTailWidth)
                return new(row, HeaderZone.HoldTail);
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
            bool beforeButtons = x < (ShowsHoldTail(p) ? l.HoldTailX : IsSpeedModeRow(p) ? l.SpeedModeX : l.NavX);
            return new(row, beforeButtons ? HeaderZone.Name : HeaderZone.None);
        }
        return new(row, HeaderZone.Name);
    }

    public void HeaderPointerPressed(double x, double y, InputModifiers mods, PointerButton button, int clickCount)
    {
        var hit = HitTestHeader(x, y);
        _pressX = x;
        _pressY = y;
        _pressRow = hit.Row;
        // note 行的下边缘: 拖动改行高
        if (button == PointerButton.Left && HitTestNoteRowEdge(y) is { } edge)
        {
            BeginNoteRowResize(edge, clickCount);
            return;
        }
        if (hit.Row is null)
        {
            if (button == PointerButton.Left && !mods.HasFlag(InputModifiers.Ctrl))
            {
                _selectedNodes.Clear();
                _selectedProperties.Clear();
                RaiseSelectionChanged();
            }
            return;
        }

        if (button == PointerButton.Right)
        {
            if (NodeOf(hit.Row) is { } n && !_selectedNodes.Contains(n)) SelectRow(hit.Row, false, false);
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
                _parentMenuPending = true;
                return;
            case HeaderZone.ParentWhip:
                _drag = DragKind.PickWhip;
                PickWhip = (hit.Row.Top + hit.Row.Height / 2, x, y);
                Invalidate();
                return;
            case HeaderZone.AudioOffset or HeaderZone.AudioVolume:
                _audioZone = hit.Zone;
                _drag = DragKind.PendingAudioScrub;
                return;
            case HeaderZone.InValue0 or HeaderZone.InValue1:
                _scrubComponent = hit.Zone == HeaderZone.InValue0 ? 0 : 1;
                _scrubIn = true;
                _drag = DragKind.PendingScrub;
                return;
            case HeaderZone.Value0 or HeaderZone.Value1:
                _scrubComponent = hit.Zone == HeaderZone.Value0 ? 0 : 1;
                _scrubIn = false;
                _drag = ValueFormat.ScrubComponents(((PropertyRow)hit.Row).Property.ValueType) > 0 ? DragKind.PendingScrub : DragKind.None;
                if (_drag == DragKind.None) ValueEditRequested?.Invoke(this, ((PropertyRow)hit.Row, -1));
                return;
            case HeaderZone.Name:
                if (hit.Row is ExpressionRow exprRow)
                {
                    if (clickCount >= 2) ExpressionEditRequested?.Invoke(this, exprRow);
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
                    RenameRequested?.Invoke(this, hit.Row);
                    return;
                }
                if (toggle || range || !IsSelected(hit.Row)) SelectRow(hit.Row, toggle, range);
                if (NodeOf(hit.Row) is not null && !toggle && !range) _drag = DragKind.PendingRowDrag;
                return;
        }
    }

    public void HeaderPointerMoved(double x, double y, InputModifiers mods)
    {
        switch (_drag)
        {
            case DragKind.NoteRowResize:
                ResizeNoteRowTo(y);
                break;
            case DragKind.PendingRowDrag when Math.Abs(y - _pressY) > DragThreshold:
                _drag = DragKind.RowDrag;
                goto case DragKind.RowDrag;
            case DragKind.RowDrag:
                CurrentDrop = ComputeDrop(y);
                Invalidate();
                break;
            case DragKind.PickWhip when PickWhip is { } w:
                PickWhip = w with { X = x, Y = y };
                Invalidate();
                break;
            case DragKind.PendingScrub when Math.Abs(x - _pressX) > 2:
                var scrubRow = (PropertyRow)_pressRow!;
                if (_scrubIn)
                {
                    // 进入值: 从游标处双向关键帧的进入值开始拖 (中途游标被移走等情况下不再拖动)
                    if (SplitKeyframeAtPlayhead(scrubRow)?.BoxedInValue is not { } inValue) break;
                    _scrubStart = inValue;
                }
                else _scrubStart = EditBaseValue(scrubRow); // 关键帧表达式: 改存的常量
                _drag = DragKind.Scrub;
                _tx = Session.BeginInteractiveEdit("修改" + scrubRow.Name + (_scrubIn ? "进入值" : ""));
                goto case DragKind.Scrub;
            case DragKind.Scrub:
                var row = (PropertyRow)_pressRow!;
                object scrubbed;
                if (IsSignScale(row))
                {
                    // 合法模式的缩放只有 ±100%: 拖到按下处左边是 -100%, 右边是 100%
                    scrubbed = ValueFormat.WithComponent(_scrubStart!, _scrubComponent, x < _pressX ? -1 : 1);
                }
                else
                {
                    // 按显示的数加减 (百分比、坐标写法换算后的数): 向右拖总是让显示的数变大, 例如 Y 向下的写法里向右拖 = 往下移
                    double step = ScrubStep(row) * (mods.HasFlag(InputModifiers.Shift) ? 10 : mods.HasFlag(InputModifiers.Ctrl) ? 0.1 : 1);
                    var display = DisplayOf(row);
                    double start = display.ToDisplay(ValueFormat.Component(_scrubStart!, _scrubComponent), _scrubComponent);
                    double shown = start + (x - _pressX) * step;
                    // 显示的数取整 (百分比到 0.01%), 免得出现 24.500000001% 或换算后的零碎小数; 没有换算时保持原样
                    if (!display.Axis(_scrubComponent).IsIdentity) shown = Math.Round(shown, display.Unit == ValueUnit.Percent ? 2 : 4);
                    scrubbed = ValueFormat.WithComponent(_scrubStart!, _scrubComponent, display.FromDisplay(shown, _scrubComponent));
                }
                if (_scrubIn) SetInValueAtPlayhead(row, scrubbed, "scrub");
                else SetValue(row, scrubbed, "scrub");
                break;
            case DragKind.PendingAudioScrub when Math.Abs(x - _pressX) > 2:
                _drag = DragKind.AudioScrub;
                _audioStart = _audioZone == HeaderZone.AudioOffset ? Audio.OffsetMs : Audio.Volume;
                if (_audioZone == HeaderZone.AudioOffset) _tx = Session.BeginInteractiveEdit("修改音频偏移");
                goto case DragKind.AudioScrub;
            case DragKind.AudioScrub:
                double f = mods.HasFlag(InputModifiers.Shift) ? 10 : mods.HasFlag(InputModifiers.Ctrl) ? 0.1 : 1;
                double dx = x - _pressX;
                if (_audioZone == HeaderZone.AudioOffset) Audio.SetOffset(Math.Round(_audioStart + dx * f, f < 1 ? 1 : 0));
                else Audio.SetVolume(_audioStart + dx * 0.005 * f);
                break;
        }
    }

    public void HeaderPointerReleased(double x, double y, InputModifiers mods)
    {
        if (_parentMenuPending && _pressRow is LineRow pr && ReferenceEquals(RowAtY(y), pr))
            ParentMenuRequested?.Invoke(this, pr);
        _parentMenuPending = false;
        switch (_drag)
        {
            case DragKind.RowDrag:
                if (CurrentDrop is { } drop) MoveSelectedTo(drop);
                break;
            case DragKind.PickWhip when _pressRow is LineRow child && LineAtY(y) is { } parent:
                // 拖的是选中的线之一时, 所有选中的线都设为这个父级 (同 AE); 按住 Shift 时与设置相反
                if (!ReferenceEquals(parent, child.Line)) SetParents(ParentTargets(child.Line), parent, mods.HasFlag(InputModifiers.Shift));
                break;
            case DragKind.PendingScrub when IsSignScale((PropertyRow)_pressRow!):
                ToggleSignAtPlayhead((PropertyRow)_pressRow!, _scrubComponent, _scrubIn);
                break;
            case DragKind.PendingScrub when _scrubIn:
                if (SplitKeyframeAtPlayhead((PropertyRow)_pressRow!) is not null)
                    InValueEditRequested?.Invoke(this, ((PropertyRow)_pressRow!, _scrubComponent));
                break;
            case DragKind.PendingScrub:
                ValueEditRequested?.Invoke(this, ((PropertyRow)_pressRow!, _scrubComponent));
                break;
            case DragKind.Scrub or DragKind.AudioScrub:
                _tx?.Commit();
                break;
            case DragKind.PendingAudioScrub:
                AudioValueEditRequested?.Invoke(this, _audioZone);
                break;
        }
        EndInteraction();
    }

    /// <summary>拖动数值时每像素变化的显示值 (百分比的属性每像素 1%, 角度 1°, 像素单位的坐标 1 像素)。</summary>
    private double ScrubStep(PropertyRow row) => row.Id switch
    {
        TimelineViewModel.BpmRowId => 0.5,
        _ when ValueFormat.UnitOf(row.Property) == ValueUnit.Percent => 1,
        "rotation" => 1,
        _ => Coordinates.ScrubStep(CoordinateKindOf(row), 0.02),
    };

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

    private DropTarget? ComputeDrop(double y)
    {
        var rows = Rows;
        double cy = y + ScrollY;
        var structural = rows.Where(r => r is LineRow or GroupRow).ToList();
        if (structural.Count == 0) return new DropTarget(Chart.Layout, 0, rows.Count > 0 ? rows[^1].Bottom : 0, 0, null);

        var dragged = TopLevelSelected();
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

    private void MoveSelectedTo(DropTarget drop)
    {
        var nodes = TopLevelSelected();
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
        _pressX = x;
        _pressY = y;
        _lastX = x;
        _lastY = y;
        _lastMods = mods;
        _rulerDrag = false;
        _pressTimeMs = XToMs(x);
        if (button != PointerButton.Left) return;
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
            BeginNoteRowResize(edge, clickCount);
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
                if (!_selectedKeyframes.Remove(hit))
                {
                    _selectedKeyframes.Add(hit);
                    if (owner is not null) SelectOwnerLayers([owner], _selectedNodes.ToList());
                }
                RaiseSelectionChanged();
                return;
            }
            if (!_selectedKeyframes.Contains(hit))
            {
                if (!add)
                {
                    _selectedKeyframes.Clear();
                    _selectedMeterBeats.Clear();
                    _selectedProperties.Clear();
                }
                _selectedKeyframes.Add(hit);
                if (owner is not null) SelectOwnerLayers([owner], add ? _selectedNodes.ToList() : []);
                if (!add) DropNotesForNewKeyframes(); // note 和关键帧同等: 不按修饰键单击换成只选这个关键帧
                RaiseSelectionChanged();
            }
            _dragItems = _selectedKeyframes.Select(k => new DragItem(k.Property, k.Keyframe)).ToList();
            _dragAnchor = _dragItems.First(d => ReferenceEquals(d.Original, hit.Keyframe) && ReferenceEquals(d.Property, hit.Property));
            _dragAnchorMs = Rulers.ToMs(hit.Keyframe.Time);
            _drag = DragKind.PendingKeyframeDrag;
            return;
        }

        // BPM 曲线的连接条: 单击数字改等分数, 双击条身改采样方式
        if (PressBpmRamp(x, y, mods, clickCount)) return;

        if (!toggle && !add && HitTestDurationEnd(x, y))
        {
            BeginDurationPress();
            return;
        }

        var row = RowAtY(y);
        if (row is AudioRow or AudioVolumeRow && HitTestAudioBar(x))
        {
            if (!Audio.IsLocked)
            {
                _audioStart = Audio.OffsetMs;
                _drag = DragKind.PendingAudioDrag;
            }
            return;
        }
        if (row is MeterRow && MeterMarkerAt(x) is >= 0 and var meterIdx)
        {
            // 拍号点: 同关键帧一样选择 (Delete / X 删除)、拖动; 单击还把游标移到它上面 (轨道头的数值就改它), 双击输入拍号
            PressMeterPoint(meterIdx, toggle, add, clickCount);
            return;
        }
        if (row is ExpressionRow exprRow)
        {
            // 表达式行: 点击文本区域打开编辑框
            ExpressionEditRequested?.Invoke(this, exprRow);
            return;
        }
        if (row is LineRow lr && !toggle && TryBeginLayerBarDrag(lr, x, add, clickCount)) return;
        if (row is LineRow or GroupRow)
        {
            if (clickCount >= 2) ToggleExpand(row);
            else SelectRow(row, toggle, add);
        }

        // 空白处: 开始框选
        _marqueeBase = toggle || add ? [.. _selectedKeyframes] : [];
        _marqueeMeterBase = toggle || add ? [.. _selectedMeterBeats] : [];
        _marqueeNodeBase = [.. _selectedNodes];
        _marqueeAdditive = toggle || add;
        if (!toggle && !add)
        {
            _selectedProperties.Clear();
            ClearKeyframeSelection();
        }
        BeginNoteMarquee(keep: toggle || add);
        // 不按修饰键在空白处按下: 取消选中 note (和关键帧一样; 否则之前在预览、判定线编辑区选的 note 会和框到的关键帧一起被复制)
        if (!toggle && !add) Notes.Clear();
        _drag = DragKind.Marquee;
        _marqueeAnchorMs = XToMs(x);
        _marqueeAnchorY = y + ScrollY;
        Invalidate();
    }

    public void GraphPointerMoved(double x, double y, InputModifiers mods)
    {
        _lastX = x;
        _lastY = y;
        _lastMods = mods;
        switch (_drag)
        {
            case DragKind.NoteRowResize:
                ResizeNoteRowTo(y);
                break;
            case DragKind.PendingKeyframeDrag when Math.Abs(x - _pressX) > 2:
                _drag = DragKind.KeyframeDrag;
                _tx = Session.BeginInteractiveEdit("移动关键帧");
                BeginTempoDrag();
                _snapTargets = CollectSnapTargets(
                    excludeKeyframes: _dragItems.Select(d => d.Original).ToHashSet<IKeyframe>(ReferenceEqualityComparer.Instance));
                goto case DragKind.KeyframeDrag;
            case DragKind.PendingLayerMove when Math.Abs(x - _pressX) > 2:
                _drag = DragKind.LayerMove;
                _tx = Session.BeginInteractiveEdit("移动图层");
                goto case DragKind.LayerMove;
            case DragKind.LayerMove:
                MoveLayersTo(x, snap: Snapper.ShouldSnap(mods));
                break;
            case DragKind.PendingTrim when Math.Abs(x - _pressX) > 2:
                _drag = DragKind.Trim;
                _tx = Session.BeginInteractiveEdit(_trimStart ? "修改入点" : "修改出点");
                goto case DragKind.Trim;
            case DragKind.Trim:
                TrimTo(x, snap: Snapper.ShouldSnap(mods));
                break;
            case DragKind.KeyframeDrag:
                DragKeyframesTo(x, snap: Snapper.ShouldSnap(mods));
                break;
            case DragKind.PendingMeterDrag when Math.Abs(x - _pressX) > 2 && _meterDragAnchor is not null:
                BeginMeterDrag();
                goto case DragKind.MeterDrag;
            case DragKind.MeterDrag:
                DragMetersTo(x, snap: Snapper.ShouldSnap(mods));
                break;
            case DragKind.PendingDurationDrag when Math.Abs(x - _pressX) > 2:
                BeginDurationDrag();
                goto case DragKind.DurationDrag;
            case DragKind.DurationDrag:
                DragDurationTo(x, snap: Snapper.ShouldSnap(mods));
                break;
            case DragKind.PendingNoteDrag when Math.Abs(x - _pressX) > 2:
                BeginNoteDrag();
                goto case DragKind.NoteDrag;
            case DragKind.NoteDrag:
                DragNotesTo(x, snap: Snapper.ShouldSnap(mods));
                break;
            case DragKind.PendingHoldTail when Math.Abs(x - _pressX) > 2:
                BeginNoteDrag();
                goto case DragKind.HoldTail;
            case DragKind.HoldTail:
                DragHoldTailTo(x, snap: Snapper.ShouldSnap(mods));
                break;
            case DragKind.Marquee:
                UpdateMarqueeSelection();
                Invalidate();
                break;
            case DragKind.PendingAudioDrag when Math.Abs(x - _pressX) > 2:
                _drag = DragKind.AudioDrag;
                _tx = Session.BeginInteractiveEdit("移动音频");
                _snapTargets = CollectSnapTargets();
                goto case DragKind.AudioDrag;
            case DragKind.AudioDrag:
            {
                // 音频起点吸附到网格、关键帧、note 等 (同旧版, 按住 Shift)
                double start = _audioStart + (x - _pressX) / PxPerMs;
                if (Snapper.ShouldSnap(mods) && Snapper.TrySnap(start, Rulers, PxPerMs, out var at, out _, Playhead.Ms, targets: _snapTargets))
                    start = Rulers.ToMs(at);
                Audio.SetOffset(Math.Round(start));
                break;
            }
        }
    }

    public void GraphPointerReleased(double x, double y, InputModifiers mods)
    {
        if (_drag == DragKind.KeyframeDrag)
        {
            // 拖的是 BPM 关键帧 (冻结网格): 按新的 BPM 重新排布, 抓着的关键帧留在指针下
            EndTempoDrag();
            ResolveKeyframeCollisions();
        }
        if (_drag is DragKind.MeterDrag or DragKind.PendingMeterDrag) EndMeterPress();
        if (_drag is DragKind.KeyframeDrag or DragKind.AudioDrag or DragKind.LayerMove or DragKind.Trim or DragKind.NoteDrag or DragKind.HoldTail
            or DragKind.DurationDrag) _tx?.Commit();
        else if (_drag == DragKind.PendingNoteDrag) ClickNoteWithoutDrag(mods);
        else if (_drag == DragKind.PendingKeyframeDrag && !mods.HasFlag(InputModifiers.Shift))
        {
            // 单击已选中的关键帧 (没有拖动): 只选它
            var hit = HitTestKeyframe(x, y);
            if (hit is { } h && _selectedKeyframes.Count > 1)
            {
                _selectedKeyframes.Clear();
                _selectedKeyframes.Add(h);
                _selectedProperties.Clear();
                if ((RowAtY(y) as PropertyRow)?.Owner is { } owner) SelectOwnerLayers([owner], []);
                DropNotesForNewKeyframes();
                RaiseSelectionChanged();
            }
        }
        EndInteraction();
    }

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

    /// <summary>
    /// 拖动关键帧。拖的有 BPM 关键帧时按设置 (<see cref="TempoDragMode"/>):
    /// 冻结网格时 <see cref="Rulers"/> 是拖动开始时的网格, 指针位置、吸附、整体平移都按画出来的网格算, 落点存成拍
    /// (例如放在第 4 小节线上就是第 4 小节的那一拍); 实时 A 按当前画出来的网格; 实时 B 解出"放上去以后画在指针下"的位置 (<see cref="SolveAnchorUnderPointer"/>)。
    /// </summary>
    private void DragKeyframesTo(double x, bool snap)
    {
        if (_dragAnchor is null) return;
        _pointerCorrection = 0;
        var items = _dragItems.Select(d => d.Original.Time).ToList();
        int grabbed = _dragItems.IndexOf(_dragAnchor);
        RulerGraph rulers;
        TimeRef[] placed;
        if (_tempoDrag && _tempoDragMode == TempoDragMode.KeyframeFollowsPointer)
        {
            // 实时 B 按拖动开始时的映射试放, 其他一起拖的关键帧也按它平移 (和试放一致)
            rulers = _dragStartRulers!;
            placed = GroupTimeDrag.ShiftAll(items, grabbed, SolveAnchorUnderPointer(x - _grabPx, snap), rulers);
        }
        else
        {
            // 按当前的网格: 抓着的 (普通关键帧设置为谁近吸谁时离吸附点最近的) 吸附, 其余等量平移 (见 GroupTimeDrag)。
            // 实时 A 的网格会移动, 按关键帧和指针的像素距离; 其他情况按按下以来指针移动的时间
            rulers = Rulers;
            bool live = _tempoDrag && _tempoDragMode != TempoDragMode.FrozenGrid;
            double ms = live ? XToMs(x - _grabPx) : _dragAnchorMs + XToMs(x) - _pressTimeMs;
            placed = PlaceGroup(items, grabbed, ms, snap, _tempoDrag ? GroupDragSnap.Grabbed : Preferences.GroupDragSnap);
        }
        var targets = _dragItems.Select((d, i) => (d, CoerceDragTime(d.Property, placed[i], rulers))).ToList();
        KeepTempoKeyframesReachable(targets, rulers);
        MoveDragItems(targets);
        AfterTempoDragMove(x);
    }

    /// <summary>把拖动的关键帧移到新时刻 (同一个拖动事务里合并成一步)。</summary>
    private void MoveDragItems(List<(DragItem Item, TimeRef Time)> targets)
    {
        var changes = new List<KeyframeChange>();
        foreach (var (d, t) in targets)
        {
            if (t == d.Current.Time) continue;
            var nk = d.Current.WithTime(t);
            changes.Add(new KeyframeChange(d.Property, d.Current, nk));
            ReplaceSelected(d.Property, d.Current, nk);
            d.Current = nk;
        }
        if (changes.Count > 0) Session.Execute(new KeyframesCommand("移动关键帧", changes, "kf-drag"));
    }

    /// <summary>
    /// 时间线上整组拖动的落点: 第 <paramref name="grabbed"/> 个 (抓着的) 被指针拖到 <paramref name="grabbedMs"/>。
    /// 吸附哪一个: 给了 <paramref name="mode"/> 时按它, 否则按设置 (<see cref="Services.UserPreferences.GroupDragSnap"/>); 谁近吸谁时只看视图里的。
    /// </summary>
    private TimeRef[] PlaceGroup(IReadOnlyList<TimeRef> items, int grabbed, double grabbedMs, bool snap, GroupDragSnap? mode = null) =>
        GroupTimeDrag.Place(Snapper, Rulers, items, grabbed, grabbedMs, snap, mode ?? Preferences.GroupDragSnap,
            DragSnapOptions with { IsCandidate = ms => IsVisibleX(MsToX(ms)) });

    /// <summary>时间线上拖动一个时间的落点 (吸附时吸到网格、<see cref="_snapTargets"/>、游标; 否则放到刻度上)。</summary>
    private TimeRef PlaceTime(double ms, bool snap) => GroupTimeDrag.PlaceOne(Snapper, Rulers, ms, snap, DragSnapOptions);

    /// <summary>时间线上拖动时的吸附参数: 按现在的缩放, 吸附目标是拖动开始时收集的 <see cref="_snapTargets"/> 和游标。</summary>
    private GroupTimeDrag.SnapOptions DragSnapOptions => new(PxPerMs, PlayheadMs: Playhead.Ms, Targets: _snapTargets);

    /// <summary>
    /// 拖动结束时, 同一属性在同一时刻只能有一个关键帧: 拖过去的关键帧覆盖原来在那里的 (同 AE);
    /// 拖动的关键帧彼此落到同一时刻时 (例如跨过 BPM 为 0 的冻结段) 保留拖动锚点那个, 否则保留后面的。
    /// 在拖动的事务里执行, 撤销时一起恢复。
    /// </summary>
    private void ResolveKeyframeCollisions()
    {
        var removed = new List<KeyframeChange>();
        foreach (var group in _dragItems.GroupBy(d => d.Property, ReferenceEqualityComparer.Instance))
        {
            var prop = (IAnimatedProperty)group.Key!;
            var dragged = group.ToList();
            var (kfs, times) = prop.ResolveSorted(Rulers);
            for (int i = 0; i < kfs.Count;)
            {
                int j = i;
                while (j + 1 < kfs.Count && Math.Abs(times[j + 1] - times[i]) <= KeyframeJumps.SameTimeEps) j++;
                if (j > i)
                {
                    var same = Enumerable.Range(i, j - i + 1).Select(k => kfs[k]).ToList();
                    var keep = dragged.FirstOrDefault(d => ReferenceEquals(d, _dragAnchor) && same.Contains(d.Current, ReferenceEqualityComparer.Instance))?.Current
                               ?? same.LastOrDefault(k => dragged.Any(d => ReferenceEquals(d.Current, k)))
                               ?? same[^1];
                    foreach (var k in same)
                        if (!ReferenceEquals(k, keep)) removed.Add(new KeyframeChange(prop, k, null));
                }
                i = j + 1;
            }
        }
        if (removed.Count == 0) return;
        foreach (var r in removed) _selectedKeyframes.Remove(new KeyframeRef(r.Property, r.Old!));
        Session.Execute(new KeyframesCommand("覆盖同一时刻的关键帧", removed));
    }

    /// <summary>框选范围 (内容坐标): 时刻区间和内容 y 区间。由固定的起点和指针当前位置算出。</summary>
    private (double MsA, double MsB, double Top, double Bottom) MarqueeContentRect()
    {
        double ms = XToMs(_lastX), cy = _lastY + ScrollY;
        return (Math.Min(_marqueeAnchorMs, ms), Math.Max(_marqueeAnchorMs, ms),
            Math.Min(_marqueeAnchorY, cy), Math.Max(_marqueeAnchorY, cy));
    }

    private void UpdateMarqueeSelection()
    {
        if (_drag != DragKind.Marquee) return;
        var (msA, msB, top, bottom) = MarqueeContentRect();
        double reachMs = MarqueeKeyframeReach / PxPerMs;
        _selectedKeyframes.Clear();
        _selectedKeyframes.UnionWith(_marqueeBase);
        var owners = new HashSet<JudgeLine>(ReferenceEqualityComparer.Instance);
        foreach (var row in Rows.OfType<PropertyRow>())
        {
            // 关键帧画在行的中线上: 框碰到菱形 (中心 ± 半径) 才算
            double cy = row.Top + row.Height / 2;
            if (cy + MarqueeKeyframeReach < top || cy - MarqueeKeyframeReach > bottom) continue;
            var (kfs, times) = KeyframesOf(row);
            for (int i = 0; i < times.Count; i++)
            {
                if (times[i] < msA - reachMs || times[i] > msB + reachMs) continue;
                _selectedKeyframes.Add(new KeyframeRef(row.Property, kfs[i]));
                if (row.Owner is { } o) owners.Add(o);
            }
        }
        // 框到的关键帧所在的图层也选中 (同 AE); 一个都没框到时保持按下时的图层选择
        _selectedNodes.Clear();
        _selectedNodes.UnionWith(_marqueeNodeBase);
        if (owners.Count > 0) SelectOwnerLayers(owners, _marqueeAdditive ? _marqueeNodeBase : []);
        UpdateMarqueeMeters(msA, msB, top, bottom);
        RaiseSelectionChanged();
        UpdateMarqueeNotes(msA, msB, top, bottom);
    }

    // ================= 时间尺 =================

    /// <summary>
    /// 时间尺按下。<paramref name="onWorkAreaBar"/> 为 true 表示按在时间尺底部的工作区条上:
    /// 按住手柄拖动起止, 按住中间整体移动, 双击恢复为整个合成; 其他位置设置游标。
    /// </summary>
    public void RulerPointerPressed(double x, InputModifiers mods, bool onWorkAreaBar = false, int clickCount = 1)
    {
        _pressX = x;
        _pressTimeMs = XToMs(x);
        _lastX = x;
        _lastMods = mods;
        _rulerDrag = true;
        // 创建尺子状态: 按在把手上时拖动把手 (工作区条上也是: 把手优先于工作区的手柄)
        if (HitTestRulerHandle(x) is >= 0 and var handle)
        {
            BeginRulerHandleDrag(handle);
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
                BeginWorkAreaDrag(zone);
                return;
            }
        }
        _drag = DragKind.Playhead;
        _snapTargets = CollectSnapTargets();
        RulerPointerMoved(x, mods);
    }

    /// <summary>拖动游标 (按住 Shift 吸附, 见 <see cref="SnapPlayhead"/>) 或工作区手柄。</summary>
    public void RulerPointerMoved(double x, InputModifiers mods)
    {
        _lastX = x;
        _lastMods = mods;
        if (_drag == DragKind.WorkArea)
        {
            DragWorkAreaTo(x, snap: Snapper.ShouldSnap(mods));
            return;
        }
        if (_drag == DragKind.RulerHandle)
        {
            DragRulerHandleTo(x, snap: Snapper.ShouldSnap(mods));
            return;
        }
        if (_drag != DragKind.Playhead) return;
        double ms = XToMs(x);
        Playhead.Ms = Grid.ClampTime(mods.HasFlag(InputModifiers.Shift) ? SnapPlayhead(ms) : Grid.QuantizeTime(ms));
    }

    public void RulerPointerReleased()
    {
        if (_drag == DragKind.WorkArea) CommitWorkAreaDrag();
        if (_drag == DragKind.RulerHandle) EndRulerHandleDrag();
        EndInteraction();
    }

    // ================= 通用 =================

    /// <summary>取消当前交互 (Esc、失去鼠标捕获): 拖动中的修改全部回滚。</summary>
    public void CancelInteraction()
    {
        if (_drag == DragKind.AudioScrub && _audioZone == HeaderZone.AudioVolume) Audio.SetVolume(_audioStart);
        if (_drag == DragKind.WorkArea) RestoreWorkArea();
        if (_drag == DragKind.RulerHandle) RestoreRulerHandle();
        if (_drag == DragKind.NoteRowResize && _resizeLine is { } resized) SetNoteRowHeight(resized, _resizeStartHeight);
        if (_drag is DragKind.MeterDrag or DragKind.PendingMeterDrag) CancelMeterDrag();
        if (_tx is not null)
        {
            // 先把选择映射回原关键帧, 再回滚 (回滚会触发清理失效选择)
            foreach (var d in _dragItems) ReplaceSelected(d.Property, d.Current, d.Original);
            _tx.Rollback();
        }
        CancelTempoDrag();
        EndInteraction();
    }

    private void EndInteraction()
    {
        // 拖动 note 行高度结束 (取消时已先恢复原高度): 高度真的变了才算修改
        if (_drag == DragKind.NoteRowResize && _resizeLine is { } resized && NoteRowHeightOf(resized) != _resizeStartHeight)
            Session.MarkViewStateDirty();
        _tx = null;
        _drag = DragKind.None;
        _draftHandle = -1;
        _scrubIn = false;
        _dragItems = [];
        _dragAnchor = null;
        _pressRow = null;
        _snapTargets = null;
        _layerLines = [];
        _layerNotes = [];
        _layerAnchor = null;
        _trimLine = null;
        _noteDrag = [];
        _noteAnchor = null;
        _pressCycleStack = null;
        _resizeLine = null;
        UnfreezeNoteLanes();
        ResetTempoDrag();
        PickWhip = null;
        CurrentDrop = null;
        if (!double.IsNaN(_scrollExtentHoldMs))
        {
            // 拖动合成结尾结束: 滚动范围恢复为新的时长
            _scrollExtentHoldMs = double.NaN;
            ClampScroll();
        }
        Invalidate();
    }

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
        bool hasNodes = _selectedNodes.Count > 0;
        bool hasGroup = _selectedNodes.OfType<LineGroup>().Any();
        var list = new List<TimelineAction>
        {
            new("新建判定线", () => NewLineCommand.Execute(null)),
            new("新建线组", () => NewGroupCommand.Execute(null)),
            TimelineAction.Separator,
            new("重命名", () => { if (row is LineRow or GroupRow) RenameRequested?.Invoke(this, row); }, row is LineRow or GroupRow),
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
            list.Add(new("入点设为开头 (无限)", () => ResetLineEdge(line, start: true), line.Start is not null));
            list.Add(new("出点设为结尾 (无限)", () => ResetLineEdge(line, start: false), line.End is not null));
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
