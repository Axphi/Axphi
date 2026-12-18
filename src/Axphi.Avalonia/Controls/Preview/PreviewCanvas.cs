using Avalonia;
using Avalonia.Controls;
using Avalonia.Rendering;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Axphi.Core.Scene;
using Axphi.Presentation.Input;
using Axphi.Presentation.Preview;
using Axphi.Presentation.Timeline;
using Axphi.Rendering;

namespace Axphi.Controls.Preview;

/// <summary>
/// 预览画面: 用共享的 <see cref="SceneRenderer"/> (SkiaSharp) 直接画到 Avalonia 的 Skia 画布上。
/// 绘制在渲染线程进行, 交过去的 <see cref="SceneFrame"/> 是不可变的。滚轮缩放, 中键拖动平移, 左键交给 ViewModel (选中、拖动、框选)。
/// </summary>
public class PreviewCanvas : Control, ICustomHitTest
{
    /// <summary>
    /// 自绘控件整块都接收指针: 不让 Avalonia 去逐个测试绘制内容 (预览里有大量 note 时每次移动鼠标要几十毫秒, 拖动会卡死)。
    /// </summary>
    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    /// <summary>所有预览共用一个渲染器 (只在渲染线程上使用)。</summary>
    private static readonly SceneRenderer Renderer = new();

    private PreviewViewModel? _vm;
    private Point? _panLast;
    private SceneFrame? _frame;

    private static readonly IBrush MarqueeFill = new ImmutableSolidColorBrush(Color.Parse("#264DA3FF"));
    private static readonly IPen MarqueePen = new ImmutablePen(new ImmutableSolidColorBrush(Color.Parse("#4DA3FF")), 1);

    /// <summary>修饰键 → <see cref="InputModifiers"/> (macOS 上 ⌘ 算 Ctrl, 见 <see cref="Axphi.Input.PlatformInput"/>)。</summary>
    private static InputModifiers Mods(KeyModifiers raw) => ModsCore(Axphi.Input.PlatformInput.Normalize(raw));

    private static InputModifiers ModsCore(KeyModifiers m) =>
        (m.HasFlag(KeyModifiers.Shift) ? InputModifiers.Shift : 0)
        | (m.HasFlag(KeyModifiers.Control) ? InputModifiers.Ctrl : 0)
        | (m.HasFlag(KeyModifiers.Alt) ? InputModifiers.Alt : 0);

    public PreviewCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
        AddHandler(PointerTouchPadGestureMagnifyEvent, OnMagnify);
    }

    /// <summary>触摸板双指捏合: 以指针为中心缩放。</summary>
    private void OnMagnify(object? sender, PointerDeltaEventArgs e)
    {
        if (_vm is null) return;
        var p = e.GetPosition(this);
        _vm.ZoomAt(Axphi.Input.PlatformInput.MagnifyFactor(e.Delta.X), p.X, p.Y);
        e.Handled = true;
    }

    public PreviewViewModel? ViewModel
    {
        get => _vm;
        set
        {
            if (_vm is not null) _vm.Invalidated -= OnInvalidated;
            _vm = value;
            if (_vm is not null)
            {
                _vm.Invalidated += OnInvalidated;
                _vm.SetViewport(Bounds.Width, Bounds.Height);
            }
            OnInvalidated(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// 在这里 (而不是 <see cref="Render"/> 里) 取当前帧: 取帧可能现算并写入帧缓存, 进而让时间线重绘,
    /// 渲染过程中不允许再使别的控件失效。
    /// </summary>
    private void OnInvalidated(object? sender, EventArgs e)
    {
        _frame = _vm?.Frame;
        InvalidateVisual();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        _vm?.SetViewport(e.NewSize.Width, e.NewSize.Height);
    }

    public override void Render(DrawingContext context)
    {
        if (_vm is not { } vm || _frame is not { } frame) return;
        var (lines, notes) = vm.SelectionKeys();
        var options = new SceneRenderOptions
        {
            Width = (float)Bounds.Width,
            Height = (float)Bounds.Height,
            WorldToScreen = vm.WorldToScreen,
            Illustration = vm.Illustration,
            BackgroundDim = (float)vm.BackgroundDim,
            SelectedLines = lines,
            SelectedNotes = notes,
            ShowAuxiliaryUi = vm.ShowAuxiliaryUi,
            ShowLineNames = vm.ShowLineNames,
            ShowNoteAnchors = vm.ShowNoteAnchors,
            LineNames = vm.ShowLineNames ? vm.LineNames : null,
            Hud = vm.HudFor(frame),
        };
        context.Custom(new SceneDrawOperation(new Rect(Bounds.Size), frame, options));

        if (vm.Marquee is var (x0, y0, x1, y1))
            context.DrawRectangle(MarqueeFill, MarqueePen, new Rect(new Point(x0, y0), new Point(x1, y1)).Normalize());
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_vm is null) return;
        var p = e.GetPosition(this);
        _vm.Wheel(e.Delta.X, e.Delta.Y, Axphi.Input.PlatformInput.Normalize(e.KeyModifiers).HasFlag(KeyModifiers.Control), p.X, p.Y);
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var props = e.GetCurrentPoint(this).Properties;
        e.Pointer.Capture(this);
        e.Handled = true;
        if (props.IsMiddleButtonPressed)
        {
            _panLast = e.GetPosition(this);
            return;
        }
        if (props.IsLeftButtonPressed && _vm is not null)
        {
            var p = e.GetPosition(this);
            _vm.PointerPressed(p.X, p.Y, Mods(e.KeyModifiers), PointerButton.Left);
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_vm is null) return;
        var p = e.GetPosition(this);
        if (_panLast is { } last)
        {
            _vm.PanByPixels(p.X - last.X, p.Y - last.Y);
            _panLast = p;
        }
        else
        {
            _vm.PointerMoved(p.X, p.Y, Mods(e.KeyModifiers));
        }
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Handled = true;
        // 先结束交互再释放捕获: 释放捕获会触发 CaptureLost, 那里会把进行中的拖动当作取消
        if (_panLast is not null) _panLast = null;
        else _vm?.PointerReleased();
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _panLast = null;
        if (_vm?.IsInteracting == true) _vm.CancelInteraction();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape && _vm?.IsInteracting == true)
        {
            _vm.CancelInteraction();
            e.Handled = true;
        }
    }

    private sealed class SceneDrawOperation(Rect bounds, SceneFrame frame, SceneRenderOptions options) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;

        public bool HitTest(Point p) => bounds.Contains(p);

        public bool Equals(ICustomDrawOperation? other) => false;

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature) return;
            using var lease = feature.Lease();
            Renderer.Render(lease.SkCanvas, frame, options);
        }

        public void Dispose()
        {
        }
    }
}
