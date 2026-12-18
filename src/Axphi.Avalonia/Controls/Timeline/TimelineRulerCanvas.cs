using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Axphi.Input;
using Axphi.Presentation.Input;
using Axphi.Presentation.Timeline;
using P = Axphi.Controls.Timeline.TimelinePalette;

namespace Axphi.Controls.Timeline;

/// <summary>
/// 时间尺: 上半时间, 下半拍尺 (按拍号: 小节号、"小节.拍"; 拍尺是主要看的, 挨着轨道; 连音等派生尺子画成彩色的刻度条),
/// 其下是工作区条 (拖两端的手柄改起止, 拖中间整体移动, 双击恢复), 最底部一条缓存指示条 (绿色为已缓存), 以及游标头。
/// 点击/拖动其他位置设置游标; 右键弹出拍号 / 连音菜单 (针对指针处的小节)。
/// </summary>
public sealed class TimelineRulerCanvas : TimelineCanvasBase
{
    public const double CacheBarHeight = 3;
    public const double WorkBarHeight = 9;

    private double WorkBarTop => Bounds.Height - CacheBarHeight - WorkBarHeight;

    /// <summary>右键请求菜单 (参数为指针 x; 视图负责弹出)。</summary>
    public event EventHandler<double>? ContextMenuRequested;

    protected override bool IsRuler => true;

    public override void Render(DrawingContext dc)
    {
        var vm = ViewModel;
        var b = Bounds;
        dc.DrawRectangle(P.RulerBg, null, new Rect(b.Size));
        if (vm is null) return;

        double barTop = WorkBarTop;
        double mid = Math.Round(barTop / 2);
        double bottom = barTop;

        // 上半: 时间
        foreach (var g in vm.TimeTicks())
        {
            double x = Math.Round(g.X) + 0.5;
            double h = g.Level == 1 ? 7 : 3;
            dc.DrawLine(g.Level == 1 ? P.RulerTick : P.RulerTickMinor, new Point(x, mid - h), new Point(x, mid));
            if (g.Label is { } label) dc.DrawText(P.TextOf(label, P.TextDim, 10), new Point(x + 3, 1));
        }

        // 派生尺子是显示尺的段 (连音等): 拍尺上一层这把尺子颜色的淡底色, 母尺的刻度在这里被它的刻度代替
        var derived = vm.DerivedRulerViews();
        foreach (var r in derived)
        {
            double l = Math.Max(-2, r.X0), rr = Math.Min(b.Width + 2, r.X1);
            if (rr > l) dc.DrawRectangle(P.RulerColor(r.ColorIndex).RulerTint, null, new Rect(l, mid + 1, rr - l, bottom - mid - 1));
        }

        // 下半: 拍 (放大时动态加细到 1/128 小节); 被别的显示尺代替的只写小节号
        foreach (var g in vm.BeatGrid())
        {
            double x = Math.Round(g.X) + 0.5;
            double h = g.Level switch { 3 => 10, 2 => 7, 1 => 4, _ => 2 };
            if (g.Covered)
            {
                if (g.Level >= 3 && g.Label is { } barLabel) dc.DrawText(P.TextOf(barLabel, P.TextDim, 10), new Point(x + 3, mid + 1));
                continue;
            }
            dc.DrawLine(g.Level >= 2 ? P.RulerTick : P.RulerTickMinor, new Point(x, bottom - h), new Point(x, bottom));
            if (g.Label is { } label) dc.DrawText(P.TextOf(label, P.Text, 10), new Point(x + 3, mid + 1));
        }
        // 派生尺子: 底边一条彩色细条和刻度, 尺子的两端画长一点。名称不在这里写 (多把重叠时会叠在一起), 看下面的尺子道
        foreach (var r in derived)
        {
            var ink = P.RulerColor(r.ColorIndex);
            double l = Math.Max(-2, r.X0), rr = Math.Min(b.Width + 2, r.X1);
            if (rr > l) dc.DrawRectangle(ink.Strip, null, new Rect(l, bottom - 2, rr - l, 2));
            foreach (double tx in r.Ticks)
            {
                double x = Math.Round(tx) + 0.5;
                dc.DrawLine(ink.Tick, new Point(x, bottom - 6), new Point(x, bottom));
            }
            foreach (double ex in new[] { r.X0, r.X1 })
            {
                double x = Math.Round(ex) + 0.5;
                if (x < -1 || x > b.Width + 1) continue;
                bool end = Math.Abs(ex - r.RulerX0) < 0.5 || Math.Abs(ex - r.RulerX1) < 0.5;
                dc.DrawLine(ink.Edge, new Point(x, bottom - (end ? 10 : 6)), new Point(x, bottom));
            }
        }
        dc.DrawLine(P.RowSeparator, new Point(0, mid + 0.5), new Point(b.Width, mid + 0.5));

        // 工作区以外变暗
        var (ws, we) = vm.WorkAreaMs;
        P.DimOutside(dc, vm.MsToX(ws), vm.MsToX(we), b.Width, b.Height);

        // 工作区条
        dc.DrawRectangle(P.WorkAreaBarBg, null, new Rect(0, barTop, b.Width, WorkBarHeight));
        double wx0 = vm.MsToX(ws), wx1 = vm.MsToX(we);
        if (wx1 >= -4 && wx0 <= b.Width + 4)
        {
            double l = Math.Max(-4, wx0), r = Math.Min(b.Width + 4, wx1);
            if (r > l) dc.DrawRectangle(P.WorkArea, null, new Rect(l, barTop + 2, r - l, WorkBarHeight - 4));
            dc.DrawRectangle(P.WorkAreaHandle, null, new Rect(Math.Round(wx0), barTop + 1, 3, WorkBarHeight - 2));
            dc.DrawRectangle(P.WorkAreaHandle, null, new Rect(Math.Round(wx1) - 3, barTop + 1, 3, WorkBarHeight - 2));
        }

        // 缓存条: 已缓存的区间画绿色
        double cacheTop = b.Height - CacheBarHeight;
        dc.DrawRectangle(P.GraphBg, null, new Rect(0, cacheTop, b.Width, CacheBarHeight));
        foreach (var (s, e) in vm.Cache.CachedRanges())
        {
            double x0 = Math.Max(0, vm.MsToX(s)), x1 = Math.Min(b.Width, vm.MsToX(e));
            if (x1 > x0) dc.DrawRectangle(P.CacheBar, null, new Rect(x0, cacheTop, Math.Max(1, x1 - x0), CacheBarHeight));
        }

        // 正在创建的尺子: 两个把手 (像两根游标), 中间淡底色和松开后的刻度, 左把手上写等分数
        if (vm.RulerDraftViewData() is { } draft) DrawRulerDraft(dc, draft, mid, b);

        // 游标
        double px = Math.Round(vm.MsToX(vm.Playhead.Ms)) + 0.5;
        if (px >= -8 && px <= b.Width + 8)
        {
            P.DrawAt(dc, P.PlayheadHead, P.Accent, null, px, mid - 2);
            dc.DrawLine(P.Playhead, new Point(px, mid + 10), new Point(px, b.Height));
        }
    }

    /// <summary>左把手上写等分数的小牌子 (相对时间尺): 在把手右边、时间刻度那一半里。</summary>
    internal static Rect DraftLabelRect(RulerDraftView draft, double width)
    {
        double w = Math.Max(22, P.TextOf(draft.Divisions.ToString(System.Globalization.CultureInfo.InvariantCulture), P.RulerColor(draft.ColorIndex).DraftLabelText, 11).Width + 10);
        double x = Math.Clamp(draft.X0 + 4, 2, Math.Max(2, width - w - 2));
        return new Rect(Math.Round(x) + 0.5, 1.5, w, 15);
    }

    /// <summary>正在创建的尺子: 用新尺子将用的颜色 (确定后尺子道、网格上它就是这个颜色)。</summary>
    private static void DrawRulerDraft(DrawingContext dc, RulerDraftView draft, double mid, Rect b)
    {
        var ink = P.RulerColor(draft.ColorIndex);
        double l = Math.Max(-2, draft.X0), r = Math.Min(b.Width + 2, draft.X1);
        if (r > l) dc.DrawRectangle(ink.DraftTint, null, new Rect(l, 0, r - l, b.Height));
        foreach (double tx in draft.Ticks)
        {
            double x = Math.Round(tx) + 0.5;
            dc.DrawLine(ink.DraftTick, new Point(x, mid + 4), new Point(x, mid + 12));
        }
        for (int i = 0; i < 2; i++)
        {
            double x = Math.Round(i == 0 ? draft.X0 : draft.X1) + 0.5;
            if (x < -8 || x > b.Width + 8) continue;
            dc.DrawLine(ink.Handle, new Point(x, 0), new Point(x, b.Height));
            P.DrawAt(dc, P.DraftHandleGeometry(i == 0), ink.HandleFill, null, x, mid);
        }
        var box = DraftLabelRect(draft, b.Width);
        dc.DrawRectangle(P.DraftLabelBg, ink.Handle, box, 2, 2);
        var text = P.TextOf(draft.Divisions.ToString(System.Globalization.CultureInfo.InvariantCulture), ink.DraftLabelText, 11);
        var at = new Point(Math.Round(box.X + (box.Width - text.Width) / 2), Math.Round(box.Y + (box.Height - text.Height) / 2));
        dc.DrawText(text, at);
        // 正在输入: 数字后面一个光标
        if (draft.Typing) dc.DrawLine(ink.Handle, new Point(at.X + text.Width + 1.5, box.Y + 3), new Point(at.X + text.Width + 1.5, box.Bottom - 3));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (ViewModel is null || TryBeginPan(e)) return;
        if (ButtonOf(e) == Presentation.Input.PointerButton.Right)
        {
            e.Handled = true;
            return;
        }
        if (ButtonOf(e) != Presentation.Input.PointerButton.Left) return;
        e.Pointer.Capture(this);
        var p = e.GetPosition(this);
        ViewModel.RulerPointerPressed(p.X, PlatformInput.Modifiers(e.KeyModifiers), IsOnWorkBar(p.Y), e.ClickCount);
        StartAutoScroll();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (ViewModel is null || TryPan(e)) return;
        var p = e.GetPosition(this);
        ViewModel.RulerPointerMoved(p.X, PlatformInput.Modifiers(e.KeyModifiers));
        // 拍尺 (下半) 上悬停: 指针处的小节 (被截短的小节写出它有几拍)
        SetTip(!ViewModel.IsInteracting && IsOnBeatRuler(p.Y) ? ViewModel.BeatRulerTooltip(p.X) : null);
        if (!ViewModel.IsInteracting)
            // 创建尺子的把手 (优先于工作区的手柄)、工作区手柄、游标头上显示左右箭头 (可左右拖动)
            Cursor = ViewModel.HitTestRulerHandle(p.X) >= 0
                ? ResizeCursor
                : IsOnWorkBar(p.Y)
                    ? ViewModel.HitTestWorkArea(p.X) is Presentation.Timeline.WorkAreaZone.Start or Presentation.Timeline.WorkAreaZone.End ? ResizeCursor : Cursor.Default
                    : Math.Abs(p.X - ViewModel.MsToX(ViewModel.Playhead.Ms)) <= PlayheadGrabPx ? ResizeCursor : Cursor.Default;
    }

    /// <summary>游标头左右多少像素内显示左右箭头。</summary>
    private const double PlayheadGrabPx = 6;

    private bool IsOnWorkBar(double y) => y >= WorkBarTop && y < WorkBarTop + WorkBarHeight;

    private bool IsOnBeatRuler(double y) => y >= Math.Round(WorkBarTop / 2) && y < WorkBarTop;

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (ViewModel is null || TryEndPan(e)) return;
        if (e.InitialPressMouseButton == MouseButton.Right)
        {
            ContextMenuRequested?.Invoke(this, e.GetPosition(this).X);
            return;
        }
        StopAutoScroll();
        ViewModel.RulerPointerReleased();
        e.Pointer.Capture(null);
    }
}
