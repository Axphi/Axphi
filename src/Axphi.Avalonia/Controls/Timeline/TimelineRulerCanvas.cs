using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using P = Axphi.Controls.Timeline.TimelinePalette;

namespace Axphi.Controls.Timeline;

/// <summary>
/// 时间尺: 上半时间, 下半拍尺 (按拍号: 小节号、"小节.拍"; 拍尺是主要看的, 挨着轨道; 连音等派生尺子画成彩色的刻度条),
/// 其下是工作区条 (拖两端的手柄改起止, 拖中间整体移动, 双击恢复), 最底部一条缓存指示条 (绿色为已缓存), 以及游标头。
/// 点击/拖动其他位置设置游标; 右键弹出拍号 / 连音菜单 (针对指针处的小节)。
/// </summary>
public sealed class TimelineRulerCanvas : TimelineCanvasBase
{
    public const double CacheBarHeight = 3;
    public const double WorkBarHeight = 9;

    private double WorkBarTop => Bounds.Height - CacheBarHeight - WorkBarHeight;

    /// <summary>右键请求菜单 (参数为指针 x; 视图负责弹出)。</summary>
    public event EventHandler<double>? ContextMenuRequested;

    protected override bool IsRuler => true;

    public override void Render(DrawingContext dc)
    {
        var vm = ViewModel;
        var b = Bounds;
        dc.DrawRectangle(P.RulerBg, null, new Rect(b.Size));
        if (vm is null) return;

        double barTop = WorkBarTop;
        double mid = Math.Round(barTop / 2);
        double bottom = barTop;

        // 上半: 时间
        foreach (var g in vm.TimeTicks())
        {
            double x = Math.Round(g.X) + 0.5;
            double h = g.Level == 1 ? 7 : 3;
            dc.DrawLine(g.Level == 1 ? P.RulerTick : P.RulerTickMinor, new Point(x, mid - h), new Point(x, mid));
            if (g.Label is { } label) dc.DrawText(P.TextOf(label, P.TextDim, 10), new Point(x + 3, 1));
        }

        // 下半: 拍 (放大时动态加细到 1/128 小节)
        foreach (var g in vm.BeatGrid())
        {
            double x = Math.Round(g.X) + 0.5;
            double h = g.Level switch { 3 => 10, 2 => 7, 1 => 4, _ => 2 };
            dc.DrawLine(g.Level >= 2 ? P.RulerTick : P.RulerTickMinor, new Point(x, bottom - h), new Point(x, bottom));
            if (g.Label is { } label) dc.DrawText(P.TextOf(label, P.Text, 10), new Point(x + 3, mid + 1));
        }
        // 派生尺子 (连音等): 底边一条彩色细条和内部刻度。名称不在这里写 (多把重叠时会叠在一起), 看下面的尺子道
        foreach (var r in vm.DerivedRulerViews())
        {
            double l = Math.Max(-2, r.X0), rr = Math.Min(b.Width + 2, r.X1);
            if (rr > l) dc.DrawRectangle(P.TupletBar, null, new Rect(l, bottom - 2, rr - l, 2));
            foreach (double tx in r.Ticks)
            {
                double x = Math.Round(tx) + 0.5;
                dc.DrawLine(P.TupletTick, new Point(x, bottom - 5), new Point(x, bottom));
            }
            foreach (double ex in new[] { r.X0, r.X1 })
            {
                double x = Math.Round(ex) + 0.5;
                if (x >= -1 && x <= b.Width + 1) dc.DrawLine(P.TupletEdge, new Point(x, bottom - 8), new Point(x, bottom));
            }
        }
        dc.DrawLine(P.RowSeparator, new Point(0, mid + 0.5), new Point(b.Width, mid + 0.5));

        // 工作区以外变暗
        var (ws, we) = vm.WorkAreaMs;
        P.DimOutside(dc, vm.MsToX(ws), vm.MsToX(we), b.Width, b.Height);

        // 工作区条
        dc.DrawRectangle(P.WorkAreaBarBg, null, new Rect(0, barTop, b.Width, WorkBarHeight));
        double wx0 = vm.MsToX(ws), wx1 = vm.MsToX(we);
        if (wx1 >= -4 && wx0 <= b.Width + 4)
        {
            double l = Math.Max(-4, wx0), r = Math.Min(b.Width + 4, wx1);
            if (r > l) dc.DrawRectangle(P.WorkArea, null, new Rect(l, barTop + 2, r - l, WorkBarHeight - 4));
            dc.DrawRectangle(P.WorkAreaHandle, null, new Rect(Math.Round(wx0), barTop + 1, 3, WorkBarHeight - 2));
            dc.DrawRectangle(P.WorkAreaHandle, null, new Rect(Math.Round(wx1) - 3, barTop + 1, 3, WorkBarHeight - 2));
        }

        // 缓存条: 已缓存的区间画绿色
        double cacheTop = b.Height - CacheBarHeight;
        dc.DrawRectangle(P.GraphBg, null, new Rect(0, cacheTop, b.Width, CacheBarHeight));
        foreach (var (s, e) in vm.Cache.CachedRanges())
        {
            double x0 = Math.Max(0, vm.MsToX(s)), x1 = Math.Min(b.Width, vm.MsToX(e));
            if (x1 > x0) dc.DrawRectangle(P.CacheBar, null, new Rect(x0, cacheTop, Math.Max(1, x1 - x0), CacheBarHeight));
        }

        // 游标
        double px = Math.Round(vm.MsToX(vm.Playhead.Ms)) + 0.5;
        if (px >= -8 && px <= b.Width + 8)
        {
            P.DrawAt(dc, P.PlayheadHead, P.Accent, null, px, mid - 2);
            dc.DrawLine(P.Playhead, new Point(px, mid + 10), new Point(px, b.Height));
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (ViewModel is null || TryBeginPan(e)) return;
        if (ButtonOf(e) == Presentation.Timeline.PointerButton.Right)
        {
            e.Handled = true;
            return;
        }
        if (ButtonOf(e) != Presentation.Timeline.PointerButton.Left) return;
        e.Pointer.Capture(this);
        var p = e.GetPosition(this);
        ViewModel.RulerPointerPressed(p.X, Mods(e.KeyModifiers), IsOnWorkBar(p.Y), e.ClickCount);
        StartAutoScroll();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (ViewModel is null || TryPan(e)) return;
        var p = e.GetPosition(this);
        ViewModel.RulerPointerMoved(p.X, Mods(e.KeyModifiers));
        // 拍尺 (下半) 上悬停: 指针处的小节 (被截短的小节写出它有几拍)
        SetTip(!ViewModel.IsInteracting && IsOnBeatRuler(p.Y) ? ViewModel.BeatRulerTooltip(p.X) : null);
        if (!ViewModel.IsInteracting)
            Cursor = IsOnWorkBar(p.Y)
                ? ViewModel.HitTestWorkArea(p.X) is Presentation.Timeline.WorkAreaZone.Start or Presentation.Timeline.WorkAreaZone.End ? ResizeCursor : Cursor.Default
                // 游标头上显示左右箭头 (可左右拖动)
                : Math.Abs(p.X - ViewModel.MsToX(ViewModel.Playhead.Ms)) <= PlayheadGrabPx ? ResizeCursor : Cursor.Default;
    }

    /// <summary>游标头左右多少像素内显示左右箭头。</summary>
    private const double PlayheadGrabPx = 6;

    private bool IsOnWorkBar(double y) => y >= WorkBarTop && y < WorkBarTop + WorkBarHeight;

    private bool IsOnBeatRuler(double y) => y >= Math.Round(WorkBarTop / 2) && y < WorkBarTop;

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (ViewModel is null || TryEndPan(e)) return;
        if (e.InitialPressMouseButton == MouseButton.Right)
        {
            ContextMenuRequested?.Invoke(this, e.GetPosition(this).X);
            return;
        }
        StopAutoScroll();
        ViewModel.RulerPointerReleased();
        e.Pointer.Capture(null);
    }
}
