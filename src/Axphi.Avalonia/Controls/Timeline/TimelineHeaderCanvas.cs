using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Axphi.Presentation.Timeline;
using P = Axphi.Controls.Timeline.TimelinePalette;

namespace Axphi.Controls.Timeline;

/// <summary>轨道头: 小三角、标签色、名称; 属性行有关键帧导航 (◀ ◆ ▶) 和数值 (可拖动、可点击输入)。</summary>
public sealed class TimelineHeaderCanvas : TimelineCanvasBase
{
    /// <summary>右键请求菜单 (视图负责弹出)。</summary>
    public event EventHandler<(TimelineRow? Row, Point Position)>? ContextMenuRequested;

    protected override double WheelX(Point p) => (ViewModel?.ViewportWidth ?? 0) / 2;

    public override void Render(DrawingContext dc)
    {
        var vm = ViewModel;
        var b = Bounds;
        dc.DrawRectangle(P.HeaderBg, null, new Rect(b.Size));
        if (vm is null) return;

        var layout = vm.Layout;
        double top = vm.ScrollY, bottom = vm.ScrollY + b.Height;
        foreach (var row in vm.Rows)
        {
            if (row.Bottom < top) continue;
            if (row.Top > bottom) break;
            DrawRow(dc, vm, layout, row, row.Top - vm.ScrollY, b.Width);
        }

        if (vm.CurrentDrop is { } drop)
        {
            if (drop.IntoGroup is { } g)
                dc.DrawRectangle(null, P.DropIndicator, new Rect(1, g.Top - vm.ScrollY + 1, b.Width - 2, g.Height - 2));
            else
            {
                double y = Math.Round(drop.IndicatorY - vm.ScrollY);
                dc.DrawLine(P.DropIndicator, new Point(layout.TwirlX(drop.Depth), y), new Point(b.Width, y));
            }
        }
    }

    private static void DrawRow(DrawingContext dc, TimelineViewModel vm, HeaderLayout layout, TimelineRow row, double y, double width)
    {
        double cy = y + row.Height / 2;
        if (row is AudioRow && row.IsExpanded) cy = y + TimelineViewModel.RowHeight / 2;
        var bg = vm.IsSelected(row) ? P.SelectedRowBg : row is PropertyRow ? P.HeaderPropertyBg : P.HeaderBg;
        dc.DrawRectangle(bg, null, new Rect(0, y, width, row.Height));
        dc.DrawLine(P.RowSeparator, new Point(0, y + row.Height - 0.5), new Point(width, y + row.Height - 0.5));

        double tx = layout.TwirlX(row.Depth);
        if (row.CanExpand)
            P.DrawAt(dc, row.IsExpanded ? P.TwirlExpanded : P.TwirlCollapsed, P.Twirl, null, tx + 5, cy);

        double lx = layout.LabelX(row.Depth);
        switch (row)
        {
            case LineRow l:
                dc.DrawRectangle(P.Label(l.LabelIndex), null, new Rect(lx + 2, cy - 5, 10, 10), 2, 2);
                break;
            case GroupRow:
                P.DrawAt(dc, P.FolderIcon, P.Folder, null, lx + 7, cy);
                break;
            case AudioRow:
                dc.DrawText(P.TextOf("♪", P.TextDim, 13), new Point(lx + 2, cy - 9));
                break;
        }

        double nameX = layout.NameX(row.Depth);
        if (row is PropertyRow p)
        {
            double nameRight = layout.NavX - 6;
            if (p.Owner is null)
            {
                // 谱面级属性 (BPM): 和图层一样顶格显示
                dc.DrawText(P.TextOf("♩", P.TextDim, 13), new Point(lx + 2, cy - 9));
                P.DrawTextClipped(dc, P.TextOf(p.Name, P.Text), nameX, cy, nameRight);
            }
            else
            {
                P.DrawTextClipped(dc, P.TextOf(p.Name, P.TextDim), nameX - 18, cy, nameRight);
            }

            bool animated = p.Property.IsAnimated;
            bool atPlayhead = animated && vm.KeyframeAtPlayhead(p) is not null;
            double nx = layout.NavX + HeaderLayout.NavButtonWidth / 2;
            if (animated) P.DrawAt(dc, P.NavPrev, P.TextDim, null, nx, cy);
            P.DrawAt(dc, P.NavDiamond, atPlayhead ? P.Accent : null, atPlayhead ? null : P.RulerTick, nx + HeaderLayout.NavButtonWidth, cy);
            if (animated) P.DrawAt(dc, P.NavNext, P.TextDim, null, nx + HeaderLayout.NavButtonWidth * 2, cy);

            var value = vm.CurrentValue(p);
            int comps = ValueFormat.ScrubComponents(p.Property.ValueType);
            if (comps == 2 && value is Core.Mathematics.Vec2 v)
            {
                var (x0, w0) = layout.ValueComponent(0, 2);
                var (x1, w1) = layout.ValueComponent(1, 2);
                P.DrawTextClipped(dc, P.TextOf(TimeFormat.Number(v.X), P.Value), x0, cy, x0 + w0 - 4);
                P.DrawTextClipped(dc, P.TextOf(TimeFormat.Number(v.Y), P.Value), x1, cy, x1 + w1 - 4);
            }
            else
            {
                string text = ValueFormat.Format(value) + (p.Id == "rotation" ? "°" : "");
                P.DrawTextClipped(dc, P.TextOf(text, P.Value), layout.ValueX, cy, width - 4);
            }
        }
        else if (row is AudioRow)
        {
            DrawAudioRow(dc, vm, layout, row, y, cy, nameX, width);
        }
        else
        {
            P.DrawTextClipped(dc, P.TextOf(row.Name, P.Text), nameX, cy, width - 6);
        }
    }

    private static void DrawAudioRow(DrawingContext dc, TimelineViewModel vm, HeaderLayout layout, TimelineRow row, double y, double cy, double nameX, double width)
    {
        var audio = vm.Audio;
        P.DrawTextClipped(dc, P.TextOf(row.Name, P.Text), nameX, cy, layout.NavX - 4);
        bool locked = audio.IsLocked;
        P.DrawAt(dc, locked ? P.LockClosed : P.LockOpen, locked ? P.Accent : P.TextDim, null,
            layout.NavX + HeaderLayout.NavButtonWidth * 1.5, cy);
        string offset = (audio.OffsetMs >= 0 ? "+" : "") + TimeFormat.Number(audio.OffsetMs) + " ms";
        P.DrawTextClipped(dc, P.TextOf(offset, locked ? P.TextDim : P.Value), layout.ValueX, cy, width - 4);
        if (!row.IsExpanded) return;

        double cy2 = y + TimelineViewModel.RowHeight * 1.5;
        P.DrawTextClipped(dc, P.TextOf("音量", P.TextDim), nameX, cy2, layout.ValueX - 4);
        P.DrawTextClipped(dc, P.TextOf(Math.Round(audio.Volume * 100) + "%", P.Value), layout.ValueX, cy2, width - 4);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var vm = ViewModel;
        if (vm is null || TryBeginPan(e)) return;
        Focus();
        var p = e.GetPosition(this);
        var button = ButtonOf(e);
        vm.HeaderPointerPressed(p.X, p.Y, Mods(e.KeyModifiers), button, e.ClickCount);
        if (button == PointerButton.Left) e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var vm = ViewModel;
        if (vm is null || TryPan(e)) return;
        var p = e.GetPosition(this);
        vm.HeaderPointerMoved(p.X, p.Y, Mods(e.KeyModifiers));
        var zone = vm.HitTestHeader(p.X, p.Y).Zone;
        Cursor = zone is HeaderZone.Value0 or HeaderZone.Value1 or HeaderZone.AudioOffset or HeaderZone.AudioVolume ? new Cursor(StandardCursorType.SizeWestEast) : Cursor.Default;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var vm = ViewModel;
        if (vm is null || TryEndPan(e)) return;
        var p = e.GetPosition(this);
        if (e.InitialPressMouseButton == MouseButton.Right)
        {
            ContextMenuRequested?.Invoke(this, (vm.RowAtY(p.Y), p));
            return;
        }
        vm.HeaderPointerReleased(p.X, p.Y, Mods(e.KeyModifiers));
        e.Pointer.Capture(null);
    }
}
