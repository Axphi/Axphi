using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Rendering;
using Axphi.Core.Animation;
using Axphi.Presentation.Easings;
using Axphi.Presentation.Input;
using Axphi.Presentation.Timeline;

namespace Axphi.Controls.EasingEditor;

/// <summary>
/// 缓动曲线编辑器 (自绘, 方形: 高度等于宽度): 正方形的单位方格居中 (上下留出过冲余量, 过冲大时方格等比缩小),
/// 曲线, 两个可拖动的黄色控制点 (特殊缓动显示贝塞尔近似的控制点, 暗色)。坐标换算见 <see cref="EasingGraphLayout"/>。
/// 被截取的公式曲线 (奇点, 见 <see cref="EasingPanelViewModel.IsViewCapped"/>) 不放大范围, 在范围边上剪断, 断处画箭头表示"值继续往这边飞"。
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
    /// <summary>飞出范围的箭头: 与面板上截取警告同色 (黄)。</summary>
    private static readonly IBrush ExitArrowFill = new ImmutableSolidColorBrush(Color.Parse("#E0B050"));

    /// <summary>箭头的长度和半宽 (像素)。</summary>
    private const double ArrowLength = 9, ArrowHalfWidth = 4.5;

    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);

    private EasingPanelViewModel? _vm;
    private StreamGeometry? _curve;
    private StreamGeometry? _arrows;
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
        _arrows = null;
        if (_vm is not null && Bounds.Width > 0 && Bounds.Height > 0)
        {
            _layout = _vm.LayoutFor(Bounds.Width, Bounds.Height);
            var g = new StreamGeometry();
            bool any = false;
            using (var ctx = g.Open())
            {
                foreach (var pts in _vm.CurveSegments)
                {
                    if (pts.Length < 2) continue;
                    ctx.BeginFigure(ToPixel(pts[0].X, pts[0].Y), false);
                    for (int i = 1; i < pts.Length; i++) ctx.LineTo(ToPixel(pts[i].X, pts[i].Y));
                    ctx.EndFigure(false);
                    any = true;
                }
            }
            if (any) _curve = g;
            if (_vm.CurveExits.Count > 0) _arrows = BuildArrows(_vm.CurveExits);
        }
        InvalidateVisual();
    }

    private Point ToPixel(double x, double y) => new(_layout.ToPixelX(x), _layout.ToPixelY(y));

    /// <summary>每个飞出点一个实心三角形箭头: 尖端在范围边上, 沿切线方向指向范围外 (像素坐标纵向朝下, 所以 y 取反)。</summary>
    private StreamGeometry BuildArrows(IReadOnlyList<CurveExit> exits)
    {
        var g = new StreamGeometry();
        using var ctx = g.Open();
        foreach (var e in exits)
        {
            var tip = ToPixel(e.X, e.Y);
            double dx = e.DirX, dy = -e.DirY;
            var back = new Point(tip.X - dx * ArrowLength, tip.Y - dy * ArrowLength);
            var side = new Vector(-dy * ArrowHalfWidth, dx * ArrowHalfWidth);
            ctx.BeginFigure(tip, true);
            ctx.LineTo(back + side);
            ctx.LineTo(back - side);
            ctx.EndFigure(true);
        }
        return g;
    }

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
        // 方格外的横线每 0.5 一条; 范围极大时 (例如把倍数改大后不再截取的尖峰) 间隔加倍, 最多约 40 条
        double step = 0.5;
        while ((_vm.ViewMaxY - _vm.ViewMinY) / step > 40) step *= 2;
        for (double v = 1 + step; v < _vm.ViewMaxY; v += step) HLine(dc, v, size.Width);
        for (double v = -step; v > _vm.ViewMinY; v -= step) HLine(dc, v, size.Width);
        dc.DrawRectangle(null, UnitPen, unit);
        // 两端值相同的公式 (按自身值域显示, 不是从 0 到 1): 不画对角线, 端点画在曲线真正的两端
        bool flat = _vm.Curve is MathEasing { HasFlatEnds: true };
        if (flat)
        {
            p00 = ToPixel(0, _vm.Curve.Shape(0));
            p11 = ToPixel(1, _vm.Curve.Shape(1));
        }
        else dc.DrawLine(DiagonalPen, p00, p11);

        if (_curve is not null) dc.DrawGeometry(null, CurvePen, _curve);
        if (_arrows is not null) dc.DrawGeometry(ExitArrowFill, null, _arrows);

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
