using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Axphi.Input;
using Axphi.Presentation.Input;
using Axphi.Presentation.Timeline;
using P = Axphi.Controls.Timeline.TimelinePalette;

namespace Axphi.Controls.Timeline;

/// <summary>
/// 尺子道 (时间尺正下方, 横跨轨道头和关键帧区域): 左边轨道头的位置是 "▾ 尺子" (点击展开 / 收起), 右边最上面是母尺,
/// 每把派生尺子 (连音尺等) 画成它自己颜色的梯子挂在下面 (见 <see cref="TimelineViewModel"/> 的尺子道部分), 只写等分数。
/// 单击数字设为显示尺, 单击尺子选中 (Esc 取消); 悬停显示范围和等分方式; 右键菜单改等分数、删除 (空白处同时间尺的右键菜单);
/// 拖动尺子整体移动落点, 拖两端只移动那一端。自由尺画成没有刻度的横条, 左边写 "自由"。等着确认删除时要删的尺子画成红色。
/// 有 BPM 曲线时最下面一排是曲线生成的等分尺 (淡色, 只显示; 右键是这段曲线的菜单)。
/// 逻辑都在 <see cref="TimelineViewModel"/> (RulerLane); 这里只负责绘制和转交指针。ViewModel 取自 DataContext。高度跟着排数变。
/// </summary>
public sealed class TimelineRulerLaneCanvas : TimelineCanvasBase
{
    private static readonly IBrush LaneBg = new ImmutableSolidColorBrush(Color.Parse("#1C1C1C"));
    private static readonly IPen BorderPen = new ImmutablePen(Color.Parse("#141414").ToUInt32(), 1);
    private static readonly IPen BarLinePen = new ImmutablePen(Color.Parse("#262626").ToUInt32(), 1);
    private static readonly Geometry ArrowUp = Geometry.Parse("M 0,0 L 2.5,4 L -2.5,4 Z");

    private double _lastHeight = -1;

    /// <summary>轨道头的宽度 (尺子道左边那一块; 时间坐标从它右边开始)。</summary>
    private double HeaderWidth => ViewModel?.HeaderWidth ?? 330;

    protected override bool IsRuler => true;

    protected override double WheelX(Point p) => p.X - HeaderWidth;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        ViewModel = DataContext as TimelineViewModel;
    }

    protected override void OnViewModelChanged(TimelineViewModel? vm)
    {
        if (vm is not null) vm.Invalidated += (_, _) => { if (ReferenceEquals(ViewModel, vm)) UpdateHeight(); };
        UpdateHeight();
    }

    private void UpdateHeight()
    {
        double h = ViewModel?.RulerLaneHeight ?? TimelineViewModel.RulerLaneCollapsedHeight;
        if (h == _lastHeight) return;
        _lastHeight = h;
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsFinite(availableSize.Width) ? availableSize.Width : 0, ViewModel?.RulerLaneHeight ?? TimelineViewModel.RulerLaneCollapsedHeight);

    public override void Render(DrawingContext dc)
    {
        var vm = ViewModel;
        var b = Bounds;
        dc.DrawRectangle(LaneBg, null, new Rect(b.Size));
        if (vm is null) return;
        double hw = HeaderWidth;
        bool expanded = vm.RulerLaneExpanded;

        // 轨道头部分: ▾ 尺子 (N 把)
        dc.DrawRectangle(P.HeaderBg, null, new Rect(0, 0, hw, b.Height));
        var twirl = expanded ? P.TwirlExpanded : P.TwirlCollapsed;
        double cy = expanded ? TimelineViewModel.RulerLaneLineY(TimelineViewModel.RulerLaneMotherRow) - 5 : b.Height / 2;
        P.DrawAt(dc, twirl, P.Twirl, null, 12, Math.Round(cy) + 0.5);
        int count = vm.DerivedRulerCount;
        var title = P.TextOf(count > 0 ? $"尺子  {count} 把" : "尺子", P.TextDim, 10);
        dc.DrawText(title, new Point(24, Math.Round(cy - title.Height / 2)));
        dc.DrawLine(BorderPen, new Point(hw - 0.5, 0), new Point(hw - 0.5, b.Height));

        double width = Math.Max(0, b.Width - hw);
        using (dc.PushClip(new Rect(hw, 0, width, b.Height)))
        using (dc.PushTransform(Matrix.CreateTranslation(hw, 0)))
        {
            // 小节线 (很淡; 被别的显示尺代替的不画)
            foreach (var g in vm.BeatGrid())
            {
                if (g.Level < 3 || g.Covered) continue;
                double x = Math.Round(g.X) + 0.5;
                dc.DrawLine(BarLinePen, new Point(x, 0), new Point(x, b.Height));
            }

            if (expanded) DrawExpanded(dc, vm, width);
            else DrawCollapsed(dc, vm, width, b.Height);

            // 正在创建的尺子: 两个把手的线 (新尺子将用的颜色)
            if (vm.RulerDraftViewData() is { } draft)
            {
                var ink = P.RulerColor(draft.ColorIndex);
                foreach (double hx in new[] { draft.X0, draft.X1 })
                {
                    double x = Math.Round(hx) + 0.5;
                    if (x >= 0 && x <= width) dc.DrawLine(ink.Handle, new Point(x, 0), new Point(x, b.Height));
                }
            }

            var (ws, we) = vm.WorkAreaMs;
            P.DimOutside(dc, vm.MsToX(ws), vm.MsToX(we), width, b.Height);
            double px = Math.Round(vm.MsToX(vm.Playhead.Ms)) + 0.5;
            if (px >= 0 && px <= width) dc.DrawLine(P.Playhead, new Point(px, 0), new Point(px, b.Height));
        }
        dc.DrawLine(BorderPen, new Point(0, b.Height - 0.5), new Point(b.Width, b.Height - 0.5));
    }

    /// <summary>
    /// 展开: 最上面母尺 (一条线和它的小刻度, 左端短名字), 下面每把尺子画成梯子: 一条横线, 两端向上的脚, 中间向上的小刻度,
    /// 左脚左边写等分数。显示尺的部分画亮, 其余画暗; 选中的尺子垫一层白色高亮, 受它影响的垫青色光晕和虚线。
    /// 脚落在正上方一排的尺子上时正好碰到它; 落在更上面的尺子上时一条细线 (带箭头) 往上指过去。
    /// </summary>
    private static void DrawExpanded(DrawingContext dc, TimelineViewModel vm, double width)
    {
        const double pitch = TimelineViewModel.RulerLaneRowPitch;
        DrawMother(dc, vm, width);
        var arrows = vm.RulerLaneFeet();

        // BPM 曲线生成的等分尺: 最下面一排, 同样的样子, 淡色
        foreach (var g in vm.GeneratedRulerBars())
        {
            double y = LineY(g.Row);
            double x0 = Math.Max(-2, g.X0), x1 = Math.Min(width + 2, g.X1);
            if (x1 <= x0) continue;
            dc.DrawLine(P.GeneratedRulerLine, new Point(x0, y), new Point(x1, y));
            foreach (double fx in new[] { g.X0, g.X1 })
                if (fx >= -2 && fx <= width + 2) dc.DrawLine(P.GeneratedRulerLine, new Point(Px(fx), y), new Point(Px(fx), y - FootPx));
            foreach (double tx in g.Ticks) dc.DrawLine(P.GeneratedRulerLine, new Point(Px(tx), y), new Point(Px(tx), y - TickPx));
            DrawLabel(dc, g.Label, P.GeneratedRulerLabel, Math.Max(g.X0 - TimelineViewModel.RulerLaneLabelGap, 1), y, rightAligned: true);
        }

        foreach (var bar in vm.RulerLaneBars())
        {
            var ink = P.RulerColor(bar.ColorIndex);
            double y = LineY(bar.Row);
            double x0 = Math.Max(-2, bar.X0), x1 = Math.Min(width + 2, bar.X1);
            if (x1 < x0) continue;
            var shown = bar.Shown ?? [];
            bool Bright(double x) => shown.Any(s => x >= s.X0 - 0.5 && x <= s.X1 + 0.5);
            IPen PenAt(double x) => Bright(x) ? ink.LaneLine : ink.LaneLineDim;

            // 两只脚的顶端: 落在正上方一排的尺子上时碰到它, 否则是短脚 (细线再往上指)
            double FootTop(bool start) => arrows.Any(f => f.Ruler == bar.Ruler.Id && f.IsStart == start) ? y - FootPx : y - pitch;
            var feet = new[] { (X: bar.X0, Top: FootTop(true)), (X: bar.X1, Top: FootTop(false)) };

            // 要删: 红色光晕 + 红线; 选中: 先垫一层白色实线高亮; 受影响: 青色光晕 + 青色虚线 (和选中的一眼分开)
            if (bar.IsDoomed)
            {
                DrawGlow(P.RulerDoomedHalo);
                DrawGlow(P.RulerDoomedGlow);
            }
            else if (bar.IsSelected) DrawGlow(P.RulerSelectedGlow);
            else if (bar.IsAffected)
            {
                DrawGlow(P.RulerAffectedHalo);
                DrawGlow(P.RulerAffectedGlow);
            }
            void DrawGlow(IPen glow)
            {
                dc.DrawLine(glow, new Point(x0, y), new Point(x1, y));
                foreach (var (fx, top) in feet)
                    if (fx >= -2 && fx <= width + 2) dc.DrawLine(glow, new Point(Px(fx), y + 1), new Point(Px(fx), top));
            }

            dc.DrawLine(ink.LaneLineDim, new Point(x0, y), new Point(x1, y));
            foreach (var (s0, s1) in shown)
            {
                double a = Math.Max(x0, s0), c = Math.Min(x1, s1);
                if (c > a) dc.DrawLine(ink.LaneLine, new Point(a, y), new Point(c, y));
            }
            foreach (double tx in bar.Ticks ?? []) dc.DrawLine(PenAt(tx), new Point(Px(tx), y), new Point(Px(tx), y - TickPx));
            foreach (var (fx, top) in feet)
                if (fx >= -2 && fx <= width + 2) dc.DrawLine(PenAt(fx), new Point(Px(fx), y + 0.5), new Point(Px(fx), top));

            var (l0, l1) = TimelineViewModel.RulerLabelSpan(bar);
            DrawLabel(dc, bar.Label, bar.IsChosen ? ink.LaneLabel : ink.LaneLabelDim, bar.LabelInside ? l0 : l1, y, rightAligned: !bar.LabelInside);
        }

        // 端点落在更上面 (隔了几排) 的尺子上: 从短脚的顶端往上一条细线, 箭头碰到它实际落在的尺子
        foreach (var foot in arrows)
        {
            var ink = P.RulerColor(foot.ColorIndex);
            double x = Px(foot.X);
            double from = LineY(foot.Row) - FootPx, to = LineY(foot.TargetRow) + 0.5;
            if (from - to < 3) continue;
            dc.DrawLine(ink.Helper, new Point(x, from), new Point(x, to + 3));
            P.DrawAt(dc, ArrowUp, ink.Solid, null, x, to);
        }
    }

    /// <summary>收起: 所有尺子压扁成一排细线 (显示尺的部分亮)。</summary>
    private static void DrawCollapsed(DrawingContext dc, TimelineViewModel vm, double width, double height)
    {
        double y = Math.Round(height / 2) + 0.5;
        foreach (var g in vm.GeneratedRulerBars())
        {
            double x0 = Math.Max(-2, g.X0), x1 = Math.Min(width + 2, g.X1);
            if (x1 > x0) dc.DrawLine(P.GeneratedRulerLine, new Point(x0, y), new Point(x1, y));
        }
        foreach (var bar in vm.RulerLaneBars())
        {
            var ink = P.RulerColor(bar.ColorIndex);
            double x0 = Math.Max(-2, bar.X0), x1 = Math.Min(width + 2, bar.X1);
            if (x1 <= x0) continue;
            dc.DrawLine(ink.LaneLineDim, new Point(x0, y), new Point(x1, y));
            foreach (var (s0, s1) in bar.Shown ?? [])
            {
                double a = Math.Max(x0, s0), c = Math.Min(x1, s1);
                if (c > a) dc.DrawLine(ink.LaneLine, new Point(a, y), new Point(c, y));
            }
        }
    }

    /// <summary>最上面母尺那一排: 一条横线 (母尺是显示尺的段亮一些) 和它自己的小刻度 (小节、拍), 左端写 "1/N" (设为显示尺时亮)。</summary>
    private static void DrawMother(DrawingContext dc, TimelineViewModel vm, double width)
    {
        var m = vm.RulerLaneMotherView();
        double y = LineY(TimelineViewModel.RulerLaneMotherRow);
        if (m.IsSelected) dc.DrawLine(P.RulerSelectedGlow, new Point(0, y), new Point(width, y));
        dc.DrawLine(P.MotherLineCovered, new Point(0, y), new Point(width, y));
        foreach (var (x0, x1) in m.Shown) dc.DrawLine(P.MotherLine, new Point(Math.Max(0, x0), y), new Point(Math.Min(width, x1), y));
        foreach (double tx in m.MinorTicks ?? []) dc.DrawLine(P.MotherTickMinor, new Point(Px(tx), y), new Point(Px(tx), y - 2));
        foreach (double tx in m.Ticks) dc.DrawLine(P.MotherTick, new Point(Px(tx), y), new Point(Px(tx), y - FootPx));
        var (l0, _) = vm.MotherLabelSpan();
        DrawLabel(dc, m.Label, m.IsChosen ? P.MotherLabel : P.MotherLabelDim, l0, y, rightAligned: false, background: true);
    }

    /// <summary>
    /// 尺子旁的小字 (等分数 / 母尺名字): 底边在横线上面一点; <paramref name="rightAligned"/> 时右边对齐 <paramref name="x"/>, 否则左边。
    /// <paramref name="background"/>: 字底下垫一块底色 (盖住后面的刻度)。
    /// </summary>
    private static void DrawLabel(DrawingContext dc, string label, IBrush brush, double x, double lineY, bool rightAligned, bool background = false)
    {
        var text = P.TextOf(label, brush, TimelineViewModel.RulerLaneLabelFontSize);
        double left = Math.Round(rightAligned ? x - text.Width : x);
        double top = Math.Round(lineY - text.Height + 1.5);
        if (background) dc.DrawRectangle(LaneBg, null, new Rect(left - 2, top + 1, text.Width + 4, text.Height - 2));
        dc.DrawText(text, new Point(left, top));
    }

    /// <summary>第 <paramref name="row"/> 排横线的 y (对齐到像素中间)。</summary>
    private static double LineY(int row) => Math.Round(TimelineViewModel.RulerLaneLineY(row)) + 0.5;

    private static double Px(double x) => Math.Round(x) + 0.5;

    /// <summary>短脚 (隔了几排才落到尺子上时) 和中间小刻度的高度 (像素)。</summary>
    private const double FootPx = 5, TickPx = 3;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var vm = ViewModel;
        if (vm is null || TryBeginPan(e)) return;
        var p = e.GetPosition(this);
        e.Handled = true;
        if (ButtonOf(e) != Presentation.Input.PointerButton.Left) return;
        if (p.X < HeaderWidth)
        {
            vm.ToggleRulerLaneCommand.Execute(null);
            return;
        }
        Focus();
        if (vm.RulerLanePointerPressed(p.X - HeaderWidth, p.Y)) e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var vm = ViewModel;
        if (vm is null || TryPan(e)) return;
        var p = e.GetPosition(this);
        double gx = p.X - HeaderWidth;
        if (vm.IsDraggingRulerLane)
        {
            vm.RulerLanePointerMoved(gx, PlatformInput.Modifiers(e.KeyModifiers));
            SetTip(vm.RulerLaneTooltip(gx, p.Y));
            return;
        }
        if (p.X < HeaderWidth)
        {
            Cursor = HandCursor;
            SetTip(vm.RulerLaneExpanded ? "收起尺子道" : "展开尺子道 (母尺和连音尺等派生尺子; 单击尺子左边的数字设为显示尺, 单击尺子选中)");
            return;
        }
        Cursor = vm.HitTestRulerLane(gx, p.Y) switch
        {
            { Zone: RulerBarZone.Body or RulerBarZone.Label } => HandCursor,
            { } => ResizeCursor,
            _ => Cursor.Default,
        };
        SetTip(vm.RulerLaneTooltip(gx, p.Y));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var vm = ViewModel;
        if (vm is null || TryEndPan(e)) return;
        var p = e.GetPosition(this);
        if (e.InitialPressMouseButton == MouseButton.Right)
        {
            if (p.X >= HeaderWidth && vm.RulerLaneContextActions(p.X - HeaderWidth, p.Y) is { Count: > 0 } actions)
                new ContextMenu { ItemsSource = Views.TimelineView.MenuItems(actions, radio: false) }.Open(this);
            return;
        }
        if (vm.IsDraggingRulerLane)
        {
            vm.RulerLanePointerReleased();
            e.Pointer.Capture(null);
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        ViewModel?.CancelRulerLaneDrag();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key != Key.Escape || ViewModel is not { } vm) return;
        if (vm.IsDraggingRulerLane)
        {
            vm.CancelRulerLaneDrag();
            e.Handled = true;
        }
        else if (vm.Selection.Ruler is not null)
        {
            vm.Selection.SelectRuler(null);
            e.Handled = true;
        }
    }
}
