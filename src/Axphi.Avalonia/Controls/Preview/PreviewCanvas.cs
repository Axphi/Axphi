using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Axphi.Core.Scene;
using Axphi.Presentation.Preview;
using Axphi.Rendering;

namespace Axphi.Controls.Preview;

/// <summary>
/// 预览画面: 用共享的 <see cref="SceneRenderer"/> (SkiaSharp) 直接画到 Avalonia 的 Skia 画布上。
/// 绘制在渲染线程进行, 交过去的 <see cref="SceneFrame"/> 是不可变的。滚轮缩放, 中键拖动平移。
/// </summary>
public class PreviewCanvas : Control
{
    /// <summary>所有预览共用一个渲染器 (只在渲染线程上使用)。</summary>
    private static readonly SceneRenderer Renderer = new();

    private PreviewViewModel? _vm;
    private Point? _panLast;
    private SceneFrame? _frame;

    public PreviewCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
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

    /// <summary>编辑器叠加信息 (选中等), 子类或宿主可以覆盖。</summary>
    protected virtual SceneRenderOptions DecorateOptions(SceneRenderOptions options) => options;

    public override void Render(DrawingContext context)
    {
        if (_vm is not { } vm || _frame is not { } frame) return;
        var options = DecorateOptions(new SceneRenderOptions
        {
            Width = (float)Bounds.Width,
            Height = (float)Bounds.Height,
            WorldToScreen = vm.WorldToScreen,
            Illustration = vm.Illustration,
            BackgroundDim = (float)vm.BackgroundDim,
        });
        context.Custom(new SceneDrawOperation(new Rect(Bounds.Size), frame, options));
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_vm is null) return;
        var p = e.GetPosition(this);
        _vm.ZoomAt(Math.Pow(1.15, e.Delta.Y), p.X, p.Y);
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (!e.GetCurrentPoint(this).Properties.IsMiddleButtonPressed) return;
        _panLast = e.GetPosition(this);
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_panLast is not { } last || _vm is null) return;
        var p = e.GetPosition(this);
        _vm.PanByPixels(p.X - last.X, p.Y - last.Y);
        _panLast = p;
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_panLast is null) return;
        _panLast = null;
        e.Pointer.Capture(null);
        e.Handled = true;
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
