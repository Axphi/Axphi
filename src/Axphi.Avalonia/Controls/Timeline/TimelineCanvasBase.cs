using Avalonia;
using Avalonia.Controls;
using Avalonia.Rendering;
using Avalonia.Input;
using Avalonia.Threading;
using Axphi.Presentation.Input;
using Axphi.Presentation.Timeline;

namespace Axphi.Controls.Timeline;

/// <summary>时间线自绘控件的公共部分: 绑定 ViewModel、随其重绘、把 Avalonia 输入转换成与框架无关的参数。</summary>
public abstract class TimelineCanvasBase : Control, ICustomHitTest
{
    /// <summary>
    /// 自绘控件整块都接收指针: 不让 Avalonia 去逐个测试绘制内容 (预览里有大量 note 时每次移动鼠标要几十毫秒, 拖动会卡死)。
    /// </summary>
    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    private TimelineViewModel? _vm;

    protected TimelineCanvasBase()
    {
        ClipToBounds = true;
        Focusable = true;
        AddHandler(PointerTouchPadGestureMagnifyEvent, OnMagnify);
    }

    /// <summary>触摸板双指捏合: 以指针为中心缩放时间 (同 Alt+滚轮)。</summary>
    private void OnMagnify(object? sender, PointerDeltaEventArgs e)
    {
        if (_vm is null) return;
        _vm.Magnify(Axphi.Input.PlatformInput.MagnifyFactor(e.Delta.X), WheelX(e.GetPosition(this)));
        e.Handled = true;
    }

    public TimelineViewModel? ViewModel
    {
        get => _vm;
        set
        {
            if (_vm is not null) _vm.Invalidated -= OnInvalidated;
            _vm = value;
            if (_vm is not null) _vm.Invalidated += OnInvalidated;
            OnViewModelChanged(_vm);
            InvalidateVisual();
        }
    }

    /// <summary>换了 ViewModel (可能为 null)。</summary>
    protected virtual void OnViewModelChanged(TimelineViewModel? vm)
    {
    }

    private void OnInvalidated(object? sender, EventArgs e) => InvalidateVisual();

    protected static readonly Cursor HandCursor = new(StandardCursorType.Hand);
    protected static readonly Cursor ResizeCursor = new(StandardCursorType.SizeWestEast);
    /// <summary>上下拖动改高度 (note 行的下边缘)。</summary>
    protected static readonly Cursor VResizeCursor = new(StandardCursorType.SizeNorthSouth);

    /// <summary>note 行下边缘的悬停提示。</summary>
    protected const string NoteRowEdgeTip = "拖动调整 note 行高度 (每条判定线单独保存), 双击恢复默认";
    protected static readonly Cursor TextCursor = new(StandardCursorType.Ibeam);

    /// <summary>按指针所在位置更换悬停提示 (自绘控件整体只有一个 ToolTip)。</summary>
    protected void SetTip(string? tip)
    {
        if (Equals(ToolTip.GetTip(this), tip)) return;
        ToolTip.SetTip(this, tip);
    }

    private DispatcherTimer? _autoScroll;

    /// <summary>拖动期间定时让 ViewModel 检查指针是否在边缘, 需要时自动滚动。</summary>
    protected void StartAutoScroll()
    {
        _autoScroll ??= new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Input, (_, _) => _vm?.AutoScrollTick());
        _autoScroll.Start();
    }

    protected void StopAutoScroll() => _autoScroll?.Stop();

    /// <summary>修饰键 → <see cref="InputModifiers"/> (macOS 上 ⌘ 算 Ctrl, 见 <see cref="Axphi.Input.PlatformInput"/>)。</summary>
    protected static InputModifiers Mods(KeyModifiers raw) => ModsCore(Axphi.Input.PlatformInput.Normalize(raw));

    private static InputModifiers ModsCore(KeyModifiers m) =>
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
        StopAutoScroll();
        if (_vm?.IsInteracting == true) _vm.CancelInteraction();
    }

    // 拖动中单独按下/松开 Shift (吸附) 时立刻生效, 不用再动一下鼠标
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key is Key.LeftShift or Key.RightShift) _vm?.ModifiersChanged(Mods(e.KeyModifiers | KeyModifiers.Shift));
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.Key is Key.LeftShift or Key.RightShift) _vm?.ModifiersChanged(Mods(e.KeyModifiers & ~KeyModifiers.Shift));
    }
}
