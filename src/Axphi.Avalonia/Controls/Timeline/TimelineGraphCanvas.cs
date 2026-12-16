using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Axphi.Core.Animation;
using Axphi.Presentation.Audio;
using Axphi.Presentation.Timeline;
using P = Axphi.Controls.Timeline.TimelinePalette;

namespace Axphi.Controls.Timeline;

/// <summary>
/// 关键帧区域: 网格、图层条 (含 note 打击刻度)、关键帧 (菱形, 命中为方块)、表达式文本、游标、框选。
/// 只画可见的行; 每行的关键帧和 note 用二分查找只取可见时间范围内的。
/// </summary>
public sealed class TimelineGraphCanvas : TimelineCanvasBase
{
    public override void Render(DrawingContext dc)
    {
        var vm = ViewModel;
        var b = Bounds;
        dc.DrawRectangle(P.GraphBg, null, new Rect(b.Size));
        if (vm is null) return;

        double top = vm.ScrollY, bottom = vm.ScrollY + b.Height;
        double msL = vm.XToMs(-8), msR = vm.XToMs(b.Width + 8);

        // 行底色
        foreach (var row in vm.Rows)
        {
            if (row.Bottom < top) continue;
            if (row.Top > bottom) break;
            double y = row.Top - top;
            var bg = row switch { LineRow => P.GraphLineRowBg, GroupRow => P.GraphGroupRowBg, NoteRow => P.GraphLineRowBg, _ => null };
            if (bg is not null) dc.DrawRectangle(bg, null, new Rect(0, y, b.Width, row.Height));
        }

        // 网格
        foreach (var g in vm.BeatGrid())
        {
            double x = Math.Round(g.X) + 0.5;
            dc.DrawLine(P.Grid[g.Level], new Point(x, 0), new Point(x, b.Height));
        }

        // 派生尺子 (连音等) 的刻度
        foreach (var r in vm.DerivedRulerViews())
        {
            foreach (double tx in r.Ticks)
            {
                double x = Math.Round(tx) + 0.5;
                dc.DrawLine(P.TupletGrid, new Point(x, 0), new Point(x, b.Height));
            }
            foreach (double ex in new[] { r.X0, r.X1 })
            {
                double x = Math.Round(ex) + 0.5;
                if (x >= 0 && x <= b.Width) dc.DrawLine(P.TupletGridEdge, new Point(x, 0), new Point(x, b.Height));
            }
        }

        foreach (var row in vm.Rows)
        {
            if (row.Bottom < top) continue;
            if (row.Top > bottom) break;
            double y = row.Top - top;
            dc.DrawLine(P.RowSeparator, new Point(0, y + row.Height - 0.5), new Point(b.Width, y + row.Height - 0.5));
            switch (row)
            {
                case LineRow l: DrawLineBar(dc, vm, l, y, b.Width, msL, msR); break;
                case NoteRow n: DrawNotes(dc, vm, n, y, b.Width, msL, msR); break;
                case PropertyRow p: DrawKeyframes(dc, vm, p, y + row.Height / 2, msL, msR); break;
                case AudioRow: DrawAudio(dc, vm, row, y, b.Width); break;
                case MeterRow: DrawMeters(dc, vm, row, y, b.Width); break;
                case ExpressionRow e: DrawExpression(dc, vm, e, y, b.Width); break;
            }
        }

        // 工作区以外变暗, 合成结尾画一条线 (可拖动修改时长)
        var (ws, we) = vm.WorkAreaMs;
        P.DimOutside(dc, vm.MsToX(ws), vm.MsToX(we), b.Width, b.Height);
        double endX = vm.MsToX(vm.DurationMs);
        if (endX >= 0 && endX < b.Width)
            dc.DrawLine(P.DurationEnd, new Point(Math.Round(endX) + 0.5, 0), new Point(Math.Round(endX) + 0.5, b.Height));

        double px = Math.Round(vm.MsToX(vm.Playhead.Ms)) + 0.5;
        if (px >= 0 && px <= b.Width) dc.DrawLine(P.Playhead, new Point(px, 0), new Point(px, b.Height));

        if (vm.Marquee is var (x0, y0, x1, y1))
        {
            var r = new Rect(new Point(x0, y0), new Point(x1, y1)).Normalize();
            dc.DrawRectangle(P.AccentFaint, P.AccentPen, r);
        }
    }

    private static void DrawLineBar(DrawingContext dc, TimelineViewModel vm, LineRow row, double y, double width, double msL, double msR)
    {
        var (s, e) = vm.SpanOf(row.Line);
        double x0 = Math.Max(-2, vm.MsToX(s)), x1 = Math.Min(width + 2, vm.MsToX(e));
        if (x1 <= x0) return;
        var bar = new Rect(x0, y + 3, x1 - x0, row.Height - 6);
        dc.DrawRectangle(P.LabelBar(row.LabelIndex, vm.IsSelected(row)), null, bar, 2, 2);

        // 有限的一端画出修剪把手
        if (row.Line.Start is not null && vm.MsToX(s) >= -2)
            dc.DrawRectangle(P.BarEdge, null, new Rect(x0, y + 3, 3, row.Height - 6));
        if (row.Line.End is not null && vm.MsToX(e) <= width + 2)
            dc.DrawRectangle(P.BarEdge, null, new Rect(x1 - 3, y + 3, 3, row.Height - 6));

        // note 打击刻度
        var times = vm.NoteTimesOf(row.Line);
        int i = LowerBound(times, msL);
        for (; i < times.Length && times[i] <= msR; i++)
        {
            double x = Math.Round(vm.MsToX(times[i])) + 0.5;
            dc.DrawLine(P.NoteTickPen, new Point(x, y + 6), new Point(x, y + row.Height - 6));
        }
    }

    /// <summary>note 行: 判定线上的所有 note (同旧版)。打击时刻画菱形, Hold 画出持续区间和尾巴把手; 选中的高亮。</summary>
    private static void DrawNotes(DrawingContext dc, TimelineViewModel vm, NoteRow row, double y, double width, double msL, double msR)
    {
        var spans = vm.NoteSpansOf(row.Line);
        var selection = vm.Notes;
        double cy = Math.Round(y + row.Height / 2) + 0.5;

        // Hold 区间 (打击时刻在左边看不见的也要画)
        foreach (var s in spans)
        {
            if (s.HitMs > msR) break;
            if (!s.IsHold || s.EndMs < msL) continue;
            double hx = vm.MsToX(s.HitMs), ex = vm.MsToX(s.EndMs);
            double x0 = Math.Max(-2, hx), x1 = Math.Min(width + 2, ex);
            bool selected = selection.Contains(s.Note);
            if (x1 > x0) dc.DrawRectangle(selected ? P.NoteHoldSelected : P.NoteHold, null, new Rect(x0, cy - 3.5, x1 - x0, 6));
            if (ex - hx > 8 && ex >= -4 && ex <= width + 4)
                dc.DrawRectangle(P.NoteHoldTail, null, new Rect(Math.Round(ex) - 3, cy - 5.5, 6, 10), 1, 1);
        }

        // 菱形: 选中的后画, 压在上面
        int first = FirstAtOrAfter(spans, msL);
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = first; i < spans.Length && spans[i].HitMs <= msR; i++)
            {
                var s = spans[i];
                bool selected = selection.Contains(s.Note);
                if (selected != (pass == 1)) continue;
                var fill = selected ? P.NoteDiamondSelected : s.IsFake ? P.NoteDiamondFake : P.NoteDiamond;
                P.DrawAt(dc, P.Diamond, fill, selected ? P.NoteSelectedOutline : P.KeyframeOutline,
                    Math.Round(vm.MsToX(s.HitMs)) + 0.5, cy);
            }
        }
    }

    private static int FirstAtOrAfter(Presentation.Timeline.NoteSpan[] spans, double ms)
    {
        int lo = 0, hi = spans.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (spans[mid].HitMs < ms) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    private static void DrawKeyframes(DrawingContext dc, TimelineViewModel vm, PropertyRow row, double cy, double msL, double msR)
    {
        var (kfs, times) = vm.KeyframesOf(row);
        int i = LowerBound(times, msL);
        for (; i < times.Count && times[i] <= msR; i++)
        {
            var k = kfs[i];
            bool selected = vm.IsSelected(new KeyframeRef(row.Property, k));
            var shape = k.Easing switch
            {
                HoldEasing => P.HoldSquare,
                LinearEasing => P.Diamond,
                _ => k.IsSplit ? P.HourglassSplit : P.Hourglass,
            };
            double kx = Math.Round(vm.MsToX(times[i])) + 0.5, ky = Math.Round(cy) + 0.5;
            P.DrawAt(dc, shape, selected ? P.KeyframeSelected : P.Keyframe, P.KeyframeOutline, kx, ky);
            // 双向关键帧: 中间一道竖缝, 表示在这一时刻跳变 (左半边是进入, 右半边是离开)
            if (k.IsSplit) dc.DrawLine(P.SplitSeam, new Point(kx, ky - 6), new Point(kx, ky + 6));
        }
    }

    /// <summary>拍号行: 每个拍号点一面小旗 + 拍号文字 (选中的小旗同选中的关键帧, 游标处的文字高亮); 左边看不见的点的拍号贴在左边缘。</summary>
    private static void DrawMeters(DrawingContext dc, TimelineViewModel vm, TimelineRow row, double y, double width)
    {
        double cy = y + row.Height / 2;
        var markers = vm.MeterMarkers();
        for (int i = 0; i < markers.Count; i++)
        {
            var m = markers[i];
            double x = Math.Round(m.X) + 0.5;
            if (x >= -8)
            {
                dc.DrawLine(P.MeterLine, new Point(x, y + 2), new Point(x, y + row.Height - 2));
                var fill = m.Selected ? P.KeyframeSelected : m.AtPlayhead ? P.MeterMarkerActive : P.MeterMarker;
                P.DrawAt(dc, P.MeterFlag, fill, m.Selected ? P.MeterSelectedOutline : null, x, cy + 1);
            }
            var text = P.TextOf(m.Text, m.AtPlayhead ? P.Value : P.MeterText, 11);
            double tx = Math.Max(2, x + 9);
            double right = i + 1 < markers.Count ? markers[i + 1].X - 4 : width;
            P.DrawTextClipped(dc, text, tx, cy, right);
        }
    }

    /// <summary>表达式文本框 (不随时间滚动, 同 AE); 出错时右侧显示错误信息。</summary>
    private static void DrawExpression(DrawingContext dc, TimelineViewModel vm, ExpressionRow row, double y, double width)
    {
        var field = new Rect(4, y + 2, Math.Max(0, width - 8), row.Height - 4);
        dc.DrawRectangle(P.ExpressionFieldBg, P.ExpressionFieldBorder, field, 2, 2);
        bool enabled = row.Target.ExpressionEnabled;
        double cy = y + TimelineViewModel.RowHeight / 2;
        double textRight = field.Right - 6;
        if (enabled && vm.ExpressionErrorOf(row.PropertyRow) is { } error)
        {
            int nl = error.IndexOfAny(['\r', '\n']);
            var et = P.TextOf("⚠ " + (nl >= 0 ? error[..nl] : error), P.ErrorText, 11);
            double ex = Math.Max(field.X + field.Width * 0.45, field.Right - 6 - et.Width);
            P.DrawTextClipped(dc, et, ex, cy, field.Right - 6);
            textRight = ex - 12;
        }
        // 启用时语法高亮 (同编辑框), 停用时整段暗色
        var tokens = enabled ? vm.ExpressionPreviewTokens(row) : null;
        for (int i = 0; i < row.Lines.Count; i++)
        {
            var ft = tokens is not null ? Expressions.ExpressionHighlighting.LineText(row.Lines[i], tokens[i]) : P.CodeTextOf(row.Lines[i], P.TextDim);
            P.DrawTextClipped(dc, ft, field.X + 6, cy + i * TimelineViewModel.ExpressionLineHeight, textRight);
        }
    }

    private float[] _waveMin = [], _waveMax = [];

    private void DrawAudio(DrawingContext dc, TimelineViewModel vm, TimelineRow row, double y, double width)
    {
        if (vm.AudioBarSpan() is not var (s, e)) return;
        var audio = vm.Audio;
        double x0 = Math.Max(-2, vm.MsToX(s)), x1 = Math.Min(width + 2, vm.MsToX(e));
        if (x1 <= x0) return;
        var bar = new Rect(x0, y + 2, x1 - x0, row.Height - 4);
        dc.DrawRectangle(audio.IsLocked ? P.AudioBarLocked : P.AudioBar, null, bar, 2, 2);

        string label = audio.State switch
        {
            AudioTrackState.Loading => audio.FileName + "  (解码中…)",
            AudioTrackState.Failed => audio.FileName + "  (无法解码: " + audio.Error + ")",
            _ => audio.FileName ?? "",
        };
        var brush = audio.State == AudioTrackState.Failed ? P.ErrorText : P.Text;
        P.DrawTextClipped(dc, P.TextOf(label, brush, 11), Math.Max(4, x0 + 4), y + TimelineViewModel.RowHeight / 2, width);

        if (!row.IsExpanded || audio.Peaks is not { } peaks) return;
        DrawWaveform(dc, vm, peaks, x0, x1, y + TimelineViewModel.RowHeight, row.Height - TimelineViewModel.RowHeight - 4);
    }

    /// <summary>每像素一列的波形, 画成一个填充多边形 (上包络正向、下包络反向)。</summary>
    private void DrawWaveform(DrawingContext dc, TimelineViewModel vm, WaveformPeaks peaks, double x0, double x1, double top, double height)
    {
        int left = (int)Math.Floor(Math.Max(0, x0)), right = (int)Math.Ceiling(Math.Min(Bounds.Width, x1));
        int n = right - left;
        if (n <= 1 || height <= 2) return;
        if (_waveMin.Length < n)
        {
            _waveMin = new float[n];
            _waveMax = new float[n];
        }
        var min = _waveMin.AsSpan(0, n);
        var max = _waveMax.AsSpan(0, n);
        double msPerPx = 1 / vm.PxPerMs;
        peaks.Sample(vm.XToMs(left) - vm.Audio.OffsetMs, msPerPx, min, max);

        double mid = top + height / 2, half = height / 2 * Math.Max(0.15, vm.Audio.Volume);
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(left, mid - Math.Max(max[0] * half, 0.5)), true);
            for (int i = 1; i < n; i++) ctx.LineTo(new Point(left + i, mid - Math.Max(max[i] * half, 0.5)));
            for (int i = n - 1; i >= 0; i--) ctx.LineTo(new Point(left + i, mid - Math.Min(min[i] * half, -0.5)));
            ctx.EndFigure(true);
        }
        dc.DrawGeometry(P.Waveform, null, geo);
    }

    private static int LowerBound(IReadOnlyList<double> a, double v)
    {
        int lo = 0, hi = a.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (a[mid] < v) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var vm = ViewModel;
        if (vm is null || TryBeginPan(e)) return;
        Focus();
        var p = e.GetPosition(this);
        vm.GraphPointerPressed(p.X, p.Y, Mods(e.KeyModifiers), ButtonOf(e), e.ClickCount);
        e.Pointer.Capture(this);
        StartAutoScroll();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var vm = ViewModel;
        if (vm is null || TryPan(e)) return;
        var p = e.GetPosition(this);
        vm.GraphPointerMoved(p.X, p.Y, Mods(e.KeyModifiers));
        if (vm.IsInteracting) return;
        var row = vm.RowAtY(p.Y);
        string? tip = row is ExpressionRow er ? vm.ExpressionTooltip(er) : null;
        if (row is ExpressionRow) Cursor = TextCursor;
        else if (vm.HitTestNote(p.X, p.Y) is { } nh) Cursor = nh.Tail ? ResizeCursor : HandCursor;
        else if (vm.HitTestKeyframe(p.X, p.Y) is not null) Cursor = HandCursor;
        else if (row is MeterRow && vm.MeterMarkerAt(p.X) >= 0) Cursor = HandCursor;
        else if (vm.HitTestDurationEnd(p.X, p.Y))
        {
            Cursor = ResizeCursor;
            tip = vm.DurationTooltip;
        }
        else if (row is LineRow l && vm.HitTestLayerBar(l, p.X) is LayerBarZone.StartEdge or LayerBarZone.EndEdge) Cursor = ResizeCursor;
        else Cursor = Cursor.Default;
        SetTip(tip);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var vm = ViewModel;
        if (vm is null || TryEndPan(e)) return;
        var p = e.GetPosition(this);
        StopAutoScroll();
        vm.GraphPointerReleased(p.X, p.Y, Mods(e.KeyModifiers));
        e.Pointer.Capture(null);
        if (e.InitialPressMouseButton == MouseButton.Right) ContextMenuRequested?.Invoke(this, p);
    }

    /// <summary>右键 (松开时): 关键帧的右键菜单。</summary>
    public event EventHandler<Point>? ContextMenuRequested;
}
