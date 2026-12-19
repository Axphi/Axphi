using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering;
using Avalonia.Input;
using Avalonia.Threading;
using Axphi.Input;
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

    protected static void DrawTimeGrid(DrawingContext dc, TimelineViewModel vm, Rect b)
    {
        // BPM 为 0 的冻结: 拍子不走, 没有网格线, 画一层淡色
        foreach (var (fx0, fx1) in vm.FrozenSpans())
            if (fx1 > fx0) dc.DrawRectangle(TimelinePalette.FrozenTint, null, new Rect(fx0, 0, fx1 - fx0, b.Height));

        // 网格: 母尺的线 (被别的显示尺代替的不画)
        foreach (var g in vm.BeatGrid())
        {
            if (g.Covered) continue;
            double x = Math.Round(g.X) + 0.5;
            dc.DrawLine(TimelinePalette.Grid[g.Level], new Point(x, 0), new Point(x, b.Height));
        }

        // 派生尺子 (连音等) 是显示尺的段: 淡底色和它的刻度
        foreach (var r in vm.DerivedRulerViews())
        {
            var ink = TimelinePalette.RulerColor(r.ColorIndex);
            double tl = Math.Max(-2, r.X0), tr = Math.Min(b.Width + 2, r.X1);
            if (tr > tl) dc.DrawRectangle(ink.Tint, null, new Rect(tl, 0, tr - tl, b.Height));
            foreach (double tx in r.Ticks)
            {
                double x = Math.Round(tx) + 0.5;
                dc.DrawLine(ink.Grid, new Point(x, 0), new Point(x, b.Height));
            }
            foreach (double ex in new[] { r.X0, r.X1 })
            {
                double x = Math.Round(ex) + 0.5;
                if (x >= 0 && x <= b.Width) dc.DrawLine(ink.GridEdge, new Point(x, 0), new Point(x, b.Height));
            }
        }
    }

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
        _vm.Wheel(WheelX(p), e.Delta.X, e.Delta.Y, PlatformInput.Modifiers(e.KeyModifiers), IsRuler);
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
        if (e.Key is Key.LeftShift or Key.RightShift) _vm?.ModifiersChanged(PlatformInput.Modifiers(e.KeyModifiers | KeyModifiers.Shift));
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.Key is Key.LeftShift or Key.RightShift) _vm?.ModifiersChanged(PlatformInput.Modifiers(e.KeyModifiers & ~KeyModifiers.Shift));
    }
}
