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
/// 速度行还有流速模式开关;
/// 表达式行有启用开关和错误标记; 拍号行有拍号点导航和游标处的拍号。
/// </summary>
public sealed class TimelineHeaderCanvas : TimelineCanvasBase
{
    /// <summary>右键请求菜单 (视图负责弹出)。</summary>
    public event EventHandler<(TimelineRow? Row, Point Position)>? ContextMenuRequested;

    protected override double WheelX(Point p) => (ViewModel?.ViewportWidth ?? 0) / 2;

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
        if (row is AudioRow && row.IsExpanded || row is ExpressionRow) cy = y + TimelineViewModel.RowHeight / 2;
        var bg = vm.IsSelected(row) ? P.SelectedRowBg : row is PropertyRow or ExpressionRow or MeterRow ? P.HeaderPropertyBg : P.HeaderBg;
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
            if (p.Owner is null)
            {
                // 谱面级属性 (BPM): 和图层一样顶格显示
                dc.DrawText(P.TextOf("♩", P.TextDim, 13), new Point(lx + 2, cy - 9));
                P.DrawTextClipped(dc, P.TextOf(p.Name, P.Text), nameX, cy, nameRight);
            }
            else if (TimelineViewModel.IsSpeedModeRow(p))
            {
                // 流速模式开关 (点击切换)
                double sx = layout.SpeedModeX;
                P.DrawTextClipped(dc, P.TextOf(p.Name, P.TextDim), nameX - 18, cy, sx - 4);
                dc.DrawRectangle(P.SpeedModeBg, null, new Rect(sx, cy - 8, HeaderLayout.SpeedModeWidth, 16), 3, 3);
                var mode = P.TextOf(TimelineViewModel.SpeedModeName(p.Owner!.SpeedMode), P.Value, 11);
                dc.DrawText(mode, new Point(Math.Round(sx + (HeaderLayout.SpeedModeWidth - mode.Width) / 2), Math.Round(cy - mode.Height / 2)));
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
            P.DrawAt(dc, P.NavDiamond, atPlayhead ? P.Accent : null, atPlayhead ? null : P.RulerTick, dx, cy);
            // 双向关键帧: 和关键帧区域一样, 菱形中间一道缝
            if (keyAtPlayhead is { IsSplit: true }) dc.DrawLine(P.SplitSeam, new Point(dx, cy - 4.5), new Point(dx, cy + 4.5));
            if (animated) P.DrawAt(dc, P.NavNext, P.TextDim, null, nx + HeaderLayout.NavButtonWidth * 2, cy);

            var value = vm.CurrentValue(p);
            // 表达式按钮: 没有表达式时很淡; 启用时橙红色 (值也是), 出错时换成警告标记
            var state = p.ExpressionTarget is null ? ExpressionState.None : vm.ExpressionStateOf(p);
            if (p.ExpressionTarget is not null)
            {
                var (glyph, brush) = state switch
                {
                    ExpressionState.Active => ("=", P.ExpressionValue),
                    ExpressionState.Error => ("⚠", P.ExpressionWarning),
                    ExpressionState.Disabled => ("=", P.TextDim),
                    _ => ("=", P.ExpressionMarkIdle),
                };
                DrawGlyph(dc, glyph, brush, tx + 5, cy);
            }
            var valueBrush = state == ExpressionState.Active ? P.ExpressionValue : P.Value;
            int comps = ValueFormat.ScrubComponents(p.Property.ValueType);
            if (vm.SplitKeyframeAtPlayhead(p) is { BoxedInValue: { } inValue } split)
            {
                DrawSplitValues(dc, layout, p, inValue, split.BoxedValue, comps, cy);
            }
            else if (comps == 2 && value is Core.Mathematics.Vec2 v)
            {
                var (x0, w0) = layout.ValueComponent(0, 2);
                var (x1, w1) = layout.ValueComponent(1, 2);
                P.DrawTextClipped(dc, P.TextOf(TimeFormat.Number(v.X), valueBrush), x0, cy, x0 + w0 - 4);
                P.DrawTextClipped(dc, P.TextOf(TimeFormat.Number(v.Y), valueBrush), x1, cy, x1 + w1 - 4);
            }
            else
            {
                string text = ValueFormat.Format(value) + (p.Id == "rotation" ? "°" : "");
                P.DrawTextClipped(dc, P.TextOf(text, valueBrush), layout.ValueX, cy, width - 4);
            }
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
                P.DrawTextClipped(dc, P.TextOf("⚠ 表达式出错", P.ExpressionWarning), layout.ValueX, cy, width - 4);
        }
        else if (row is AudioRow)
        {
            DrawAudioRow(dc, vm, layout, row, y, cy, nameX, width);
        }
        else if (row is MeterRow)
        {
            // 拍号 (谱面级, 同 BPM 顶格): 拍号点导航 ◀ ◆ ▶ + 游标处的拍号 (点击输入)
            dc.DrawText(P.TextOf("¾", P.TextDim, 13), new Point(lx + 2, cy - 9));
            P.DrawTextClipped(dc, P.TextOf(row.Name, P.Text), nameX, cy, layout.NavX - 6);
            bool hasChanges = vm.Meters.HasChanges;
            bool atPlayhead = vm.MeterPointAtPlayhead() >= 0;
            double nx = layout.NavX + HeaderLayout.NavButtonWidth / 2;
            if (hasChanges) P.DrawAt(dc, P.NavPrev, P.TextDim, null, nx, cy);
            P.DrawAt(dc, P.NavDiamond, atPlayhead ? P.Accent : null, atPlayhead ? null : P.RulerTick, nx + HeaderLayout.NavButtonWidth, cy);
            if (hasChanges) P.DrawAt(dc, P.NavNext, P.TextDim, null, nx + HeaderLayout.NavButtonWidth * 2, cy);
            P.DrawTextClipped(dc, P.TextOf(vm.SignatureAtPlayhead.ToString(), P.Value), layout.ValueX, cy, width - 4);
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
    /// 游标在双向关键帧上: "进入值 → 离开值", 两边都是可拖动的数值 (Vec2 每边两个分量, 字号小一点以免挤不下)。
    /// 进入值靠右、离开值靠左, 贴着中间的箭头。
    /// </summary>
    private static void DrawSplitValues(DrawingContext dc, HeaderLayout layout, PropertyRow p, object inValue, object outValue, int comps, double cy)
    {
        var arrow = P.TextOf("→", P.TextDim, 11);
        dc.DrawText(arrow, new Point(Math.Round(layout.SplitArrowX + (HeaderLayout.SplitArrowWidth - arrow.Width) / 2), Math.Round(cy - arrow.Height / 2)));
        string suffix = p.Id == "rotation" ? "°" : "";
        for (int side = 0; side < 2; side++)
        {
            bool isIn = side == 0;
            var value = isIn ? inValue : outValue;
            if (comps == 2 && value is Core.Mathematics.Vec2 v)
            {
                for (int i = 0; i < 2; i++)
                {
                    var (x, w) = layout.SplitValueComponent(isIn, i, 2);
                    DrawSplitText(dc, P.TextOf(TimeFormat.Number(i == 0 ? v.X : v.Y), P.Value, 11), x, w, cy, isIn);
                }
            }
            else
            {
                var (x, w) = layout.SplitValueComponent(isIn, 0, 1);
                DrawSplitText(dc, P.TextOf(ValueFormat.Format(value) + suffix, P.Value), x, w, cy, isIn);
            }
        }
    }

    /// <summary>在数值框里画文字: 靠右 (进入值) 或靠左 (离开值), 太长时裁掉。</summary>
    private static void DrawSplitText(DrawingContext dc, FormattedText ft, double x, double w, double cy, bool alignRight)
    {
        double right = x + w - 3;
        double left = alignRight ? Math.Max(x, right - ft.Width) : x;
        P.DrawTextClipped(dc, ft, left, cy, right);
    }

    private static void DrawGlyph(DrawingContext dc, string glyph, IBrush brush, double cx, double cy)
    {
        var ft = P.TextOf(glyph, brush, 13);
        dc.DrawText(ft, new Point(Math.Round(cx - ft.Width / 2), Math.Round(cy - ft.Height / 2)));
    }

    private static void DrawAudioRow(DrawingContext dc, TimelineViewModel vm, HeaderLayout layout, TimelineRow row, double y, double cy, double nameX, double width)
    {
        var audio = vm.Audio;
        P.DrawTextClipped(dc, P.TextOf(row.Name, P.Text), nameX, cy, layout.NavX - 4);
        bool locked = audio.IsLocked;
        P.DrawAt(dc, locked ? P.LockClosed : P.LockOpen, locked ? P.Accent : P.TextDim, null,
            layout.NavX + HeaderLayout.NavButtonWidth * 1.5, cy);
        string offset = (audio.OffsetMs >= 0 ? "+" : "") + TimeFormat.Number(audio.OffsetMs) + " ms";
        P.DrawTextClipped(dc, P.TextOf(offset, locked ? P.TextDim : P.Value), layout.ValueX, cy, width - 4);
        if (!row.IsExpanded) return;

        double cy2 = y + TimelineViewModel.RowHeight * 1.5;
        P.DrawTextClipped(dc, P.TextOf("音量", P.TextDim), nameX, cy2, layout.ValueX - 4);
        P.DrawTextClipped(dc, P.TextOf(Math.Round(audio.Volume * 100) + "%", P.Value), layout.ValueX, cy2, width - 4);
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

    private readonly WrapScrubTracker _wrap = new();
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
        var (row, zone) = vm.HitTestHeader(p.X, p.Y);
        Cursor = zone switch
        {
            HeaderZone.Value0 when row is MeterRow => HandCursor,
            HeaderZone.Value0 or HeaderZone.Value1 or HeaderZone.InValue0 or HeaderZone.InValue1
                or HeaderZone.AudioOffset or HeaderZone.AudioVolume => ResizeCursor,
            HeaderZone.ParentWhip or HeaderZone.ParentMenu or HeaderZone.SpeedMode or HeaderZone.EditLine => HandCursor,
            HeaderZone.ExpressionToggle or HeaderZone.ExpressionEnable => HandCursor,
            _ => Cursor.Default,
        };
        SetTip(zone switch
        {
            HeaderZone.ExpressionToggle => "表达式: 单击添加 / 启用 / 停用, Alt+单击删除",
            HeaderZone.ExpressionEnable => "启用 / 停用表达式",
            HeaderZone.EditLine => "编辑判定线: 打开判定线编辑区, 在里面放置 note (Q Tap  W Hold  E Drag  R Flick)",
            HeaderZone.KeyframeToggle when row is MeterRow => "在游标处 (最近的小节线) 添加 / 删除拍号点",
            HeaderZone.Value0 when row is MeterRow => "游标处的拍号: 单击输入 (例如 3/4、6/8)。右键菜单: 设置拍号、变成连音",
            _ when row is MeterRow => "拍号: 只决定小节怎么分组, 不改变任何时间。右键菜单: 设置拍号、变成连音",
            HeaderZone.KeyframeToggle when row is PropertyRow { Property.SupportsSplitKeyframes: true } =>
                "在当前时间添加 / 删除关键帧 (Alt+单击: 添加 / 删除表达式)。右键: 转为双向关键帧 (这一时刻从进入值跳到离开值)",
            HeaderZone.KeyframeToggle => "在当前时间添加 / 删除关键帧 (Alt+单击: 添加 / 删除表达式)",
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
