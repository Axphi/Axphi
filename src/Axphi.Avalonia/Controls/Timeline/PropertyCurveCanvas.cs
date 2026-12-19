using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Axphi.Input;
using Axphi.Presentation.Input;
using Axphi.Presentation.Timeline;
using P = Axphi.Controls.Timeline.TimelinePalette;

namespace Axphi.Controls.Timeline;

/// <summary>与关键帧区共用时间坐标、尺子与游标。纵向自动适配可见区内的值。</summary>
public sealed class PropertyCurveCanvas : TimelineCanvasBase
{
    private static readonly Pen XPen = new(Brush.Parse("#FF866B"), 1.8);
    private static readonly Pen YPen = new(Brush.Parse("#62D9A2"), 1.8);
    private static readonly Pen ValuePen = new(Brush.Parse("#F5C660"), 1.8);
    private Point? _hover;
    private bool _scrubbing;
    private PropertyCurve? _drawn;
    private StreamGeometry? _first, _second;
    private double _height;

    protected override bool IsRuler => true;

    public override void Render(DrawingContext dc)
    {
        var b = Bounds;
        dc.DrawRectangle(P.GraphBg, null, new Rect(b.Size));
        if (ViewModel is not { } vm || b.Height < 50) return;
        DrawTimeGrid(dc, vm, b);
        double playhead = vm.MsToX(vm.Playhead.Ms);
        var curve = vm.VisibleCurve();
        if (curve is null)
        {
            _drawn = null;
            var msg = P.TextOf("点击左侧的属性名，查看它的数值曲线", P.Text);
            dc.DrawText(msg, new Point(Math.Max(5, (b.Width - msg.Width) / 2), b.Height / 2 - 8));
        }
        else DrawCurve(dc, vm, curve);
        dc.DrawLine(P.Playhead, new(playhead, 0), new(playhead, b.Height));
    }

    private double Y(PropertyCurve curve, double value) =>
        36 + (curve.Max - value) / (curve.Max - curve.Min) * (Bounds.Height - 52);

    private void DrawCurve(DrawingContext dc, TimelineViewModel vm, PropertyCurve curve)
    {
        bool pair = curve.Points[0].Y.HasValue;
        double width = Bounds.Width;
        string unit = ValueFormat.Symbol(curve.Display.Unit);
        int divisions = Math.Clamp((int)(Bounds.Height / 56), 1, 8);
        for (int i = 0; i <= divisions; i++)
        {
            double value = curve.Min + (curve.Max - curve.Min) * i / divisions;
            double y = Y(curve, value);
            dc.DrawLine(P.BpmPopupGrid, new(0, y), new(width, y));
            dc.DrawText(P.TextOf(TimeFormat.Number(value) + unit, P.TextDim, 10), new(5, y - 13));
        }
        // 同一条曲线在播放、拖游标或移动鼠标时反复重画，复用已经连好的路径。
        if (!ReferenceEquals(_drawn, curve) || _height != Bounds.Height)
        {
            _drawn = curve;
            _height = Bounds.Height;
            _first = Path(false);
            _second = pair ? Path(true) : null;
        }
        var pen = pair ? XPen : ValuePen;
        dc.DrawGeometry(null, pen, _first!);
        if (_second is not null) dc.DrawGeometry(null, YPen, _second);
        foreach (var p in curve.Points)
        {
            if (p.Key is null) continue;
            bool selected = vm.Selection.IsSelected(new KeyframeRef(curve.Row.Property, p.Key));
            var fill = selected ? Brushes.White : P.GraphBg;
            double x = vm.MsToX(p.Ms);
            dc.DrawEllipse(fill, pen, new(x, Y(curve, p.X)), 3, 3);
            if (p.Y is { } y) dc.DrawEllipse(fill, YPen, new(x, Y(curve, y)), 3, 3);
        }

        double at = _hover is { } cursor
            ? Hit(cursor, curve)?.Ms ?? Math.Clamp(vm.XToMs(cursor.X), curve.Start, curve.End)
            : vm.Playhead.Ms;
        double cx = vm.MsToX(at);
        var current = vm.CurveValue(curve.Row, at);
        if (_hover.HasValue) dc.DrawLine(P.RowSeparator, new(cx, 22), new(cx, Bounds.Height));
        dc.DrawEllipse(pen.Brush, null, new(cx, Y(curve, current.X)), 4, 4);
        if (current.Y is { } cy) dc.DrawEllipse(YPen.Brush, null, new(cx, Y(curve, cy)), 4, 4);

        dc.DrawRectangle(P.HeaderBg, null, new Rect(0, 0, width, 22));
        double offset = 7;
        string name = curve.Row.Owner?.Name ?? "";
        if (name.Length > 14) name = name[..13] + "…";
        Label(string.IsNullOrEmpty(name) ? curve.Row.Name : $"{name}  /  {curve.Row.Name}", P.Text);
        Label(TimeFormat.Clock(at), P.Accent);
        Label((pair ? "X  " : "") + TimeFormat.Number(current.X) + unit, pen.Brush!);
        if (current.Y is { } yValue) Label("Y  " + TimeFormat.Number(yValue) + unit, YPen.Brush!);
        if (offset + 220 < width)
            P.DrawTextClipped(dc, P.TextOf("拖动游标  ·  滚轮缩放  ·  点击圆点定位", P.TextDim, 11), width - 204, 11, width);

        void Label(string text, IBrush brush)
        {
            var ft = P.TextOf(text, brush, 11);
            P.DrawTextClipped(dc, ft, offset, 11, width);
            offset += ft.Width + 18;
        }

        StreamGeometry Path(bool yAxis)
        {
            var path = new StreamGeometry();
            using var ctx = path.Open();
            bool started = false;
            foreach (var p in curve.Points)
            {
                var point = new Point(vm.MsToX(p.Ms), Y(curve, yAxis ? p.Y!.Value : p.X));
                if (!started) ctx.BeginFigure(point, false);
                else ctx.LineTo(point);
                started = true;
            }
            ctx.EndFigure(false);
            return path;
        }
    }

    private CurvePoint? Hit(Point at, PropertyCurve curve)
    {
        foreach (var p in curve.Points)
        {
            if (p.Key is null || Math.Abs(ViewModel!.MsToX(p.Ms) - at.X) > 6) continue;
            if (Math.Abs(Y(curve, p.X) - at.Y) <= 6 || p.Y is { } y && Math.Abs(Y(curve, y) - at.Y) <= 6) return p;
        }
        return null;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (ViewModel is not { } vm || TryBeginPan(e) || ButtonOf(e) != PointerButton.Left) return;
        Focus();
        var p = e.GetPosition(this);
        _hover = null;
        if (vm.VisibleCurve() is { } curve && Hit(p, curve) is { } key)
            vm.SelectCurveKey(curve, key);
        else
        {
            _scrubbing = true;
            e.Pointer.Capture(this);
            vm.RulerPointerPressed(p.X, PlatformInput.Modifiers(e.KeyModifiers));
            StartAutoScroll();
        }
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (ViewModel is not { } vm || TryPan(e)) return;
        var p = e.GetPosition(this);
        if (_scrubbing) vm.RulerPointerMoved(p.X, PlatformInput.Modifiers(e.KeyModifiers));
        else
        {
            _hover = p;
            Cursor = vm.VisibleCurve() is { } curve && Hit(p, curve) is not null ? HandCursor : null;
            InvalidateVisual();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hover = null;
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (TryEndPan(e) || !_scrubbing) return;
        _scrubbing = false;
        StopAutoScroll();
        ViewModel?.RulerPointerReleased();
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        _scrubbing = false;
        base.OnPointerCaptureLost(e);
    }
}
