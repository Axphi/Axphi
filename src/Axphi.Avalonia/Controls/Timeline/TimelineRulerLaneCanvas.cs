using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Axphi.Presentation.Timeline;
using P = Axphi.Controls.Timeline.TimelinePalette;

namespace Axphi.Controls.Timeline;

/// <summary>
/// 尺子道 (时间尺正下方, 横跨轨道头和关键帧区域): 左边轨道头的位置是 "▾ 尺子" (点击展开 / 收起), 右边把每把派生尺子 (连音尺等)
/// 画成一根橙色横条, 重叠的往下一排落。悬停显示范围和等分方式; 右键菜单改等分数、删除 (空白处同时间尺的右键菜单); 拖横条两端改范围。
/// 有 BPM 曲线时最下面一排是曲线生成的等分尺 (淡色, 只显示; 右键是这段曲线的菜单)。
/// 逻辑都在 <see cref="TimelineViewModel"/> (RulerLane); 这里只负责绘制和转交指针。ViewModel 取自 DataContext。高度跟着排数变。
/// </summary>
public sealed class TimelineRulerLaneCanvas : TimelineCanvasBase
{
    private static readonly IBrush BarFill = new ImmutableSolidColorBrush(Color.Parse("#8A5A2A"));
    private static readonly IBrush BarFillPreview = new ImmutableSolidColorBrush(Color.Parse("#A86E34"));
    private static readonly IBrush EdgeFill = new ImmutableSolidColorBrush(Color.Parse("#E0E0A060"));
    private static readonly IBrush LabelBrush = new ImmutableSolidColorBrush(Color.Parse("#FFE6C8"));
    private static readonly IBrush LaneBg = new ImmutableSolidColorBrush(Color.Parse("#202020"));
    private static readonly IPen PreviewPen = new ImmutablePen(Color.Parse("#4DA3FF").ToUInt32(), 1);
    private static readonly IPen BorderPen = new ImmutablePen(Color.Parse("#141414").ToUInt32(), 1);
    private static readonly IPen BarLinePen = new ImmutablePen(Color.Parse("#2E2E2E").ToUInt32(), 1);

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
        double cy = expanded ? Math.Min(b.Height / 2, TimelineViewModel.RulerLaneRowTop(0) + TimelineViewModel.RulerLaneBarHeight / 2) : b.Height / 2;
        P.DrawAt(dc, twirl, P.Twirl, null, 12, Math.Round(cy) + 0.5);
        int count = vm.DerivedRulerCount;
        var title = P.TextOf(count > 0 ? $"尺子  {count} 把" : "尺子", P.TextDim, 10);
        dc.DrawText(title, new Point(24, Math.Round(cy - title.Height / 2)));
        dc.DrawLine(BorderPen, new Point(hw - 0.5, 0), new Point(hw - 0.5, b.Height));

        double width = Math.Max(0, b.Width - hw);
        using (dc.PushClip(new Rect(hw, 0, width, b.Height)))
        using (dc.PushTransform(Matrix.CreateTranslation(hw, 0)))
        {
            // 小节线 (淡)
            foreach (var g in vm.BeatGrid())
            {
                if (g.Level < 3) continue;
                double x = Math.Round(g.X) + 0.5;
                dc.DrawLine(BarLinePen, new Point(x, 0), new Point(x, b.Height));
            }

            // BPM 曲线生成的等分尺: 最下面一排, 淡色 (显示优先级最低, 收起时画在最底下)
            foreach (var g in vm.GeneratedRulerBars())
            {
                double x0 = Math.Max(-2, g.X0), x1 = Math.Min(width + 2, g.X1);
                if (x1 <= x0) continue;
                var r = expanded
                    ? new Rect(x0, TimelineViewModel.RulerLaneRowTop(g.Row), x1 - x0, TimelineViewModel.RulerLaneBarHeight)
                    : new Rect(x0, Math.Round(b.Height / 2) - 1.5, x1 - x0, 3);
                dc.DrawRectangle(P.GeneratedRulerBar, null, r, 1, 1);
                if (!expanded) continue;
                foreach (double tx in g.Ticks)
                {
                    double x = Math.Round(tx) + 0.5;
                    dc.DrawLine(P.GeneratedRulerTick, new Point(x, r.Top + 2), new Point(x, r.Bottom - 2));
                }
                var text = P.TextOf(g.Label, P.GeneratedRulerText, 10);
                double lx = Math.Max(3, g.X0 + 4);
                if (lx + text.Width < g.X1 - 4)
                {
                    // 字底下垫一块底色, 不和刻度混在一起
                    var bg = new Rect(Math.Round(lx) - 2, r.Y + 1, text.Width + 4, r.Height - 2);
                    dc.DrawRectangle(LaneBg, null, bg, 1, 1);
                    dc.DrawText(text, new Point(Math.Round(lx), Math.Round(r.Y + (r.Height - text.Height) / 2)));
                }
            }

            foreach (var bar in vm.RulerLaneBars())
            {
                double x0 = Math.Max(-2, bar.X0), x1 = Math.Min(width + 2, bar.X1);
                if (x1 <= x0) continue;
                Rect r;
                if (expanded) r = new Rect(x0, TimelineViewModel.RulerLaneRowTop(bar.Row), x1 - x0, TimelineViewModel.RulerLaneBarHeight);
                else r = new Rect(x0, Math.Round(b.Height / 2) - 1.5, x1 - x0, 3);
                dc.DrawRectangle(bar.IsPreview ? BarFillPreview : BarFill, bar.IsPreview ? PreviewPen : null, r, 1, 1);
                if (!expanded) continue;
                // 两端: 能拖的画成亮一点的把手
                if (bar.CanResize)
                {
                    if (bar.X0 >= -2) dc.DrawRectangle(EdgeFill, null, new Rect(Math.Round(bar.X0), r.Y, 2, r.Height));
                    if (bar.X1 <= width + 2) dc.DrawRectangle(EdgeFill, null, new Rect(Math.Round(bar.X1) - 2, r.Y, 2, r.Height));
                }
                var text = P.TextOf(bar.IsPreview ? vm.RulerRangeName(bar.Ruler) : bar.Label, LabelBrush, 10);
                double lx = Math.Max(3, bar.X0 + 4);
                if (lx + text.Width < bar.X1 - 4) dc.DrawText(text, new Point(Math.Round(lx), Math.Round(r.Y + (r.Height - text.Height) / 2)));
            }

            var (ws, we) = vm.WorkAreaMs;
            P.DimOutside(dc, vm.MsToX(ws), vm.MsToX(we), width, b.Height);
            double px = Math.Round(vm.MsToX(vm.Playhead.Ms)) + 0.5;
            if (px >= 0 && px <= width) dc.DrawLine(P.Playhead, new Point(px, 0), new Point(px, b.Height));
        }
        dc.DrawLine(BorderPen, new Point(0, b.Height - 0.5), new Point(b.Width, b.Height - 0.5));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var vm = ViewModel;
        if (vm is null || TryBeginPan(e)) return;
        var p = e.GetPosition(this);
        e.Handled = true;
        if (ButtonOf(e) != Presentation.Timeline.PointerButton.Left) return;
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
            vm.RulerLanePointerMoved(gx);
            SetTip(vm.RulerLaneTooltip(gx, p.Y));
            return;
        }
        if (p.X < HeaderWidth)
        {
            Cursor = HandCursor;
            SetTip(vm.RulerLaneExpanded ? "收起尺子道" : "展开尺子道 (连音尺等派生尺子)");
            return;
        }
        Cursor = vm.HitTestRulerLane(gx, p.Y) is { Zone: not RulerBarZone.Body } ? ResizeCursor : Cursor.Default;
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
        if (e.Key == Key.Escape && ViewModel is { IsDraggingRulerLane: true } vm)
        {
            vm.CancelRulerLaneDrag();
            e.Handled = true;
        }
    }
}
