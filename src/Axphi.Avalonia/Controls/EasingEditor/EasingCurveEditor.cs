using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Rendering;
using Axphi.Presentation.Easings;
using Axphi.Presentation.Timeline;

namespace Axphi.Controls.EasingEditor;

/// <summary>
/// 缓动曲线编辑器 (自绘, 方形: 高度等于宽度): 正方形的单位方格居中 (上下留出过冲余量, 过冲大时方格等比缩小),
/// 曲线, 两个可拖动的黄色控制点 (特殊缓动显示贝塞尔近似的控制点, 暗色)。坐标换算见 <see cref="EasingGraphLayout"/>。
/// 逻辑 (命中、拖动、事务) 全在 <see cref="EasingPanelViewModel"/>; 这里只负责绘制和转交指针事件。
/// 曲线几何在 ViewModel 通知变化或尺寸变化时重建, 绘制时直接用。
/// </summary>
public sealed class EasingCurveEditor : Control, ICustomHitTest
{
    public static readonly StyledProperty<EasingPanelViewModel?> ViewModelProperty =
        AvaloniaProperty.Register<EasingCurveEditor, EasingPanelViewModel?>(nameof(ViewModel));

    private static readonly IBrush Background = new ImmutableSolidColorBrush(Color.Parse("#1B1B1B"));
    private static readonly IBrush UnitFill = new ImmutableSolidColorBrush(Color.Parse("#202020"));
    private static readonly IBrush HandleFill = new ImmutableSolidColorBrush(Color.Parse("#E3CC0E"));
    private static readonly IBrush HandleHoverFill = new ImmutableSolidColorBrush(Color.Parse("#FFEA6B"));
    private static readonly IBrush GhostHandleFill = new ImmutableSolidColorBrush(Color.Parse("#7A6F2A"));
    private static readonly IBrush EndpointFill = new ImmutableSolidColorBrush(Color.Parse("#BDBDBD"));
    private static readonly IBrush LabelBrush = new ImmutableSolidColorBrush(Color.Parse("#6A6A6A"));
    private static readonly IPen GridPen = new ImmutablePen(Color.Parse("#2A2A2A").ToUInt32(), 1);
    private static readonly IPen UnitPen = new ImmutablePen(Color.Parse("#3C3C3C").ToUInt32(), 1);
    private static readonly IPen DiagonalPen = new ImmutablePen(Color.Parse("#333333").ToUInt32(), 1, new ImmutableDashStyle([3, 3], 0));
    private static readonly IPen CurvePen = new ImmutablePen(Color.Parse("#DBDBDB").ToUInt32(), 2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
    private static readonly IPen HandleLinePen = new ImmutablePen(Color.Parse("#B3E3CC0E").ToUInt32(), 1);
    private static readonly IPen GhostHandleLinePen = new ImmutablePen(Color.Parse("#7A6F2A").ToUInt32(), 1, new ImmutableDashStyle([2, 2], 0));
    private static readonly IPen HandleOutline = new ImmutablePen(Color.Parse("#101010").ToUInt32(), 1);

    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);

    private EasingPanelViewModel? _vm;
    private StreamGeometry? _curve;
    private EasingGraphLayout _layout;
    private int _hover;
    private Point _lastPointer;

    public EasingCurveEditor()
    {
        ClipToBounds = true;
        Focusable = true;
    }

    public EasingPanelViewModel? ViewModel
    {
        get => GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    /// <summary>方形: 高度跟随宽度。</summary>
    protected override Size MeasureOverride(Size availableSize)
    {
        double w = double.IsFinite(availableSize.Width) ? availableSize.Width : 220;
        return new Size(w, Math.Min(w, availableSize.Height));
    }

    /// <summary>整块接收指针, 不让 Avalonia 逐个测试绘制内容。</summary>
    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ViewModelProperty)
        {
            if (_vm is not null) _vm.Invalidated -= OnInvalidated;
            _vm?.CancelInteraction();
            _vm = ViewModel;
            if (_vm is not null) _vm.Invalidated += OnInvalidated;
            Rebuild();
        }
        else if (change.Property == BoundsProperty) Rebuild();
    }

    private void OnInvalidated(object? sender, EventArgs e) => Rebuild();

    /// <summary>按当前尺寸和纵向范围重建曲线几何。</summary>
    private void Rebuild()
    {
        _curve = null;
        if (_vm is not null && Bounds.Width > 0 && Bounds.Height > 0)
        {
            _layout = _vm.LayoutFor(Bounds.Width, Bounds.Height);
            var pts = _vm.Samples;
            if (pts.Count > 1)
            {
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    ctx.BeginFigure(ToPixel(pts[0].X, pts[0].Y), false);
                    for (int i = 1; i < pts.Count; i++) ctx.LineTo(ToPixel(pts[i].X, pts[i].Y));
                    ctx.EndFigure(false);
                }
                _curve = g;
            }
        }
        InvalidateVisual();
    }

    private Point ToPixel(double x, double y) => new(_layout.ToPixelX(x), _layout.ToPixelY(y));

    public override void Render(DrawingContext dc)
    {
        var size = Bounds.Size;
        dc.DrawRectangle(Background, null, new Rect(size));
        if (_vm is null || _layout.Width <= 0) return;

        var p00 = ToPixel(0, 0);
        var p11 = ToPixel(1, 1);
        var unit = new Rect(p00.X, p11.Y, p11.X - p00.X, p00.Y - p11.Y);
        dc.DrawRectangle(UnitFill, null, unit);

        // 网格: 单位方格内每 0.25 一条; 方格外每 0.5 一条横线
        for (int i = 1; i < 4; i++)
        {
            double x = _layout.ToPixelX(i / 4.0), y = _layout.ToPixelY(i / 4.0);
            dc.DrawLine(GridPen, new Point(x, unit.Top), new Point(x, unit.Bottom));
            dc.DrawLine(GridPen, new Point(unit.Left, y), new Point(unit.Right, y));
        }
        for (double v = 1.5; v < _vm.ViewMaxY; v += 0.5) HLine(dc, v, size.Width);
        for (double v = -0.5; v > _vm.ViewMinY; v -= 0.5) HLine(dc, v, size.Width);
        dc.DrawRectangle(null, UnitPen, unit);
        dc.DrawLine(DiagonalPen, p00, p11);

        if (_curve is not null) dc.DrawGeometry(null, CurvePen, _curve);

        dc.DrawEllipse(EndpointFill, HandleOutline, p00, 3, 3);
        dc.DrawEllipse(EndpointFill, HandleOutline, p11, 3, 3);

        if (_vm.HandlePoints is { } b)
        {
            // 特殊缓动: 近似控制点画暗色虚线, 拖动即转为贝塞尔
            bool ghost = !_vm.IsEditable;
            var h1 = ToPixel(b.X1, b.Y1);
            var h2 = ToPixel(b.X2, b.Y2);
            var line = ghost ? GhostHandleLinePen : HandleLinePen;
            dc.DrawLine(line, p00, h1);
            dc.DrawLine(line, p11, h2);
            int active = _vm.DragHandle != 0 ? _vm.DragHandle : _hover;
            var fill = ghost ? GhostHandleFill : HandleFill;
            dc.DrawEllipse(active == 1 ? HandleHoverFill : fill, HandleOutline, h1, 5, 5);
            dc.DrawEllipse(active == 2 ? HandleHoverFill : fill, HandleOutline, h2, 5, 5);
        }
    }

    private void HLine(DrawingContext dc, double v, double width)
    {
        double y = _layout.ToPixelY(v);
        dc.DrawLine(GridPen, new Point(0, y), new Point(width, y));
    }

    // ================= 指针 =================

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_vm is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var p = e.GetPosition(this);
        if (!_vm.PointerPressed(_layout, p.X, p.Y)) return;
        _lastPointer = p;
        Focus();
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_vm is null) return;
        var p = e.GetPosition(this);
        if (_vm.DragHandle != 0)
        {
            // 拖动中纵向范围不变 (ViewModel 冻结), 沿用当前布局
            _lastPointer = p;
            _vm.PointerMoved(_layout, p.X, p.Y, Mods(e.KeyModifiers));
            e.Handled = true;
            return;
        }
        int hover = _vm.HitTestHandle(_layout, p.X, p.Y);
        if (hover != _hover)
        {
            _hover = hover;
            Cursor = hover != 0 ? HandCursor : null;
            InvalidateVisual();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_hover == 0) return;
        _hover = 0;
        Cursor = null;
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_vm is null || _vm.DragHandle == 0) return;
        _vm.PointerReleased(); // 先结束拖动, 再释放捕获 (否则 CaptureLost 会当作取消)
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _vm?.CancelInteraction();
    }

    /// <summary>修饰键 → <see cref="InputModifiers"/> (macOS 上 ⌘ 算 Ctrl, 见 <see cref="Axphi.Input.PlatformInput"/>)。</summary>
    private static InputModifiers Mods(KeyModifiers raw) => ModsCore(Axphi.Input.PlatformInput.Normalize(raw));

    private static InputModifiers ModsCore(KeyModifiers m) =>
        (m.HasFlag(KeyModifiers.Shift) ? InputModifiers.Shift : 0)
        | (m.HasFlag(KeyModifiers.Control) ? InputModifiers.Ctrl : 0)
        | (m.HasFlag(KeyModifiers.Alt) ? InputModifiers.Alt : 0);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_vm is not { DragHandle: not 0 }) return;
        if (e.Key == Key.Escape)
        {
            _vm.CancelInteraction();
            e.Handled = true;
        }
        else OnModifierKey(e, pressed: true);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (_vm is { DragHandle: not 0 }) OnModifierKey(e, pressed: false);
    }

    /// <summary>拖动中按下或松开 Ctrl / Shift: 不用等指针移动, 立即按新的修饰键重新放置控制点。</summary>
    private void OnModifierKey(KeyEventArgs e, bool pressed)
    {
        var key = Axphi.Input.PlatformInput.IsCtrlKey(e.Key) ? KeyModifiers.Control
            : e.Key is Key.LeftShift or Key.RightShift ? KeyModifiers.Shift
            : KeyModifiers.None;
        if (key == KeyModifiers.None) return;
        var current = Axphi.Input.PlatformInput.Normalize(e.KeyModifiers);
        var mods = pressed ? current | key : current & ~key;
        _vm!.PointerMoved(_layout, _lastPointer.X, _lastPointer.Y, Mods(mods));
        e.Handled = true;
    }
}
