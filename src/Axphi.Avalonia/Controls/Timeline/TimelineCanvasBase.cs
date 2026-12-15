using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Axphi.Presentation.Timeline;

namespace Axphi.Controls.Timeline;

/// <summary>时间线自绘控件的公共部分: 绑定 ViewModel、随其重绘、把 Avalonia 输入转换成与框架无关的参数。</summary>
public abstract class TimelineCanvasBase : Control
{
    private TimelineViewModel? _vm;

    protected TimelineCanvasBase()
    {
        ClipToBounds = true;
        Focusable = true;
    }

    public TimelineViewModel? ViewModel
    {
        get => _vm;
        set
        {
            if (_vm is not null) _vm.Invalidated -= OnInvalidated;
            _vm = value;
            if (_vm is not null) _vm.Invalidated += OnInvalidated;
            InvalidateVisual();
        }
    }

    private void OnInvalidated(object? sender, EventArgs e) => InvalidateVisual();

    protected static InputModifiers Mods(KeyModifiers m) =>
        (m.HasFlag(KeyModifiers.Shift) ? InputModifiers.Shift : 0)
        | (m.HasFlag(KeyModifiers.Control) ? InputModifiers.Ctrl : 0)
        | (m.HasFlag(KeyModifiers.Alt) ? InputModifiers.Alt : 0);

    protected PointerButton ButtonOf(PointerPressedEventArgs e)
    {
        var p = e.GetCurrentPoint(this).Properties;
        return p.IsRightButtonPressed ? PointerButton.Right : p.IsMiddleButtonPressed ? PointerButton.Middle : PointerButton.Left;
    }

    /// <summary>滚轮统一交给 ViewModel; 中键拖动平移。</summary>
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_vm is null) return;
        var p = e.GetPosition(this);
        _vm.Wheel(WheelX(p), e.Delta.X, e.Delta.Y, Mods(e.KeyModifiers), IsRuler);
        e.Handled = true;
    }

    /// <summary>滚轮缩放时的锚点 x (关键帧区域坐标)。轨道头上滚动时取视图中心。</summary>
    protected virtual double WheelX(Point p) => p.X;

    protected virtual bool IsRuler => false;

    private Point? _panLast;

    protected bool TryBeginPan(PointerPressedEventArgs e)
    {
        if (ButtonOf(e) != PointerButton.Middle) return false;
        _panLast = e.GetPosition(this);
        e.Pointer.Capture(this);
        return true;
    }

    protected bool TryPan(PointerEventArgs e)
    {
        if (_panLast is not { } last || _vm is null) return false;
        var p = e.GetPosition(this);
        _vm.ScrollBy(last.X - p.X, last.Y - p.Y);
        _panLast = p;
        return true;
    }

    protected bool TryEndPan(PointerReleasedEventArgs e)
    {
        if (_panLast is null) return false;
        _panLast = null;
        e.Pointer.Capture(null);
        return true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _panLast = null;
        if (_vm?.IsInteracting == true) _vm.CancelInteraction();
    }
}
