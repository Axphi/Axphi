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
using Axphi.Rendering;
using SkiaSharp;
using Axphi.Controls.Timeline;
using Axphi.Core.Model;
using Axphi.Presentation.LineEditor;
using Axphi.Presentation.Timeline;

namespace Axphi.Controls.LineEditor;

/// <summary>
/// 判定线编辑区: 自绘 (网格、判定线、note、放置预览、框选)。叠加模式下背景半透明, 透出下面的预览。
/// 画面左右边缘 (±8) 画虚线, 画面以内稍亮, 画面外 (仍可放 note) 是底色, 可编辑范围以外变暗。
/// 可以在 note 下面垫一层音频波形 (拖动中轴 / 边缘调节位置与宽度, 逻辑在 ViewModel)。
/// 左键交给 ViewModel; 滚轮拖动时间 (Ctrl / Alt 以指针为中心缩放, Shift 横向平移), 中键拖动平移视图 (同旧版, 不动游标);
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
    /// <summary>派生尺子 (连音) 的刻度。</summary>
    private static readonly IPen GridTuplet = new ImmutablePen(Brush("#70E0A060"), 1);
    private static readonly IPen XMinor = new ImmutablePen(Brush("#1CFFFFFF"), 1);
    private static readonly IPen XMajor = new ImmutablePen(Brush("#3CFFFFFF"), 1);
    private static readonly IPen XCenter = new ImmutablePen(Brush("#66FFFFFF"), 1);
    /// <summary>画面左右边缘 (X = ±8)。</summary>
    private static readonly IPen XScreenEdge = new ImmutablePen(Brush("#70FFFFFF"), 1, new ImmutableDashStyle([4, 3], 0));
    /// <summary>画面以内 (±8) 稍亮一点, 画面外 (还能放 note) 是原来的底色; 可编辑范围以外变暗。</summary>
    private static readonly IBrush ScreenFill = Brush("#0CFFFFFF");
    private static readonly IBrush OutOfRangeFill = Brush("#B0000000");
    private static readonly IPen JudgePen = new ImmutablePen(Brush("#FEFFA9"), 2);
    private static readonly IPen SelectPen = new ImmutablePen(Brush("#4DA3FF"), 2);
    private static readonly IBrush TailHandle = Brush("#4DA3FF");
    private static readonly IBrush MarqueeFill = Brush("#264DA3FF");
    private static readonly IPen MarqueePen = new ImmutablePen(Brush("#4DA3FF"), 1);
    private static readonly IBrush LabelBrush = Brush("#99FFFFFF");
    private static readonly IBrush TitleBrush = Brush("#CCFFFFFF");
    private static readonly IBrush GhostLabelBack = Brush("#C0101C2C");
    private static readonly IBrush GhostLabelText = Brush("#F0F5FF");
    /// <summary>波形: 与时间线音频轨同色, 淡淡的一层, 不和 note 抢眼。</summary>
    private static readonly IBrush WaveFill = Brush("#1A6FD39A");
    private static readonly IBrush WaveCoreFill = Brush("#306FD39A");
    private static readonly IPen WaveAxisPen = new ImmutablePen(Brush("#A06FD39A"), 1);
    private static readonly IPen WaveEdgePen = new ImmutablePen(Brush("#906FD39A"), 1, new ImmutableDashStyle([3, 3], 0));
    /// <summary>平时也淡淡地画出满幅边缘: 让人知道两侧的边可以拖 (调节宽度)。</summary>
    private static readonly IPen WaveEdgeIdlePen = new ImmutablePen(Brush("#406FD39A"), 1, new ImmutableDashStyle([3, 3], 0));


    private LineEditorViewModel? _vm;
    private Point? _panLast;

    /// <summary>修饰键 → <see cref="InputModifiers"/> (macOS 上 ⌘ 算 Ctrl, 见 <see cref="Axphi.Input.PlatformInput"/>)。</summary>
    private static InputModifiers Mods(KeyModifiers raw) => ModsCore(Axphi.Input.PlatformInput.Normalize(raw));

    private static InputModifiers ModsCore(KeyModifiers m) =>
        (m.HasFlag(KeyModifiers.Shift) ? InputModifiers.Shift : 0)
        | (m.HasFlag(KeyModifiers.Control) ? InputModifiers.Ctrl : 0)
        | (m.HasFlag(KeyModifiers.Alt) ? InputModifiers.Alt : 0);

    public LineEditorCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
        AddHandler(PointerTouchPadGestureMagnifyEvent, OnMagnify);
    }

    /// <summary>触摸板双指捏合: 以指针为中心缩放 (同 Ctrl+滚轮)。</summary>
    private void OnMagnify(object? sender, PointerDeltaEventArgs e)
    {
        if (_vm is null) return;
        var p = e.GetPosition(this);
        _vm.Magnify(Axphi.Input.PlatformInput.MagnifyFactor(e.Delta.X), p.X, p.Y);
        e.Handled = true;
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

        DrawHorizontalBounds(dc, vm, w, h);
        DrawWaveform(dc, vm);

        // 横向分割 (画面外接着往两边延伸)
        foreach (var (x, major, value) in vm.VerticalGrid())
        {
            if (Math.Abs(Math.Abs(value) - LineEditorViewModel.HalfRange) < 1e-9) continue; // 画面边缘已经画过
            double sx = Math.Round(x) + 0.5;
            dc.DrawLine(Math.Abs(value) < 1e-9 ? XCenter : major ? XMajor : XMinor, new Point(sx, 0), new Point(sx, h));
        }

        // 节拍线
        foreach (var g in vm.BeatGrid())
        {
            double y = Math.Round(g.Y) + 0.5;
            if (g.Covered)
            {
                // 被连音尺等显示尺代替: 不画线, 小节线只写小节号
                if (g.Level == 2 && g.Label is { } barLabel) dc.DrawText(TimelinePalette.TextOf(barLabel, LabelBrush, 10), new Point(4, y - 13));
                continue;
            }
            dc.DrawLine(g.Level == 2 ? GridBar : g.Level == 1 ? GridBeat : GridMinor, new Point(0, y), new Point(w, y));
            if (g.Label is { } label)
                dc.DrawText(TimelinePalette.TextOf(label, LabelBrush, 10), new Point(4, y - 13));
        }

        // 连音等派生尺子的刻度
        foreach (double gy in vm.DerivedRulerGrid())
        {
            double y = Math.Round(gy) + 0.5;
            dc.DrawLine(GridTuplet, new Point(0, y), new Point(w, y));
        }

        // 判定线
        dc.DrawLine(JudgePen, new Point(0, vm.JudgeY), new Point(w, vm.JudgeY));

        // note (只画可见范围): 贴图与预览共用 NotePainter, 在渲染线程上用 Skia 画; 选中框等叠加在上面
        double nw = vm.NoteScreenWidth;
        float scale = (float)(nw / SceneMetrics.NoteWidth); // 每世界单位多少像素
        double margin = nw; // 双押光晕、Hold 头尾都在这个范围内
        double msTop = vm.YToMs(-margin), msBottom = vm.YToMs(h + margin);
        var items = new List<NoteItem>();
        var overlays = new List<(EditorNote Note, double Cx, double HeadY, SKPoint[]? Path)>();
        foreach (var n in vm.Notes)
        {
            if (n.EndMs < msBottom) continue;
            if (n.HitMs > msTop) break;
            double cx = vm.XToScreen(n.X), headY = vm.MsToY(n.HitMs);
            float len = n.IsHold ? (float)((headY - vm.MsToY(n.EndMs)) / scale) : 0;
            // 横向移动的 Hold: 身体沿每一刻的横向位置画 (note 局部坐标的中线)
            var path = n.IsHold ? vm.HoldPathOf(n)?.Select(p => new SKPoint((float)((vm.XToScreen(p.X) - cx) / scale),
                (float)((headY - vm.MsToY(p.Ms)) / scale))).ToArray() : null;
            items.Add(new NoteItem((float)cx, (float)headY, n.Kind, n.IsHold, n.IsMultiHit, len, n.IsFake ? 0.4f : 1f, path));
            if (vm.Selection.Contains(n.Note)) overlays.Add((n, cx, headY, path));
        }

        (double X, double Y)? ghost = null;
        if (vm.Ghost is var (gx, gms))
        {
            ghost = (vm.XToScreen(gx), vm.MsToY(gms));
            if (vm.GhostHold is var (hx, hs, he))
            {
                // 待定的 Hold: 从起点画到指针处
                double hy = vm.MsToY(hs);
                items.Add(new NoteItem((float)vm.XToScreen(hx), (float)hy, NoteKind.Hold, true, false, (float)((hy - vm.MsToY(he)) / scale), 0.6f));
            }
            else
            {
                var kind = vm.PlacementKind;
                items.Add(new NoteItem((float)ghost.Value.X, (float)ghost.Value.Y, kind, kind == NoteKind.Hold, false, 0, 0.45f));
            }
        }
        if (items.Count > 0) dc.Custom(new NotesDrawOperation(new Rect(0, 0, w, h), items, scale));

        foreach (var (n, cx, headY, path) in overlays)
        {
            var o = NotePainter.Outline(n.Kind, n.IsHold, n.IsMultiHit, n.IsHold ? (float)((headY - vm.MsToY(n.EndMs)) / scale) : 0);
            if (path is { Length: >= 2 }) dc.DrawGeometry(null, SelectPen, PathOutline(path, cx, headY, scale, o.Top * scale, nw / 2 + 3));
            else dc.DrawRectangle(null, SelectPen, new Rect(cx + o.Left * scale, headY + o.Top * scale, o.Width * scale, o.Height * scale).Inflate(3));
            if (n.IsHold)
            {
                double tailY = vm.MsToY(n.EndMs), tx = vm.XToScreen(vm.XAt(n, n.EndMs));
                dc.FillRectangle(TailHandle, new Rect(tx - nw / 4, tailY - 3, nw / 2, 6));
            }
        }

        if (ghost is var (gsx, gsy) && vm.GhostLabel is { } ghostLabel)
        {
            var gt = TimelinePalette.TextOf(ghostLabel, GhostLabelText, 11);
            // 放在预览 note 的右上方, 靠边时翻到左边
            double lx = gsx + nw / 2 + 6, ly = gsy - gt.Height - 6;
            if (lx + gt.Width + 4 > w) lx = gsx - nw / 2 - 6 - gt.Width;
            if (ly < 2) ly = gsy + 8;
            dc.FillRectangle(GhostLabelBack, new Rect(lx - 3, ly - 1, gt.Width + 6, gt.Height + 2), 3);
            dc.DrawText(gt, new Point(lx, ly));
        }

        if (vm.Marquee is var (x0, y0, x1, y1))
            dc.DrawRectangle(MarqueeFill, MarqueePen, new Rect(new Point(x0, y0), new Point(x1, y1)).Normalize());

    }

    /// <summary>
    /// 画面以内 (|X| ≤ 8) 稍亮, 画面外 (仍可放 note) 是底色, 可编辑范围以外变暗; 画面边缘 (±8) 画虚线。
    /// 画面外两侧顶上标"画面外"。
    /// </summary>
    private static void DrawHorizontalBounds(DrawingContext dc, LineEditorViewModel vm, double w, double h)
    {
        var (sl, sr, el, er) = vm.HorizontalBounds();
        void Fill(IBrush brush, double x0, double x1)
        {
            x0 = Math.Max(0, x0);
            x1 = Math.Min(w, x1);
            if (x1 > x0) dc.FillRectangle(brush, new Rect(x0, 0, x1 - x0, h));
        }
        Fill(OutOfRangeFill, double.NegativeInfinity, el);
        Fill(ScreenFill, sl, sr);
        Fill(OutOfRangeFill, er, double.PositiveInfinity);
        foreach (double ex in new[] { sl, sr })
        {
            double sx = Math.Round(ex) + 0.5;
            if (sx >= 0 && sx <= w) dc.DrawLine(XScreenEdge, new Point(sx, 0), new Point(sx, h));
        }
        var label = TimelinePalette.TextOf("画面外", LabelBrush, 10);
        if (sl - 6 - label.Width > Math.Max(0, el)) dc.DrawText(label, new Point(sl - 6 - label.Width, 4));
        if (sr + 6 + label.Width < Math.Min(w, er)) dc.DrawText(label, new Point(sr + 6, 4));
    }

    private float[] _waveMin = [], _waveMax = [], _waveAvg = [];

    /// <summary>
    /// 波形: 每行一个振幅, 以中轴左右对称, 画成填充多边形 (右边从下往上, 左边从上往下)。
    /// 外层淡的是峰值, 里层稍深的是平均响度 (看得出鼓点); 满幅边缘平时画淡淡的虚线 (可以拖动调节宽度),
    /// 悬停 / 拖动手柄时加深, 或画出中轴线。
    /// </summary>
    private void DrawWaveform(DrawingContext dc, LineEditorViewModel vm)
    {
        if (vm.WaveformSampling() is not { } r || vm.WaveformPeaks is not { } peaks) return;
        int n = r.Rows;
        if (_waveMin.Length < n)
        {
            _waveMin = new float[n];
            _waveMax = new float[n];
            _waveAvg = new float[n];
        }
        var min = _waveMin.AsSpan(0, n);
        var max = _waveMax.AsSpan(0, n);
        var avg = _waveAvg.AsSpan(0, n);
        peaks.Sample(r.StartMs, r.MsPerRow, min, max);
        peaks.SampleAverage(r.StartMs, r.MsPerRow, avg);
        for (int i = 0; i < n; i++) max[i] = (float)LineEditorViewModel.Amplitude(min[i], max[i]);

        double axis = vm.WaveformAxisScreenX, half = vm.WaveformHalfWidthPx;
        dc.DrawGeometry(WaveFill, null, Envelope(max, r, axis, half));
        dc.DrawGeometry(WaveCoreFill, null, Envelope(avg, r, axis, half));

        if (vm.WaveformSpan() is not var (top, bottom)) return;
        var handle = vm.ActiveWaveformHandle;
        // 满幅边缘: 平时淡淡的虚线, 悬停 / 拖动时加深
        foreach (double ex in new[] { axis - half, axis + half })
        {
            double sx = Math.Round(ex) + 0.5;
            dc.DrawLine(handle == WaveformHandle.Edge ? WaveEdgePen : WaveEdgeIdlePen, new Point(sx, top), new Point(sx, bottom));
        }
        if (handle == WaveformHandle.Axis)
        {
            double ax = Math.Round(axis) + 0.5;
            dc.DrawLine(WaveAxisPen, new Point(ax, top), new Point(ax, bottom));
        }
    }

    /// <summary>以中轴对称的包络多边形: 第 i 行半宽 = amp[i] × half (至少半个像素, 静音处留一条细线)。</summary>
    private static StreamGeometry Envelope(ReadOnlySpan<float> amp, WaveformRows r, double axis, double half)
    {
        var geo = new StreamGeometry();
        using var ctx = geo.Open();
        double y0 = r.BottomY - r.RowPx / 2;
        ctx.BeginFigure(new Point(axis + Math.Max(amp[0] * half, 0.5), y0), true);
        for (int i = 1; i < amp.Length; i++) ctx.LineTo(new Point(axis + Math.Max(amp[i] * half, 0.5), y0 - i * r.RowPx));
        for (int i = amp.Length - 1; i >= 0; i--) ctx.LineTo(new Point(axis - Math.Max(amp[i] * half, 0.5), y0 - i * r.RowPx));
        ctx.EndFigure(true);
        return geo;
    }

    /// <summary>
    /// 横向移动的 Hold 的选中框: 沿身体中线 (<paramref name="path"/>, note 局部坐标) 左右各 <paramref name="half"/> 像素的轮廓,
    /// 下边在打击点下 3 像素, 上边在 <paramref name="topY"/> (相对打击点, 像素, 向上为负) 上面 3 像素。
    /// </summary>
    private static StreamGeometry PathOutline(SKPoint[] path, double cx, double headY, float scale, double topY, double half)
    {
        double top = headY + topY - 3, bottom = headY + 3;
        Point At(int i, double side, double? y = null) => new(cx + path[i].X * scale + side, y ?? Math.Clamp(headY - path[i].Y * scale, top, bottom));
        var geo = new StreamGeometry();
        using var ctx = geo.Open();
        int last = path.Length - 1;
        ctx.BeginFigure(At(0, -half, bottom), false);
        for (int i = 1; i < last; i++) ctx.LineTo(At(i, -half));
        ctx.LineTo(At(last, -half, top));
        ctx.LineTo(At(last, half, top));
        for (int i = last - 1; i >= 1; i--) ctx.LineTo(At(i, half));
        ctx.LineTo(At(0, half, bottom));
        ctx.EndFigure(true);
        return geo;
    }

    /// <summary>
    /// 编辑区里要画的一个 note (屏幕坐标的打击点, Hold 长度为世界单位)。
    /// <see cref="Path"/>: 横向移动的 Hold 的身体中线 (note 局部坐标, 见 <see cref="NotePainter.DrawHoldAlong"/>), 否则为 null。
    /// </summary>
    private readonly record struct NoteItem(float X, float Y, NoteKind Kind, bool Hold, bool Multi, float HoldLength, float Opacity,
        SKPoint[]? Path = null);

    /// <summary>所有编辑区共用一个画笔 (只在渲染线程上使用)。</summary>
    private static readonly NotePainter Painter = new();

    private sealed class NotesDrawOperation(Rect bounds, List<NoteItem> items, float scale) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;

        public bool HitTest(Point p) => false;

        public bool Equals(ICustomDrawOperation? other) => false;

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature) return;
            using var lease = feature.Lease();
            var canvas = lease.SkCanvas;
            foreach (var n in items)
            {
                canvas.Save();
                canvas.Translate(n.X, n.Y);
                canvas.Scale(scale, -scale); // note 局部 +Y 向上 (时间往上走)
                if (n.Path is { Length: >= 2 } path) Painter.DrawHoldAlong(canvas, n.Multi, path, n.Opacity);
                else Painter.Draw(canvas, n.Kind, n.Hold, n.Multi, n.HoldLength, holding: false, n.Opacity);
                canvas.Restore();
            }
        }

        public void Dispose()
        {
        }
    }

    // ================= 输入 =================

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        e.Handled = true;
        if (_vm is null) return;
        var m = Axphi.Input.PlatformInput.Normalize(e.KeyModifiers);
        bool ctrl = m.HasFlag(KeyModifiers.Control), shift = m.HasFlag(KeyModifiers.Shift), alt = m.HasFlag(KeyModifiers.Alt);
        var p = e.GetPosition(this);
        if (ctrl || shift || alt)
        {
            // 有的平台 (macOS) 按住 Shift 时把纵向滚动换成横向
            _vm.Wheel(e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X, ctrl, shift, alt, p.X, p.Y);
            return;
        }
        // 纵向拖动时间; 横向 (触摸板双指左右滑) 平移视图
        if (e.Delta.Y != 0) _vm.Wheel(e.Delta.Y, false, false, false, p.X, p.Y);
        if (e.Delta.X != 0) _vm.HorizontalWheel(e.Delta.X);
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
        // Hold 尾巴 (选中的 Hold 才能拖) 上显示上下箭头; 波形中轴上显示移动, 边缘上显示左右箭头
        if (!_vm.IsInteracting)
        {
            Cursor = _vm.HitTest(p.X, p.Y).Part == EditorHitPart.HoldTail ? ResizeNsCursor
                : _vm.ActiveWaveformHandle switch
                {
                    WaveformHandle.Axis => MoveCursor,
                    WaveformHandle.Edge => ResizeWeCursor,
                    _ => Cursor.Default,
                };
            SetHandleTip(_vm.ActiveWaveformHandle);
        }
    }

    /// <summary>悬停在波形手柄上时的提示 (离开手柄就收起)。</summary>
    private void SetHandleTip(WaveformHandle handle)
    {
        string? tip = handle switch
        {
            WaveformHandle.Axis => "波形中轴: 左右拖动移动波形",
            WaveformHandle.Edge => "波形边缘: 左右拖动调节宽度",
            _ => null,
        };
        if (!Equals(ToolTip.GetTip(this), tip)) ToolTip.SetTip(this, tip);
    }

    private static readonly Cursor ResizeNsCursor = new(StandardCursorType.SizeNorthSouth);
    private static readonly Cursor ResizeWeCursor = new(StandardCursorType.SizeWestEast);
    private static readonly Cursor MoveCursor = new(StandardCursorType.SizeAll);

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

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        if (_vm is not null) _vm.IsPointerInside = true;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        SetHandleTip(WaveformHandle.None);
        if (_vm is null) return;
        _vm.IsPointerInside = false;
        _vm.PointerExited();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _panLast = null;
        if (_vm?.IsInteracting == true) _vm.CancelInteraction();
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.Key is Key.LeftShift or Key.RightShift) _vm?.ModifiersChanged(Mods(e.KeyModifiers & ~KeyModifiers.Shift));
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        // 单独按下 Shift: 放置预览、拖动立刻按吸附更新
        if (e.Key is Key.LeftShift or Key.RightShift)
        {
            _vm?.ModifiersChanged(Mods(e.KeyModifiers | KeyModifiers.Shift));
            return;
        }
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
