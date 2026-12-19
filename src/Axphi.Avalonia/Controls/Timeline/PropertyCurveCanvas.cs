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
    private static readonly Pen[] Palette = new[] {"#FF866B", "#62D9A2", "#6BB5FF", "#F5C660", "#CB92FA", "#65DDE5", "#FC88BE", "#A7D572"}
        .Select(c => new Pen(Brush.Parse(c), 1.8)).ToArray();
    private sealed record Trace(PropertyCurve Curve, Pen X, Pen? Y, StreamGeometry First, StreamGeometry? Second);
    private readonly List<Trace> _traces = [];
    private double _height, _min, _max, _top;

    protected override bool IsRuler => true;

    public override void Render(DrawingContext dc)
    {
        var b = Bounds;
        dc.DrawRectangle(P.GraphBg, null, new Rect(b.Size));
        if (ViewModel is not { } vm || b.Height < 50) return;
        DrawTimeGrid(dc, vm, b);
        double playhead = vm.MsToX(vm.Playhead.Ms);
        var curves = vm.VisibleCurves();
        if (curves.Count == 0)
        {
            _traces.Clear();
            _top = 0;
            var msg = P.TextOf("点击属性名查看曲线，按住 Ctrl 或 Shift 多选叠加", P.Text);
            dc.DrawText(msg, new Point(Math.Max(5, (b.Width - msg.Width) / 2), b.Height / 2 - 8));
        }
        else DrawCurves(dc, vm, curves);
        dc.DrawLine(P.Playhead, new(playhead, _top), new(playhead, b.Height));
    }

    private double Y(double value) => _top + 14 + (_max - value) / (_max - _min) * (_height - _top - 30);

    private void DrawCurves(DrawingContext dc, TimelineViewModel vm, IReadOnlyList<PropertyCurve> curves)
    {
        double width = Bounds.Width;
        double top = 22 * Math.Min(curves.Count, Math.Max(1, (int)(Bounds.Height / 66)));
        if (_height != Bounds.Height || _traces.Count != curves.Count ||
            _traces.Where((tr, i) => !ReferenceEquals(tr.Curve, curves[i])).Any())
        {
            _top = top;
            _height = Bounds.Height;
            _min = curves.Min(c => c.Min);
            _max = curves.Max(c => c.Max);
            _traces.Clear();
            int color = 0;
            foreach (var curve in curves)
            {
                bool pair = curve.Points[0].Y.HasValue;
                var first = curves.Count == 1 ? pair ? XPen : ValuePen : Palette[color++ % Palette.Length];
                var second = !pair ? null : curves.Count == 1 ? YPen : Palette[color++ % Palette.Length];
                _traces.Add(new(curve, first, second, Path(curve, false), pair ? Path(curve, true) : null));
            }
        }
        string axisUnit = curves.All(c => c.Display.Unit == curves[0].Display.Unit) ? ValueFormat.Symbol(curves[0].Display.Unit) : "";
        int divisions = Math.Clamp((int)((_height - _top) / 56), 1, 8);
        for (int i = 0; i <= divisions; i++)
        {
            double value = _min + (_max - _min) * i / divisions;
            double y = Y(value);
            dc.DrawLine(P.BpmPopupGrid, new(0, y), new(width, y));
            dc.DrawText(P.TextOf(TimeFormat.Number(value) + axisUnit, P.TextDim, 10), new(5, y - 13));
        }
        var hit = _hover is { } mouse ? Hit(mouse) : null;
        double at = _hover is { } cursor
            ? hit?.Point.Ms ?? Math.Clamp(vm.XToMs(cursor.X), curves[0].Start, curves[0].End)
            : vm.Playhead.Ms;
        double cx = vm.MsToX(at);
        if (_hover.HasValue) dc.DrawLine(P.RowSeparator, new(cx, top), new(cx, _height));
        dc.DrawRectangle(P.HeaderBg, null, new Rect(0, 0, width, top));
        int legend = 0;
        foreach (var trace in _traces)
        {
            var curve = trace.Curve;
            dc.DrawGeometry(null, trace.X, trace.First);
            if (trace.Second is not null) dc.DrawGeometry(null, trace.Y, trace.Second);
            foreach (var p in curve.Points)
            {
                if (p.Key is null) continue;
                bool selected = vm.Selection.IsSelected(new KeyframeRef(curve.Row.Property, p.Key));
                var fill = selected ? Brushes.White : P.GraphBg;
                double x = vm.MsToX(p.Ms);
                dc.DrawEllipse(fill, trace.X, new(x, Y(p.X)), 3, 3);
                if (p.Y is { } y) dc.DrawEllipse(fill, trace.Y, new(x, Y(y)), 3, 3);
            }
            var current = vm.CurveValue(curve.Row, at);
            dc.DrawEllipse(trace.X.Brush, null, new(cx, Y(current.X)), 4, 4);
            if (current.Y is { } cy) dc.DrawEllipse(trace.Y!.Brush, null, new(cx, Y(cy)), 4, 4);
            if (legend * 22 >= top) continue;
            double offset = 7, baseline = legend++ * 22 + 11;
            string name = curve.Row.NoteOwner?.Name ?? curve.Row.Owner?.Name ?? "";
            if (name.Length > 14) name = name[..13] + "…";
            string unit = ValueFormat.Symbol(curve.Display.Unit);
            Label(string.IsNullOrEmpty(name) ? curve.Row.Name : $"{name}  /  {curve.Row.Name}", P.Text);
            if (legend == 1) Label(TimeFormat.Clock(at), P.Accent);
            Label((trace.Y is null ? "" : "X  ") + TimeFormat.Number(current.X) + unit, trace.X.Brush!);
            if (current.Y is { } yValue) Label("Y  " + TimeFormat.Number(yValue) + unit, trace.Y!.Brush!);
            if (legend * 22 == top && curves.Count > legend) Label($"+{curves.Count - legend} 条", P.TextDim);
            else if (legend == 1 && offset + 228 < width)
                P.DrawTextClipped(dc, P.TextOf("Ctrl / Shift 多选叠加  ·  点击圆点定位", P.TextDim, 11), width - 212, baseline, width);

            void Label(string text, IBrush brush)
            {
                var ft = P.TextOf(text, brush, 11);
                P.DrawTextClipped(dc, ft, offset, baseline, width);
                offset += ft.Width + 16;
            }
        }

        StreamGeometry Path(PropertyCurve curve, bool yAxis)
        {
            var path = new StreamGeometry();
            using var ctx = path.Open();
            bool started = false;
            foreach (var p in curve.Points)
            {
                var point = new Point(vm.MsToX(p.Ms), Y(yAxis ? p.Y!.Value : p.X));
                if (!started) ctx.BeginFigure(point, false);
                else ctx.LineTo(point);
                started = true;
            }
            ctx.EndFigure(false);
            return path;
        }
    }

    private (PropertyCurve Curve, CurvePoint Point)? Hit(Point at)
    {
        for (int i = _traces.Count - 1; i >= 0; i--)
        {
            var curve = _traces[i].Curve;
            foreach (var p in curve.Points)
            {
                if (p.Key is null || Math.Abs(ViewModel!.MsToX(p.Ms) - at.X) > 6) continue;
                if (Math.Abs(Y(p.X) - at.Y) <= 6 || p.Y is { } y && Math.Abs(Y(y) - at.Y) <= 6) return (curve, p);
            }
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
        if (Hit(p) is { } key)
            vm.SelectCurveKey(key.Curve, key.Point);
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
            Cursor = Hit(p) is not null ? HandCursor : null;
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
