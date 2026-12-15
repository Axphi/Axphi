using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Axphi.Core.Animation;
using Axphi.Presentation.Timeline;
using P = Axphi.Controls.Timeline.TimelinePalette;

namespace Axphi.Controls.Timeline;

/// <summary>
/// 关键帧区域: 网格、图层条 (含 note 打击刻度)、关键帧 (菱形, 命中为方块)、游标、框选。
/// 只画可见的行; 每行的关键帧和 note 用二分查找只取可见时间范围内的。
/// </summary>
public sealed class TimelineGraphCanvas : TimelineCanvasBase
{
    public override void Render(DrawingContext dc)
    {
        var vm = ViewModel;
        var b = Bounds;
        dc.DrawRectangle(P.GraphBg, null, new Rect(b.Size));
        if (vm is null) return;

        double top = vm.ScrollY, bottom = vm.ScrollY + b.Height;
        double msL = vm.XToMs(-8), msR = vm.XToMs(b.Width + 8);

        // 行底色
        foreach (var row in vm.Rows)
        {
            if (row.Bottom < top) continue;
            if (row.Top > bottom) break;
            double y = row.Top - top;
            var bg = row switch { LineRow => P.GraphLineRowBg, GroupRow => P.GraphGroupRowBg, _ => null };
            if (bg is not null) dc.DrawRectangle(bg, null, new Rect(0, y, b.Width, row.Height));
        }

        // 网格
        foreach (var g in vm.BeatGrid())
        {
            double x = Math.Round(g.X) + 0.5;
            dc.DrawLine(P.Grid[g.Level], new Point(x, 0), new Point(x, b.Height));
        }

        foreach (var row in vm.Rows)
        {
            if (row.Bottom < top) continue;
            if (row.Top > bottom) break;
            double y = row.Top - top;
            dc.DrawLine(P.RowSeparator, new Point(0, y + row.Height - 0.5), new Point(b.Width, y + row.Height - 0.5));
            switch (row)
            {
                case LineRow l: DrawLineBar(dc, vm, l, y, b.Width, msL, msR); break;
                case PropertyRow p: DrawKeyframes(dc, vm, p, y + row.Height / 2, msL, msR); break;
                case AudioRow: DrawAudio(dc, vm, row, y, b.Width); break;
            }
        }

        double endX = vm.MsToX(vm.DurationMs);
        if (endX < b.Width)
        {
            dc.DrawRectangle(P.OutOfRange, null, new Rect(Math.Max(0, endX), 0, b.Width - Math.Max(0, endX), b.Height));
            dc.DrawLine(P.DurationEnd, new Point(Math.Round(endX) + 0.5, 0), new Point(Math.Round(endX) + 0.5, b.Height));
        }

        double px = Math.Round(vm.MsToX(vm.Playhead.Ms)) + 0.5;
        if (px >= 0 && px <= b.Width) dc.DrawLine(P.Playhead, new Point(px, 0), new Point(px, b.Height));

        if (vm.Marquee is var (x0, y0, x1, y1))
        {
            var r = new Rect(new Point(x0, y0), new Point(x1, y1)).Normalize();
            dc.DrawRectangle(P.AccentFaint, P.AccentPen, r);
        }
    }

    private static void DrawLineBar(DrawingContext dc, TimelineViewModel vm, LineRow row, double y, double width, double msL, double msR)
    {
        var (s, e) = vm.SpanOf(row.Line);
        double x0 = Math.Max(-2, vm.MsToX(s)), x1 = Math.Min(width + 2, vm.MsToX(e));
        if (x1 <= x0) return;
        var bar = new Rect(x0, y + 3, x1 - x0, row.Height - 6);
        dc.DrawRectangle(P.LabelBar(row.LabelIndex, vm.IsSelected(row)), null, bar, 2, 2);

        // note 打击刻度
        var times = vm.NoteTimesOf(row.Line);
        int i = LowerBound(times, msL);
        for (; i < times.Length && times[i] <= msR; i++)
        {
            double x = Math.Round(vm.MsToX(times[i])) + 0.5;
            dc.DrawLine(P.NoteTickPen, new Point(x, y + 6), new Point(x, y + row.Height - 6));
        }
    }

    private static void DrawKeyframes(DrawingContext dc, TimelineViewModel vm, PropertyRow row, double cy, double msL, double msR)
    {
        var (kfs, times) = vm.KeyframesOf(row);
        int i = LowerBound(times, msL);
        for (; i < times.Count && times[i] <= msR; i++)
        {
            var k = kfs[i];
            bool selected = vm.IsSelected(new KeyframeRef(row.Property, k));
            var shape = k.Easing switch
            {
                HoldEasing => P.HoldSquare,
                LinearEasing => P.Diamond,
                _ => P.Hourglass,
            };
            P.DrawAt(dc, shape, selected ? P.KeyframeSelected : P.Keyframe, P.KeyframeOutline, Math.Round(vm.MsToX(times[i])) + 0.5, Math.Round(cy) + 0.5);
        }
    }

    private static void DrawAudio(DrawingContext dc, TimelineViewModel vm, TimelineRow row, double y, double width)
    {
        if (vm.Session.Project.Audio is not { } audio) return;
        double x0 = Math.Max(-2, vm.MsToX(vm.Session.Metadata.AudioOffsetMs));
        var bar = new Rect(x0, y + 2, Math.Max(0, width - x0 + 2), row.Height - 4);
        dc.DrawRectangle(P.AudioBar, null, bar, 2, 2);
        P.DrawTextClipped(dc, P.TextOf(audio.FileName, P.Text, 11), Math.Max(4, x0 + 4), y + TimelineViewModel.RowHeight / 2, width);
    }

    private static int LowerBound(IReadOnlyList<double> a, double v)
    {
        int lo = 0, hi = a.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (a[mid] < v) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var vm = ViewModel;
        if (vm is null || TryBeginPan(e)) return;
        Focus();
        var p = e.GetPosition(this);
        vm.GraphPointerPressed(p.X, p.Y, Mods(e.KeyModifiers), ButtonOf(e), e.ClickCount);
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var vm = ViewModel;
        if (vm is null || TryPan(e)) return;
        var p = e.GetPosition(this);
        vm.GraphPointerMoved(p.X, p.Y, Mods(e.KeyModifiers));
        Cursor = vm.HitTestKeyframe(p.X, p.Y) is not null ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var vm = ViewModel;
        if (vm is null || TryEndPan(e)) return;
        var p = e.GetPosition(this);
        vm.GraphPointerReleased(p.X, p.Y, Mods(e.KeyModifiers));
        e.Pointer.Capture(null);
    }
}
