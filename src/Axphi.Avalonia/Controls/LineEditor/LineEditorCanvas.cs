using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Axphi.Controls.Timeline;
using Axphi.Core.Model;
using Axphi.Presentation.LineEditor;
using Axphi.Presentation.Timeline;

namespace Axphi.Controls.LineEditor;

/// <summary>
/// 判定线编辑区: 自绘 (网格、判定线、note、放置预览、框选)。叠加模式下背景半透明, 透出下面的预览。
/// 左键交给 ViewModel, 滚轮拖动时间 (Ctrl 缩放), Esc 取消拖动。
/// </summary>
public class LineEditorCanvas : Control
{
    private static ImmutableSolidColorBrush Brush(string hex) => new(Color.Parse(hex));

    private static readonly IBrush OverlayBack = Brush("#D8000000");
    private static readonly IBrush SplitBack = Brush("#FF141418");
    private static readonly IPen GridMinor = new ImmutablePen(Brush("#22FFFFFF"), 1);
    private static readonly IPen GridBeat = new ImmutablePen(Brush("#44FFFFFF"), 1);
    private static readonly IPen GridBar = new ImmutablePen(Brush("#88FFFFFF"), 1);
    private static readonly IPen XMinor = new ImmutablePen(Brush("#1CFFFFFF"), 1);
    private static readonly IPen XMajor = new ImmutablePen(Brush("#3CFFFFFF"), 1);
    private static readonly IPen XCenter = new ImmutablePen(Brush("#66FFFFFF"), 1);
    private static readonly IPen JudgePen = new ImmutablePen(Brush("#FEFFA9"), 2);
    private static readonly IBrush TapBrush = Brush("#0AC3FF");
    private static readonly IBrush DragBrush = Brush("#F0ED69");
    private static readonly IBrush FlickBrush = Brush("#FE4365");
    private static readonly IBrush HoldBody = Brush("#990AC3FF");
    private static readonly IPen MultiPen = new ImmutablePen(Brush("#FFE680"), 2);
    private static readonly IPen SelectPen = new ImmutablePen(Brush("#4DA3FF"), 2);
    private static readonly IBrush TailHandle = Brush("#4DA3FF");
    private static readonly IBrush MarqueeFill = Brush("#264DA3FF");
    private static readonly IPen MarqueePen = new ImmutablePen(Brush("#4DA3FF"), 1);
    private static readonly IBrush LabelBrush = Brush("#99FFFFFF");
    private static readonly IBrush TitleBrush = Brush("#CCFFFFFF");

    private const double NoteHeight = 10;

    private LineEditorViewModel? _vm;

    private static InputModifiers Mods(KeyModifiers m) =>
        (m.HasFlag(KeyModifiers.Shift) ? InputModifiers.Shift : 0)
        | (m.HasFlag(KeyModifiers.Control) ? InputModifiers.Ctrl : 0)
        | (m.HasFlag(KeyModifiers.Alt) ? InputModifiers.Alt : 0);

    public LineEditorCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
    }

    public LineEditorViewModel? ViewModel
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
            InvalidateVisual();
        }
    }

    private void OnInvalidated(object? sender, EventArgs e)
    {
        if (IsVisible) InvalidateVisual();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        _vm?.SetViewport(e.NewSize.Width, e.NewSize.Height);
    }

    public override void Render(DrawingContext dc)
    {
        if (_vm is not { } vm) return;
        double w = Bounds.Width, h = Bounds.Height;
        dc.FillRectangle(vm.Layout == CenterLayout.Overlay ? OverlayBack : SplitBack, new Rect(0, 0, w, h));

        if (vm.ActiveLine is null)
        {
            var t = TimelinePalette.TextOf(vm.Title, TitleBrush, 13);
            dc.DrawText(t, new Point((w - t.Width) / 2, (h - t.Height) / 2));
            return;
        }

        // 横向分割
        foreach (var (x, major, value) in vm.VerticalGrid())
        {
            double sx = Math.Round(x) + 0.5;
            dc.DrawLine(Math.Abs(value) < 1e-9 ? XCenter : major ? XMajor : XMinor, new Point(sx, 0), new Point(sx, h));
        }

        // 节拍线
        foreach (var g in vm.BeatGrid())
        {
            double y = Math.Round(g.Y) + 0.5;
            dc.DrawLine(g.Level == 2 ? GridBar : g.Level == 1 ? GridBeat : GridMinor, new Point(0, y), new Point(w, y));
            if (g.Label is { } label)
                dc.DrawText(TimelinePalette.TextOf(label, LabelBrush, 10), new Point(4, y - 13));
        }

        // 判定线
        dc.DrawLine(JudgePen, new Point(0, vm.JudgeY), new Point(w, vm.JudgeY));

        // note (只画可见范围)
        double msTop = vm.YToMs(-NoteHeight), msBottom = vm.YToMs(h + NoteHeight);
        double nw = vm.NoteScreenWidth;
        foreach (var n in vm.Notes)
        {
            if (n.EndMs < msBottom) continue;
            if (n.HitMs > msTop) break;
            DrawNote(dc, vm, n, nw);
        }

        if (vm.Ghost is var (gx, gms))
        {
            using (dc.PushOpacity(0.4))
                DrawShape(dc, vm.XToScreen(gx), vm.MsToY(gms), nw, vm.PlacementKind, multi: false, selected: false);
        }

        if (vm.Marquee is var (x0, y0, x1, y1))
            dc.DrawRectangle(MarqueeFill, MarqueePen, new Rect(new Point(x0, y0), new Point(x1, y1)).Normalize());

    }

    private static void DrawNote(DrawingContext dc, LineEditorViewModel vm, EditorNote n, double nw)
    {
        double cx = vm.XToScreen(n.X), headY = vm.MsToY(n.HitMs);
        bool selected = vm.Selection.Contains(n.Note);
        using (dc.PushOpacity(n.IsFake ? 0.4 : 1))
        {
            if (n.IsHold)
            {
                double tailY = vm.MsToY(n.EndMs);
                var body = new Rect(cx - nw / 2 + nw * 0.08, tailY, nw * 0.84, Math.Max(0, headY - tailY));
                dc.FillRectangle(HoldBody, body);
                if (selected)
                {
                    dc.DrawRectangle(null, SelectPen, body);
                    dc.FillRectangle(TailHandle, new Rect(cx - nw / 4, tailY - 3, nw / 2, 6));
                }
            }
            DrawShape(dc, cx, headY, nw, n.Kind, n.IsMultiHit, selected);
        }
    }

    private static void DrawShape(DrawingContext dc, double cx, double y, double nw, NoteKind kind, bool multi, bool selected)
    {
        var fill = kind switch
        {
            NoteKind.Drag => DragBrush,
            NoteKind.Flick => FlickBrush,
            _ => TapBrush,
        };
        double hh = kind == NoteKind.Drag ? NoteHeight * 0.35 : NoteHeight / 2;
        var r = new Rect(cx - nw / 2, y - hh, nw, hh * 2);
        dc.FillRectangle(fill, r);
        if (kind == NoteKind.Flick)
            dc.FillRectangle(Brushes.White, new Rect(cx - 3, y - hh, 6, hh * 2));
        if (multi) dc.DrawRectangle(null, MultiPen, r.Inflate(1));
        if (selected) dc.DrawRectangle(null, SelectPen, r.Inflate(3));
    }

    // ================= 输入 =================

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        _vm?.Wheel(e.Delta.Y, e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Alt));
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (_vm is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        e.Pointer.Capture(this);
        e.Handled = true;
        var p = e.GetPosition(this);
        _vm.PointerPressed(p.X, p.Y, Mods(e.KeyModifiers));
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_vm is null) return;
        var p = e.GetPosition(this);
        _vm.PointerMoved(p.X, p.Y, Mods(e.KeyModifiers));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_vm is null) return;
        e.Handled = true;
        // 先结束交互再释放捕获 (释放捕获会触发 CaptureLost, 那里把进行中的拖动当作取消)
        _vm.PointerReleased(Mods(e.KeyModifiers));
        e.Pointer.Capture(null);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _vm?.PointerExited();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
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
}
