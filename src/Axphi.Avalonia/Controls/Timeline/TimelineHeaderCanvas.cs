using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Axphi.Input;
using Axphi.Presentation.Input;
using Axphi.Presentation.Timeline;
using P = Axphi.Controls.Timeline.TimelinePalette;

namespace Axphi.Controls.Timeline;

/// <summary>
/// 轨道头: 小三角、标签色、名称; 判定线行有父级关联器 (拖到另一条线上) 和父级下拉;
/// 属性行有表达式按钮 (=)、关键帧导航 (◀ ◆ ▶) 和数值 (可拖动、可点击输入; 游标在双向关键帧上时是 "进入值 → 离开值"),
/// 速度行还有流速模式开关 (实时模式下左边还有 Hold 尾部开关);
/// 表达式行有启用开关和错误标记; 音频行有锁定开关和偏移, 展开后是音量、BPM 和拍号 (拍号行有拍号点导航和游标处的拍号)。
/// </summary>
public sealed class TimelineHeaderCanvas : TimelineCanvasBase
{
    /// <summary>右键请求菜单 (视图负责弹出)。</summary>
    public event EventHandler<(TimelineRow? Row, Point Position)>? ContextMenuRequested;

    protected override double WheelX(Point p) => (ViewModel?.ViewportWidth ?? 0) / 2;

    /// <summary>数值的命中测试按文字本身: 用和绘制相同的字体量宽度。</summary>
    protected override void OnViewModelChanged(TimelineViewModel? vm)
    {
        if (vm is not null) vm.MeasureText = static (text, size) => P.TextOf(text, P.Value, size).Width;
    }

    public override void Render(DrawingContext dc)
    {
        var vm = ViewModel;
        var b = Bounds;
        dc.DrawRectangle(P.HeaderBg, null, new Rect(b.Size));
        if (vm is null) return;

        var layout = vm.Layout;
        double top = vm.ScrollY, bottom = vm.ScrollY + b.Height;
        foreach (var row in vm.Rows)
        {
            if (row.Bottom < top) continue;
            if (row.Top > bottom) break;
            DrawRow(dc, vm, layout, row, row.Top - vm.ScrollY, b.Width);
        }

        // 正在拖动下边缘改高度的 note 行: 高亮那条边
        if (vm.ResizingNoteRowLine is { } resizing && vm.Rows.OfType<NoteRow>().FirstOrDefault(r => ReferenceEquals(r.Line, resizing)) is { } rr)
        {
            double ey = Math.Round(rr.Bottom - vm.ScrollY) - 0.5;
            dc.DrawLine(P.AccentPen, new Point(0, ey), new Point(b.Width, ey));
        }

        if (vm.CurrentDrop is { } drop)
        {
            if (drop.IntoGroup is { } g)
                dc.DrawRectangle(null, P.DropIndicator, new Rect(1, g.Top - vm.ScrollY + 1, b.Width - 2, g.Height - 2));
            else
            {
                double y = Math.Round(drop.IndicatorY - vm.ScrollY);
                dc.DrawLine(P.DropIndicator, new Point(layout.TwirlX(drop.Depth), y), new Point(b.Width, y));
            }
        }

        // 父级关联器拖动中: 从螺旋图标拉一条线到指针
        if (vm.PickWhip is var (fromY, px, py))
        {
            var from = new Point(layout.ParentWhipX + HeaderLayout.NavButtonWidth / 2, fromY - vm.ScrollY);
            dc.DrawLine(P.DropIndicator, from, new Point(px, py));
            if (vm.RowAtY(py) is { } target)
                dc.DrawRectangle(null, P.AccentPen, new Rect(1, target.Top - vm.ScrollY + 0.5, b.Width - 2, target.Height - 1));
        }
    }

    private static void DrawRow(DrawingContext dc, TimelineViewModel vm, HeaderLayout layout, TimelineRow row, double y, double width)
    {
        double cy = y + row.Height / 2;
        // 比默认高的行: 轨道头的内容在第一行 (下面是波形 / 多行表达式 / 拉高的 note 行)
        if (row is AudioVolumeRow or ExpressionRow or NoteRow) cy = y + TimelineViewModel.RowHeight / 2;
        var bg = vm.IsSelected(row) ? P.SelectedRowBg
            : row is PropertyRow or ExpressionRow or MeterRow or AudioVolumeRow ? P.HeaderPropertyBg : P.HeaderBg;
        dc.DrawRectangle(bg, null, new Rect(0, y, width, row.Height));
        dc.DrawLine(P.RowSeparator, new Point(0, y + row.Height - 0.5), new Point(width, y + row.Height - 0.5));

        double tx = layout.TwirlX(row.Depth);
        if (row.CanExpand)
            P.DrawAt(dc, row.IsExpanded ? P.TwirlExpanded : P.TwirlCollapsed, P.Twirl, null, tx + 5, cy);

        double lx = layout.LabelX(row.Depth);
        switch (row)
        {
            case LineRow l:
                dc.DrawRectangle(P.Label(l.LabelIndex), null, new Rect(lx + 2, cy - 5, 10, 10), 2, 2);
                break;
            case GroupRow:
                P.DrawAt(dc, P.FolderIcon, P.Folder, null, lx + 7, cy);
                break;
            case AudioRow:
                dc.DrawText(P.TextOf("♪", P.TextDim, 13), new Point(lx + 2, cy - 9));
                break;
            case NoteRow:
                P.DrawAt(dc, P.Diamond, P.NoteTick, null, lx + 7, cy);
                break;
        }

        double nameX = layout.NameX(row.Depth);
        if (row is PropertyRow p)
        {
            double nameRight = layout.NavX - 6;
            if (TimelineViewModel.IsSpeedModeRow(p))
            {
                // 流速模式开关 (点击切换)
                double sx = layout.SpeedModeX;
                bool holdTail = TimelineViewModel.ShowsHoldTail(p);
                P.DrawTextClipped(dc, P.TextOf(p.Name, P.TextDim), nameX - 18, cy, holdTail ? layout.HoldTailX - 2 : sx - 4);
                dc.DrawRectangle(P.SpeedModeBg, null, new Rect(sx, cy - 8, HeaderLayout.SpeedModeWidth, 16), 3, 3);
                var mode = P.TextOf(TimelineViewModel.SpeedModeName(p.Owner!.SpeedMode), P.Value, 11);
                dc.DrawText(mode, new Point(Math.Round(sx + (HeaderLayout.SpeedModeWidth - mode.Width) / 2), Math.Round(cy - mode.Height / 2)));
                if (holdTail)
                {
                    // Hold 尾部开关 (实时模式): "变化" 官谱表达不了, 用警示的黄色
                    double hx = layout.HoldTailX;
                    var tailMode = p.Owner!.HoldTail;
                    bool varying = tailMode == Axphi.Core.Model.HoldTailMode.Varying;
                    dc.DrawRectangle(P.SpeedModeBg, null, new Rect(hx, cy - 8, HeaderLayout.HoldTailWidth, 16), 3, 3);
                    var tail = P.TextOf(TimelineViewModel.HoldTailName(tailMode), varying ? P.ExpressionWarning : P.Value, 10);
                    dc.DrawText(tail, new Point(Math.Round(hx + (HeaderLayout.HoldTailWidth - tail.Width) / 2), Math.Round(cy - tail.Height / 2)));
                }
            }
            else
            {
                P.DrawTextClipped(dc, P.TextOf(p.Name, P.TextDim), nameX - 18, cy, nameRight);
            }

            bool animated = p.Property.IsAnimated;
            var keyAtPlayhead = animated ? vm.KeyframeAtPlayhead(p) : null;
            bool atPlayhead = keyAtPlayhead is not null;
            double nx = layout.NavX + HeaderLayout.NavButtonWidth / 2;
            if (animated) P.DrawAt(dc, P.NavPrev, P.TextDim, null, nx, cy);
            double dx = nx + HeaderLayout.NavButtonWidth;
            // 关键帧表达式: 和关键帧区域一样, 表达式颜色的描边 + 小圆点
            var kfExpr = keyAtPlayhead is null ? KeyframeExpressionState.None : vm.KeyframeExpressionStateOf(p.Property, keyAtPlayhead);
            var navPen = kfExpr switch
            {
                KeyframeExpressionState.Active => P.KeyframeExpressionOutline,
                KeyframeExpressionState.Error => P.KeyframeExpressionErrorOutline,
                _ => atPlayhead ? null : P.RulerTick,
            };
            P.DrawAt(dc, P.NavDiamond, atPlayhead ? P.Accent : null, navPen, dx, cy);
            // 双向关键帧: 和关键帧区域一样, 菱形中间一道缝
            if (keyAtPlayhead is { IsSplit: true }) dc.DrawLine(P.SplitSeam, new Point(dx, cy - 4.5), new Point(dx, cy + 4.5));
            if (kfExpr != KeyframeExpressionState.None)
                P.DrawExpressionDots(dc, keyAtPlayhead!, kfExpr == KeyframeExpressionState.Error, dx, cy, 2.2, keyAtPlayhead!.IsSplit ? 1.2 : 1.5);
            if (animated) P.DrawAt(dc, P.NavNext, P.TextDim, null, nx + HeaderLayout.NavButtonWidth * 2, cy);

            // 表达式按钮: 没有表达式时很淡; 启用时橙红色 (值也是), 出错时换成错误图标 (同问题栏)
            var state = p.ExpressionTarget is null ? ExpressionState.None : vm.ExpressionStateOf(p);
            if (state == ExpressionState.Error) ProblemIcon.Draw(dc, ProblemIconKind.Error, new Point(tx + 5, cy), 11);
            else if (p.ExpressionTarget is not null)
            {
                var brush = state switch
                {
                    ExpressionState.Active => P.ExpressionValue,
                    ExpressionState.Disabled => P.TextDim,
                    _ => P.ExpressionMarkIdle,
                };
                DrawGlyph(dc, "=", brush, tx + 5, cy);
            }
            bool split = vm.SplitKeyframeAtPlayhead(p) is not null;
            // 双向关键帧上是 "进入值 → 离开值" (表达式启用时不会分开)
            var valueBrush = state == ExpressionState.Active && !split ? P.ExpressionValue : P.Value;
            if (split)
            {
                var arrow = P.TextOf("→", P.TextDim, 11);
                dc.DrawText(arrow, new Point(Math.Round(layout.SplitArrowX + (HeaderLayout.SplitArrowWidth - arrow.Width) / 2), Math.Round(cy - arrow.Height / 2)));
            }
            DrawValues(dc, vm, row, valueBrush, cy);
        }
        else if (row is ExpressionRow e)
        {
            // 启用开关 (= / ≠)、"表达式: 属性名"、状态
            bool enabled = e.Target.ExpressionEnabled;
            DrawGlyph(dc, enabled ? "=" : "≠", enabled ? P.ExpressionValue : P.TextDim, tx + 5, cy);
            P.DrawTextClipped(dc, P.TextOf(e.Name, P.TextDim), lx, cy, layout.ValueX - 6);
            if (!enabled)
                P.DrawTextClipped(dc, P.TextOf("已停用", P.TextDim), layout.ValueX, cy, width - 4);
            else if (vm.ExpressionErrorOf(e.PropertyRow) is not null)
            {
                ProblemIcon.Draw(dc, ProblemIconKind.Error, new Point(layout.ValueX + 6, cy), 12);
                P.DrawTextClipped(dc, P.TextOf("表达式出错", P.ErrorText), layout.ValueX + 16, cy, width - 4);
            }
        }
        else if (row is AudioRow)
        {
            DrawAudioRow(dc, vm, layout, row, cy, nameX, width);
        }
        else if (row is AudioVolumeRow)
        {
            // 音量 (音频的子行, 同属性行缩进): 下面的关键帧区域是波形
            P.DrawTextClipped(dc, P.TextOf(row.Name, P.TextDim), nameX - 18, cy, layout.ValueX - 4);
            DrawValues(dc, vm, row, P.Value, cy);
        }
        else if (row is MeterRow)
        {
            // 拍号 (音频的子行, 在 BPM 下面): 拍号点导航 ◀ ◆ ▶ + 游标处的拍号 (点击输入)
            P.DrawTextClipped(dc, P.TextOf(row.Name, P.TextDim), nameX - 18, cy, layout.NavX - 6);
            bool hasChanges = vm.Meters.HasChanges;
            bool atPlayhead = vm.MeterPointAtPlayhead() >= 0;
            double nx = layout.NavX + HeaderLayout.NavButtonWidth / 2;
            if (hasChanges) P.DrawAt(dc, P.NavPrev, P.TextDim, null, nx, cy);
            P.DrawAt(dc, P.NavDiamond, atPlayhead ? P.Accent : null, atPlayhead ? null : P.RulerTick, nx + HeaderLayout.NavButtonWidth, cy);
            if (hasChanges) P.DrawAt(dc, P.NavNext, P.TextDim, null, nx + HeaderLayout.NavButtonWidth * 2, cy);
            DrawValues(dc, vm, row, P.Value, cy);
        }
        else if (row is LineRow l)
        {
            P.DrawTextClipped(dc, P.TextOf(row.Name, P.Text), nameX, cy, layout.EditLineX - 4);
            // 编辑判定线 (放 note) 按钮: 正在编辑的线高亮
            bool editing = ReferenceEquals(vm.EditingLine, l.Line);
            dc.DrawRectangle(editing ? P.EditLineActiveBg : P.SpeedModeBg, null,
                new Rect(layout.EditLineX, cy - 8, HeaderLayout.EditLineWidth, 16), 3, 3);
            P.DrawAt(dc, P.Pencil, editing ? P.Text : P.TextDim, null, layout.EditLineX + HeaderLayout.EditLineWidth / 2, cy + 0.5);
            // 父级关联器 (螺旋) + 父级名称 (点击弹出下拉)
            var c = new Point(layout.ParentWhipX + HeaderLayout.NavButtonWidth / 2, cy);
            dc.DrawEllipse(null, P.WhipPen, c, 5, 5);
            dc.DrawEllipse(null, P.WhipPen, c, 2.5, 2.5);
            bool hasParent = l.Line.ParentId is not null;
            P.DrawTextClipped(dc, P.TextOf(vm.ParentName(l.Line), hasParent ? P.Value : P.TextDim), layout.ValueX, cy, width - 16);
            P.DrawAt(dc, P.TwirlExpanded, P.TextDim, null, width - 9, cy);
        }
        else
        {
            P.DrawTextClipped(dc, P.TextOf(row.Name, P.Text), nameX, cy, width - 6);
        }
    }

    /// <summary>
    /// 画一行的数值 (<see cref="TimelineViewModel.ValueSlots"/>): 数字用 <paramref name="brush"/>, 单位符号 (%、°、ms) 用暗色。
    /// 游标在双向关键帧上时进入值靠右、离开值靠左, 贴着中间的箭头。太长时裁掉。
    /// </summary>
    private static void DrawValues(DrawingContext dc, TimelineViewModel vm, TimelineRow row, IBrush brush, double cy)
    {
        foreach (var slot in vm.ValueSlots(row))
        {
            if (slot.Toggle is { } on) DrawToggleBox(dc, on, slot.X - HeaderValueSlot.ToggleBoxWidth + 1, cy);
            // 来自关键帧表达式的值用表达式颜色
            var number = P.TextOf(slot.Number, slot.IsExpression ? P.ExpressionValue : brush, slot.FontSize);
            var unit = slot.Unit.Length > 0 ? P.TextOf(slot.Unit, P.TextDim, slot.FontSize) : null;
            double w = number.Width + (unit is null ? 0 : TimelineViewModel.UnitGap + unit.Width);
            double x = slot.TextX(w);
            P.DrawTextClipped(dc, number, x, cy, slot.MaxRight);
            if (unit is not null) P.DrawTextClipped(dc, unit, x + number.Width + TimelineViewModel.UnitGap, cy, slot.MaxRight);
        }
    }

    /// <summary>开关的勾选框 (12×12, 左边缘 <paramref name="x"/>): 开时蓝底白勾, 关时只有边框。</summary>
    private static void DrawToggleBox(DrawingContext dc, bool on, double x, double cy)
    {
        var box = new Rect(Math.Round(x) + 0.5, Math.Round(cy - 6) + 0.5, 12, 12);
        dc.DrawRectangle(on ? P.Accent : null, on ? null : P.ToggleBoxBorder, box, 2, 2);
        if (on) P.DrawAt(dc, P.ToggleCheck, null, P.ToggleCheckPen, box.X, box.Y);
    }

    private static void DrawGlyph(DrawingContext dc, string glyph, IBrush brush, double cx, double cy)
    {
        var ft = P.TextOf(glyph, brush, 13);
        dc.DrawText(ft, new Point(Math.Round(cx - ft.Width / 2), Math.Round(cy - ft.Height / 2)));
    }

    private static void DrawAudioRow(DrawingContext dc, TimelineViewModel vm, HeaderLayout layout, TimelineRow row, double cy, double nameX, double width)
    {
        var audio = vm.Audio;
        P.DrawTextClipped(dc, P.TextOf(row.Name, P.Text), nameX, cy, layout.NavX - 4);
        bool locked = audio.IsLocked;
        P.DrawAt(dc, locked ? P.LockClosed : P.LockOpen, locked ? P.Accent : P.TextDim, null,
            layout.NavX + HeaderLayout.NavButtonWidth * 1.5, cy);
        DrawValues(dc, vm, row, locked ? P.TextDim : P.Value, cy);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var vm = ViewModel;
        if (vm is null || TryBeginPan(e)) return;
        Focus();
        var p = e.GetPosition(this);
        var button = ButtonOf(e);
        vm.HeaderPointerPressed(p.X, p.Y, Mods(e.KeyModifiers), button, e.ClickCount);
        if (button == PointerButton.Left)
        {
            e.Pointer.Capture(this);
            // 拖动数值时光标在屏幕边缘回环 (同数值框): 交给视图模型的是累加出来的"虚拟" x, 不受瞬移影响
            var screen = this.PointToScreen(p);
            _wrap.Begin(screen.X, screen.Y, CursorWarp.AreaAt(this, screen));
            _scrubX = p.X;
        }
        e.Handled = true;
    }

    private readonly WrapScrubTracker _wrap = new() { Log = CursorWarp.Log };
    private double _scrubX;

    /// <summary>拖动表头数值时的 x: 按屏幕位移累加 (光标回环后照样连续); 其他拖动用真实位置。</summary>
    private double ScrubX(TimelineViewModel vm, Point p)
    {
        if (!vm.IsHeaderScrubbing) return p.X;
        var screen = this.PointToScreen(p);
        var move = _wrap.Move(screen.X, screen.Y);
        _scrubX += move.DeltaX / (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
        if (move.Warp)
        {
            var target = new PixelPoint((int)Math.Round(move.WarpX), (int)Math.Round(move.WarpY));
            if (CursorWarp.TryMoveTo(target, out var landed)) _wrap.Warped(landed.X, landed.Y);
            else _wrap.WarpFailed();
        }
        return _scrubX;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var vm = ViewModel;
        if (vm is null || TryPan(e)) return;
        var p = e.GetPosition(this);
        vm.HeaderPointerMoved(ScrubX(vm, p), p.Y, Mods(e.KeyModifiers));
        if (vm.IsInteracting) return;
        if (vm.HitTestNoteRowEdge(p.Y) is not null)
        {
            Cursor = VResizeCursor;
            SetTip(NoteRowEdgeTip);
            return;
        }
        var (row, zone) = vm.HitTestHeader(p.X, p.Y);
        Cursor = zone switch
        {
            HeaderZone.Value0 when row is MeterRow => HandCursor,
            HeaderZone.Value0 or HeaderZone.Value1 or HeaderZone.InValue0 or HeaderZone.InValue1
                or HeaderZone.AudioOffset or HeaderZone.AudioVolume => ResizeCursor,
            HeaderZone.ParentWhip or HeaderZone.ParentMenu or HeaderZone.SpeedMode or HeaderZone.HoldTail or HeaderZone.EditLine => HandCursor,
            HeaderZone.ExpressionToggle or HeaderZone.ExpressionEnable => HandCursor,
            _ => Cursor.Default,
        };
        SetTip(zone switch
        {
            HeaderZone.ExpressionToggle => "表达式: 单击添加 / 启用 / 停用, Alt+单击删除",
            HeaderZone.ExpressionEnable => "启用 / 停用表达式",
            HeaderZone.HoldTail when row is PropertyRow { Owner: { } tailLine } => TimelineViewModel.HoldTailTooltip(tailLine.HoldTail),
            HeaderZone.EditLine => "编辑判定线: 打开判定线编辑区, 在里面放置 note (Q Tap  W Hold  E Drag  R Flick) · 正在编辑的线再点一次退出编辑",
            HeaderZone.KeyframeToggle when row is MeterRow => "在游标处添加 / 删除拍号点 (游标在小节中间时, 这一小节在这里被截短)",
            HeaderZone.Value0 when row is MeterRow => "游标处的拍号: 单击输入 (例如 3/4、6/8)。右键菜单: 设置拍号、变成连音",
            _ when row is MeterRow => "拍号: 只决定小节怎么分组, 不改变任何时间。右键菜单: 设置拍号、变成连音",
            HeaderZone.InValue0 or HeaderZone.InValue1 or HeaderZone.Value0 or HeaderZone.Value1 or HeaderZone.KeyframeToggle
                when row is PropertyRow kp && vm.KeyframeAtPlayhead(kp) is { HasExpression: true } kk =>
                vm.KeyframeExpressionTooltip(kp, kk),
            HeaderZone.KeyframeToggle when row is PropertyRow { Property.SupportsSplitKeyframes: true } =>
                "在当前时间添加 / 删除关键帧 (Alt+单击: 添加 / 删除表达式)。右键: 转为双向关键帧 (这一时刻从进入值跳到离开值)",
            HeaderZone.KeyframeToggle => "在当前时间添加 / 删除关键帧 (Alt+单击: 添加 / 删除表达式)",
            HeaderZone.Value0 or HeaderZone.Value1 or HeaderZone.InValue0 or HeaderZone.InValue1
                when row is PropertyRow sr && vm.IsSignScale(sr) =>
                "缩放 (合法模式): 只能是 100% 或 -100% (翻转)。单击翻转; 拖动: 向左 -100%, 向右 100%。任意缩放需要打开非法模式",
            HeaderZone.InValue0 or HeaderZone.InValue1 => "进入值: 到达这一时刻之前的值。左右拖动或单击输入",
            HeaderZone.Value0 or HeaderZone.Value1 when row is PropertyRow sp && vm.SplitKeyframeAtPlayhead(sp) is not null =>
                "离开值: 这一时刻起的值。左右拖动或单击输入",
            _ when row is ExpressionRow er => vm.ExpressionTooltip(er),
            _ when row is PropertyRow pr && vm.ExpressionErrorOf(pr) is { } err => err,
            _ => null,
        });
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var vm = ViewModel;
        if (vm is null || TryEndPan(e)) return;
        var p = e.GetPosition(this);
        if (e.InitialPressMouseButton == MouseButton.Right)
        {
            ContextMenuRequested?.Invoke(this, (vm.RowAtY(p.Y), p));
            return;
        }
        vm.HeaderPointerReleased(vm.IsHeaderScrubbing ? _scrubX : p.X, p.Y, Mods(e.KeyModifiers));
        e.Pointer.Capture(null);
    }
}
