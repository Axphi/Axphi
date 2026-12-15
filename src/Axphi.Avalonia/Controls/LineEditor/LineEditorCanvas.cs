using Avalonia;
using Avalonia.Controls;
using Avalonia.Rendering;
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
/// 左键交给 ViewModel; 滚轮拖动时间 (Ctrl 缩放, Shift 横向平移), 中键拖动平移 (纵向即拖动时间);
/// Esc 取消拖动, 没在拖动时关闭编辑区; Delete / X 删除选中的 note。
/// </summary>
public class LineEditorCanvas : Control, ICustomHitTest
{
    /// <summary>
    /// 自绘控件整块都接收指针: 不让 Avalonia 去逐个测试绘制内容 (预览里有大量 note 时每次移动鼠标要几十毫秒, 拖动会卡死)。
    /// </summary>
    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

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
    private static readonly IBrush GhostLabelBack = Brush("#C0101C2C");
    private static readonly IBrush GhostLabelText = Brush("#F0F5FF");

    private const double NoteHeight = 10;

    private LineEditorViewModel? _vm;
    private Point? _panLast;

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
            double sx = vm.XToScreen(gx), sy = vm.MsToY(gms);
            using (dc.PushOpacity(0.4))
                DrawShape(dc, sx, sy, nw, vm.PlacementKind, multi: false, selected: false);
            if (vm.GhostLabel is { } label)
            {
                var t = TimelinePalette.TextOf(label, GhostLabelText, 11);
                // 放在预览 note 的右上方, 靠边时翻到左边
                double lx = sx + nw / 2 + 6, ly = sy - t.Height - 6;
                if (lx + t.Width + 4 > w) lx = sx - nw / 2 - 6 - t.Width;
                if (ly < 2) ly = sy + 8;
                dc.FillRectangle(GhostLabelBack, new Rect(lx - 3, ly - 1, t.Width + 6, t.Height + 2), 3);
                dc.DrawText(t, new Point(lx, ly));
            }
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
        var m = e.KeyModifiers;
        // 有的平台按住 Shift 时把纵向滚动换成横向
        double delta = e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X;
        _vm?.Wheel(delta, m.HasFlag(KeyModifiers.Control) || m.HasFlag(KeyModifiers.Alt), m.HasFlag(KeyModifiers.Shift));
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (_vm is null) return;
        var kind = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
        if (kind == PointerUpdateKind.MiddleButtonPressed && !_vm.IsInteracting && _panLast is null)
        {
            e.Pointer.Capture(this);
            e.Handled = true;
            _panLast = e.GetPosition(this);
            _vm.PointerExited(); // 平移时不显示放置预览
            return;
        }
        if (kind != PointerUpdateKind.LeftButtonPressed || _panLast is not null) return;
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
        if (_panLast is { } last)
        {
            _vm.PanByPixels(p.X - last.X, p.Y - last.Y);
            _panLast = p;
            return;
        }
        _vm.PointerMoved(p.X, p.Y, Mods(e.KeyModifiers));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_vm is null) return;
        e.Handled = true;
        if (_panLast is not null)
        {
            if (e.InitialPressMouseButton != MouseButton.Middle) return;
            _panLast = null;
            e.Pointer.Capture(null);
            return;
        }
        if (e.InitialPressMouseButton != MouseButton.Left) return;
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
        _panLast = null;
        if (_vm?.IsInteracting == true) _vm.CancelInteraction();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_vm is null || e.KeyModifiers != KeyModifiers.None) return;
        switch (e.Key)
        {
            case Key.Escape:
                e.Handled = _vm.Escape();
                break;
            case Key.Delete or Key.X when _vm.Selection.Count > 0:
                _vm.DeleteSelectedCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }
}
