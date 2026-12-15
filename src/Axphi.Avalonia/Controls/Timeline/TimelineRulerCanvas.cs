using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using P = Axphi.Controls.Timeline.TimelinePalette;

namespace Axphi.Controls.Timeline;

/// <summary>
/// 时间尺: 上半拍号, 下半时间, 其下是工作区条 (拖两端的手柄改起止, 拖中间整体移动, 双击恢复),
/// 最底部一条缓存指示条 (绿色为已缓存), 以及游标头。点击/拖动其他位置设置游标。
/// </summary>
public sealed class TimelineRulerCanvas : TimelineCanvasBase
{
    public const double CacheBarHeight = 3;
    public const double WorkBarHeight = 9;

    private double WorkBarTop => Bounds.Height - CacheBarHeight - WorkBarHeight;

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

        // 上半: 拍
        foreach (var g in vm.BeatGrid())
        {
            if (g.Level == 0) continue;
            double x = Math.Round(g.X) + 0.5;
            double h = g.Level == 2 ? 8 : 4;
            dc.DrawLine(g.Level == 2 ? P.RulerTick : P.RulerTickMinor, new Point(x, mid - h), new Point(x, mid));
            if (g.Label is { } label) dc.DrawText(P.TextOf(label, P.TextDim, 10), new Point(x + 3, 1));
        }

        // 下半: 时间
        foreach (var g in vm.TimeTicks())
        {
            double x = Math.Round(g.X) + 0.5;
            double h = g.Level == 1 ? 7 : 3;
            dc.DrawLine(g.Level == 1 ? P.RulerTick : P.RulerTickMinor, new Point(x, bottom - h), new Point(x, bottom));
            if (g.Label is { } label) dc.DrawText(P.TextOf(label, P.TextDim, 10), new Point(x + 3, mid + 1));
        }
        dc.DrawLine(P.RowSeparator, new Point(0, mid + 0.5), new Point(b.Width, mid + 0.5));

        // 合成结尾之后变暗
        double endX = vm.MsToX(vm.DurationMs);
        if (endX < b.Width) dc.DrawRectangle(P.OutOfRange, null, new Rect(Math.Max(0, endX), 0, b.Width - Math.Max(0, endX), b.Height));

        // 工作区条
        dc.DrawRectangle(P.WorkAreaBarBg, null, new Rect(0, barTop, b.Width, WorkBarHeight));
        var (ws, we) = vm.WorkAreaMs;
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
        if (!ViewModel.IsInteracting)
            Cursor = IsOnWorkBar(p.Y) && ViewModel.HitTestWorkArea(p.X) is Presentation.Timeline.WorkAreaZone.Start or Presentation.Timeline.WorkAreaZone.End
                ? ResizeCursor : Cursor.Default;
    }

    private bool IsOnWorkBar(double y) => y >= WorkBarTop && y < WorkBarTop + WorkBarHeight;

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (ViewModel is null || TryEndPan(e)) return;
        StopAutoScroll();
        ViewModel.RulerPointerReleased();
        e.Pointer.Capture(null);
    }
}
