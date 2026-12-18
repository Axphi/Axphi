using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Axphi.Core.Animation;
using Axphi.Input;
using Axphi.Presentation.Audio;
using Axphi.Presentation.Timeline;
using P = Axphi.Controls.Timeline.TimelinePalette;

namespace Axphi.Controls.Timeline;

/// <summary>
/// 关键帧区域: 网格、图层条 (含 note 打击刻度)、关键帧 (菱形, 命中为方块)、表达式文本、游标、框选。
/// 只画可见的行; 每行的关键帧和 note 用二分查找只取可见时间范围内的。
/// 悬停在 note 行上叠在一起的 note 上时, 指针旁显示 "×N"; note 行的下边缘可以上下拖动改行高。
/// </summary>
public sealed class TimelineGraphCanvas : TimelineCanvasBase
{
    /// <summary>悬停处叠在一起的 note 个数和指针位置 (视图坐标); 没有时为 null。</summary>
    private (double X, double Y, int Count)? _stackBadge;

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

        // BPM 为 0 的冻结: 拍子不走, 没有网格线, 画一层淡色
        foreach (var (fx0, fx1) in vm.FrozenSpans())
            if (fx1 > fx0) dc.DrawRectangle(P.FrozenTint, null, new Rect(fx0, 0, fx1 - fx0, b.Height));

        // 网格: 母尺的线 (被别的显示尺代替的不画)
        foreach (var g in vm.BeatGrid())
        {
            if (g.Covered) continue;
            double x = Math.Round(g.X) + 0.5;
            dc.DrawLine(P.Grid[g.Level], new Point(x, 0), new Point(x, b.Height));
        }

        // 派生尺子 (连音等) 是显示尺的段: 淡底色和它的刻度
        foreach (var r in vm.DerivedRulerViews())
        {
            var ink = P.RulerColor(r.ColorIndex);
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
                case PropertyRow p:
                    // BPM 行: 先画 BPM 曲线的连接条, 关键帧压在上面
                    if (ReferenceEquals(p.Property, vm.Chart.TempoProperty)) DrawBpmRamps(dc, vm);
                    DrawKeyframes(dc, vm, p, y + row.Height / 2, msL, msR);
                    break;
                case AudioRow: DrawAudio(dc, vm, row, y, b.Width); break;
                case AudioVolumeRow: DrawAudioWaveform(dc, vm, row, y, b.Width); break;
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

        // 正在创建的尺子 (用新尺子将用的颜色): 两个把手的线、中间淡底色和松开后的刻度
        if (vm.RulerDraftViewData() is { } draft)
        {
            var ink = P.RulerColor(draft.ColorIndex);
            double l = Math.Max(-2, draft.X0), r = Math.Min(b.Width + 2, draft.X1);
            if (r > l) dc.DrawRectangle(ink.DraftTint, null, new Rect(l, 0, r - l, b.Height));
            foreach (double tx in draft.Ticks)
            {
                double x = Math.Round(tx) + 0.5;
                dc.DrawLine(ink.Grid, new Point(x, 0), new Point(x, b.Height));
            }
            foreach (double hx in new[] { draft.X0, draft.X1 })
            {
                double x = Math.Round(hx) + 0.5;
                if (x >= 0 && x <= b.Width) dc.DrawLine(ink.Handle, new Point(x, 0), new Point(x, b.Height));
            }
        }

        double px = Math.Round(vm.MsToX(vm.Playhead.Ms)) + 0.5;
        if (px >= 0 && px <= b.Width) dc.DrawLine(P.Playhead, new Point(px, 0), new Point(px, b.Height));

        // 正在拖动下边缘改高度的 note 行: 高亮那条边
        if (vm.ResizingNoteRowLine is { } resizing && vm.Rows.OfType<NoteRow>().FirstOrDefault(r => ReferenceEquals(r.Line, resizing)) is { } rr)
        {
            double ey = Math.Round(rr.Bottom - top) - 0.5;
            dc.DrawLine(P.AccentPen, new Point(0, ey), new Point(b.Width, ey));
        }

        if (vm.Marquee is var (x0, y0, x1, y1))
        {
            var r = new Rect(new Point(x0, y0), new Point(x1, y1)).Normalize();
            dc.DrawRectangle(P.AccentFaint, P.AccentPen, r);
        }

        if (_stackBadge is var (bx, by, count) && !vm.IsInteracting) DrawStackBadge(dc, bx, by, count, b.Width);
    }

    /// <summary>"×N" 小标签: 画在指针右上方 (靠右边缘时放到左边)。</summary>
    private static void DrawStackBadge(DrawingContext dc, double x, double y, int count, double width)
    {
        var text = P.TextOf("×" + count, P.Text, 11);
        double w = Math.Ceiling(text.Width) + 8, h = 15;
        double left = x + 12 + w > width ? x - 12 - w : x + 12;
        var rect = new Rect(Math.Round(left) + 0.5, Math.Round(y - h - 4) + 0.5, w, h);
        dc.DrawRectangle(P.StackBadgeBg, P.AccentPen, rect, 3, 3);
        dc.DrawText(text, new Point(Math.Round(rect.X + (w - text.Width) / 2), Math.Round(rect.Y + (h - text.Height) / 2)));
    }

    private void SetStackBadge((double X, double Y, int Count)? badge)
    {
        if (_stackBadge == badge) return;
        _stackBadge = badge;
        InvalidateVisual();
    }

    private static void DrawLineBar(DrawingContext dc, TimelineViewModel vm, LineRow row, double y, double width, double msL, double msR)
    {
        // 没设置的一端跟随工程 (0 / 工程结尾), 不画修剪把手
        var (s, e) = vm.EdgesOf(row.Line);
        double x0 = Math.Max(-2, vm.MsToX(s)), x1 = Math.Min(width + 2, vm.MsToX(e));
        if (x1 <= x0) return;
        var bar = new Rect(x0, y + 3, x1 - x0, row.Height - 6);
        dc.DrawRectangle(P.LabelBar(row.LabelIndex, vm.IsSelected(row)), null, bar, 2, 2);

        // 设置了的一端画出修剪把手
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

    /// <summary>
    /// note 行: 判定线上的所有 note (同旧版)。打击时刻画菱形 (颜色按种类: Tap / Hold 青, Drag 黄, Flick 红), Hold 画出持续区间和尾巴把手;
    /// 选中的高亮。重叠的 note 分道: 每道变细, 菱形和 Hold 条跟着缩小 (行拉高时最多到默认大小, 整簇居中)。
    /// 道太细的簇收起: 按整行画。菱形按簇画 (挨得太近、会叠在一起的 note 画成一个叠放的图形, 见 <see cref="DrawClusters"/>)。只画可见时间范围内的。
    /// </summary>
    private static void DrawNotes(DrawingContext dc, TimelineViewModel vm, NoteRow row, double y, double width, double msL, double msR)
    {
        var spans = vm.NoteSpansOf(row.Line);
        var selection = vm.Notes;
        int first = vm.FirstNoteReaching(row.Line, msL);

        // Hold 区间 (打击时刻在左边看不见的也要画)
        for (int i = first; i < spans.Length && spans[i].HitMs <= msR; i++)
        {
            var s = spans[i];
            if (!s.IsHold || s.EndMs < msL) continue;
            var (cy, scale) = NoteLane(row, s, y);
            double hx = vm.MsToX(s.HitMs), ex = vm.MsToX(s.EndMs);
            double x0 = Math.Max(-2, hx), x1 = Math.Min(width + 2, ex);
            bool selected = selection.Contains(s.Note);
            double barH = Math.Max(2, Math.Round(6 * scale));
            if (x1 > x0) dc.DrawRectangle(selected ? P.NoteHoldSelected : P.NoteHold, null, new Rect(x0, cy - barH / 2 - 0.5, x1 - x0, barH));
            if (ex - hx > 8 && ex >= -4 && ex <= width + 4)
            {
                double tailH = Math.Max(3, Math.Round(10 * scale));
                dc.DrawRectangle(P.NoteHoldTail, null, new Rect(Math.Round(ex) - 3, cy - tailH / 2 - 0.5, 6, tailH), 1, 1);
            }
        }

        DrawClusters(dc, vm, row, spans, y, width, selection);
    }

    /// <summary>选中的 note 中间本色小菱形的大小 (相对整个菱形)。</summary>
    private const double SelectedCoreScale = 0.5;

    /// <summary>
    /// 菱形: 每簇 (见 <see cref="NoteClusters"/>) 画一个图形, 在簇里最早的 note 处; 两个以上时画成向右上错开叠放的两个菱形,
    /// 前面是画在最上面的 note (选中的优先), 后面是簇里的另一个 (簇里还有别的选中 note 时是选中色)。顶上是选中 note 的簇后画, 压在上面。
    /// 两个以上的簇在右边标出个数 (同悬停的 "×N"), 但只在放得下时: 标签不能盖住任何菱形, 也不和别的标签重叠, 放不下就不画 (悬停可以看到)。
    /// </summary>
    private static void DrawClusters(DrawingContext dc, TimelineViewModel vm, NoteRow row, Presentation.Timeline.NoteSpan[] spans, double y,
        double width, Presentation.Editing.NoteSelection selection)
    {
        var clusters = vm.NoteClustersOf(row);
        double pad = Presentation.Timeline.NoteClusters.DiamondSize + Presentation.Timeline.NoteClusters.StackOffset + 2;
        int first = Presentation.Timeline.NoteClusters.LowerBound(clusters, vm.XToMs(-pad));
        int end = Presentation.Timeline.NoteClusters.LowerBound(clusters, vm.XToMs(width + pad));
        // 标签要避开的菱形: 右边看不见的地方多算一些 (标签可能伸到那里)
        int endForLabels = Presentation.Timeline.NoteClusters.LowerBound(clusters, vm.XToMs(width + 80));

        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = first; i < end; i++)
            {
                var c = clusters[i];
                var top = vm.ClusterTop(row, c);
                bool selected = selection.Contains(top);
                if (selected != (pass == 1)) continue;
                var (x, cy) = ClusterCentre(vm, c, y);
                double scale = c.Scale;
                var topSpan = SpanOfMember(spans, c, top);
                if (c.Count >= 2)
                {
                    // 后面那个: 簇里另一个 note (排在顶上那个之前的, 顶上是第一个时取第二个)
                    int k = Array.FindIndex(c.Members, m => ReferenceEquals(spans[m].Note, top));
                    var back = spans[c.Members[k > 0 ? k - 1 : 1]];
                    bool otherSelected = c.Members.Any(m => !ReferenceEquals(spans[m].Note, top) && selection.Contains(spans[m].Note));
                    double off = c.StackOffset;
                    using (dc.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(x + off, cy - off)))
                        dc.DrawGeometry(otherSelected ? P.NoteDiamondSelected : P.NoteFill(back.Kind, back.IsFake), P.KeyframeOutline, P.Diamond);
                }
                using (dc.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(x, cy)))
                {
                    if (!selected)
                    {
                        dc.DrawGeometry(P.NoteFill(topSpan.Kind, topSpan.IsFake), P.KeyframeOutline, P.Diamond);
                        continue;
                    }
                    // 选中: 绿色加白边, 中间是本色的小菱形
                    dc.DrawGeometry(P.NoteDiamondSelected, P.NoteSelectedOutline, P.Diamond);
                    using (dc.PushTransform(Matrix.CreateScale(SelectedCoreScale, SelectedCoreScale)))
                        dc.DrawGeometry(P.NoteFill(topSpan.Kind, false), P.NoteCoreOutline, P.Diamond);
                }
            }
        }

        // 个数标签
        var labels = new List<Rect>();
        for (int i = first; i < end; i++)
        {
            var c = clusters[i];
            if (c.Count < 2) continue;
            var (x, cy) = ClusterCentre(vm, c, y);
            var text = P.TextOf(c.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), P.NoteCountText, 10);
            double w = Math.Ceiling(text.Width) + 4, h = Math.Ceiling(text.Height);
            double left = Math.Round(x + c.StackOffset + c.DiamondSize / 2) + 2;
            var rect = new Rect(left, Math.Round(cy - h / 2), w, h);
            if (labels.Any(r => r.Intersects(rect))) continue;
            bool blocked = false;
            int j = Presentation.Timeline.NoteClusters.LowerBound(clusters, vm.XToMs(rect.X - pad));
            for (; j < endForLabels && !blocked; j++)
                if (j != i && DiamondBounds(vm, clusters[j], y).Intersects(rect)) blocked = true;
            if (blocked) continue;
            dc.DrawRectangle(P.NoteCountBg, null, rect, 2, 2);
            dc.DrawText(text, new Point(left + 2, rect.Y));
            labels.Add(rect);
        }
    }

    /// <summary>簇的菱形中心 (视图坐标; 叠放时是前面那个菱形)。整行的簇取行的中线 (对齐像素)。</summary>
    private static (double X, double Cy) ClusterCentre(TimelineViewModel vm, Presentation.Timeline.NoteCluster c, double rowY)
    {
        double x = Math.Round(vm.MsToX(c.AnchorMs)) + 0.5;
        double cy = c.Scale >= 1 && c.BandOffset == 0 ? Math.Round(rowY + c.BandHeight / 2) + 0.5 : rowY + c.BandOffset + c.BandHeight / 2;
        return (x, cy);
    }

    /// <summary>簇画出来占的矩形 (两个菱形都算)。</summary>
    private static Rect DiamondBounds(TimelineViewModel vm, Presentation.Timeline.NoteCluster c, double rowY)
    {
        var (x, cy) = ClusterCentre(vm, c, rowY);
        double half = c.DiamondSize / 2, off = c.StackOffset;
        return new Rect(x - half, cy - half - off, 2 * half + off, 2 * half + off);
    }

    private static Presentation.Timeline.NoteSpan SpanOfMember(Presentation.Timeline.NoteSpan[] spans, Presentation.Timeline.NoteCluster c, Core.Model.Note note)
    {
        foreach (int m in c.Members)
            if (ReferenceEquals(spans[m].Note, note)) return spans[m];
        return spans[c.Members[^1]];
    }

    /// <summary>note 所在道的中线 (视图 y) 和图形的缩放 (整行 / 收起的簇为 1; 分道时按道高缩小, 最大 1)。</summary>
    private static (double Cy, double Scale) NoteLane(NoteRow row, in Presentation.Timeline.NoteSpan s, double rowY)
    {
        if (s.LaneCount <= 1 || TimelineViewModel.IsCollapsed(row, s)) return (Math.Round(rowY + row.Height / 2) + 0.5, 1);
        var (off, h) = TimelineViewModel.NoteBand(row, s);
        return (rowY + off + h / 2, Math.Clamp(h / 11, 0.3, 1));
    }

    private static void DrawKeyframes(DrawingContext dc, TimelineViewModel vm, PropertyRow row, double cy, double msL, double msR)
    {
        var (kfs, times) = vm.KeyframesOf(row);
        int i = LowerBound(times, msL);
        for (; i < times.Count && times[i] <= msR; i++)
        {
            var k = kfs[i];
            bool selected = vm.Selection.IsSelected(new KeyframeRef(row.Property, k));
            var shape = k.Easing switch
            {
                HoldEasing => P.HoldSquare,
                LinearEasing => P.Diamond,
                _ => P.Hourglass,
            };
            double kx = Math.Round(vm.MsToX(times[i])) + 0.5, ky = Math.Round(cy) + 0.5;
            // 关键帧表达式: 表达式颜色的描边 + 小圆点 (出错时警告色)
            var exprState = vm.KeyframeExpressionStateOf(row.Property, k);
            var outline = exprState switch
            {
                KeyframeExpressionState.Active => P.KeyframeExpressionOutline,
                KeyframeExpressionState.Error => P.KeyframeExpressionErrorOutline,
                _ => P.KeyframeOutline,
            };
            P.DrawAt(dc, shape, selected ? P.KeyframeSelected : P.Keyframe, outline, kx, ky);
            // 双向关键帧: 中间一道竖缝, 表示在这一时刻跳变 (左半边是进入, 右半边是离开)
            if (k.IsSplit) dc.DrawLine(P.SplitSeam, new Point(kx, ky - 6), new Point(kx, ky + 6));
            if (exprState != KeyframeExpressionState.None)
                P.DrawExpressionDots(dc, k, exprState == KeyframeExpressionState.Error, kx, ky, 2.8, k.IsSplit ? 1.4 : 1.8);
        }
    }

    /// <summary>
    /// BPM 曲线的连接条 (缓动不是定格的两个 BPM 关键帧之间): 圆角横条, 上面是生成的等分尺的刻度 (等分点),
    /// 中间一个小牌子写着等分数 N。悬停 / 正在编辑的亮一些。
    /// </summary>
    private static void DrawBpmRamps(DrawingContext dc, TimelineViewModel vm)
    {
        foreach (var bar in vm.BpmRampBars())
        {
            var r = new Rect(bar.X0, Math.Round(bar.Top) + 0.5, Math.Max(1, bar.X1 - bar.X0), bar.Height);
            dc.DrawRectangle(bar.Hovered || bar.Active ? P.BpmRampBarHot : P.BpmRampBar, bar.Active ? P.BpmRampActivePen : null, r, 2, 2);
            foreach (double tx in bar.Ticks)
            {
                double x = Math.Round(tx) + 0.5;
                dc.DrawLine(P.BpmRampTick, new Point(x, r.Top + 2), new Point(x, r.Bottom - 2));
            }
            if (!bar.ShowLabel) continue;
            var label = new Rect(Math.Round(bar.LabelX) + 0.5, r.Top - 1.5, Math.Round(bar.LabelWidth), r.Height + 3);
            dc.DrawRectangle(P.BpmRampLabelBg, P.BpmRampLabelPen, label, 3, 3);
            var text = P.TextOf(bar.Label, P.BpmRampLabelText, 10);
            dc.DrawText(text, new Point(Math.Round(label.X + (label.Width - text.Width) / 2), Math.Round(label.Y + (label.Height - text.Height) / 2)));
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
            // 错误图标 (同问题栏) + 第一行错误信息
            var et = P.TextOf(nl >= 0 ? error[..nl] : error, P.ErrorText, 11);
            const double icon = 12, iconGap = 4;
            double ex = Math.Max(field.X + field.Width * 0.45 + icon + iconGap, field.Right - 6 - et.Width);
            ProblemIcon.Draw(dc, ProblemIconKind.Error, new Point(ex - iconGap - icon / 2, cy), icon);
            P.DrawTextClipped(dc, et, ex, cy, field.Right - 6);
            textRight = ex - icon - iconGap - 12;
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
        P.DrawTextClipped(dc, P.TextOf(label, brush, 11), Math.Max(4, x0 + 4), y + row.Height / 2, width);
    }

    /// <summary>音量行 (音频展开后): 音频条的延续, 上面画波形 (按音量缩放)。</summary>
    private void DrawAudioWaveform(DrawingContext dc, TimelineViewModel vm, TimelineRow row, double y, double width)
    {
        if (vm.AudioBarSpan() is not var (s, e)) return;
        var audio = vm.Audio;
        double x0 = Math.Max(-2, vm.MsToX(s)), x1 = Math.Min(width + 2, vm.MsToX(e));
        if (x1 <= x0) return;
        dc.DrawRectangle(audio.IsLocked ? P.AudioWaveBgLocked : P.AudioWaveBg, null, new Rect(x0, y + 1, x1 - x0, row.Height - 3), 2, 2);
        if (audio.Peaks is not { } peaks) return;
        DrawWaveform(dc, vm, peaks, x0, x1, y + 2, row.Height - 5);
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
        SetStackBadge(null);
        vm.ClearBpmRampHover(); // 按下后 (框选、拖动) 不再显示悬停的小图
        vm.GraphPointerPressed(p.X, p.Y, PlatformInput.Modifiers(e.KeyModifiers), ButtonOf(e), e.ClickCount);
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
        vm.GraphPointerMoved(p.X, p.Y, PlatformInput.Modifiers(e.KeyModifiers));
        WarpPointer(vm, p);
        if (vm.IsInteracting)
        {
            SetStackBadge(null);
            return;
        }
        var row = vm.RowAtY(p.Y);
        vm.UpdateBpmRampHover(p.X, p.Y);
        string? tip = row is ExpressionRow er ? vm.ExpressionTooltip(er) : null;
        // note 行上叠在一起的 note: 显示个数, Alt+单击轮流选中
        int stacked = row is NoteRow ? vm.NotesStackedAt(p.X, p.Y).Count : 0;
        SetStackBadge(stacked >= 2 ? (p.X, p.Y, stacked) : null);
        if (stacked >= 2) tip = $"这里叠着 {stacked} 个 note: Alt+单击轮流选中";
        if (row is ExpressionRow) Cursor = TextCursor;
        else if (vm.HitTestNote(p.X, p.Y) is { } nh) Cursor = nh.Tail ? ResizeCursor : HandCursor;
        else if (vm.HitTestNoteRowEdge(p.Y) is not null)
        {
            Cursor = VResizeCursor;
            tip ??= NoteRowEdgeTip;
        }
        else if (vm.HitTestKeyframe(p.X, p.Y) is { } kh)
        {
            Cursor = HandCursor;
            // 带表达式的关键帧: 提示里是表达式、存的值和错误
            if (row is PropertyRow kr) tip ??= vm.KeyframeExpressionTooltip(kr, kh.Keyframe);
        }
        else if (vm.HitTestBpmRamp(p.X, p.Y) is { } rampHit)
        {
            // BPM 曲线的连接条: 数字上是手形 (单击输入等分数); 曲线本身看浮出的小图
            Cursor = rampHit.Zone == BpmRampZone.Number ? HandCursor : Cursor.Default;
            tip ??= vm.BpmRampTooltip(p.X, p.Y);
        }
        else if (row is MeterRow && vm.MeterMarkerAt(p.X) >= 0)
        {
            Cursor = HandCursor;
            tip ??= vm.MeterRowTooltip(p.X);
        }
        else if (vm.HitTestDurationEnd(p.X, p.Y))
        {
            Cursor = ResizeCursor;
            tip = vm.DurationTooltip;
        }
        else if (row is LineRow l && vm.HitTestLayerBar(l, p.X) is LayerBarZone.StartEdge or LayerBarZone.EndEdge) Cursor = ResizeCursor;
        else Cursor = Cursor.Default;
        // 拍号行的空白处: 指针处的小节 (被截短的小节写出它有几拍)
        if (row is MeterRow) tip ??= vm.MeterRowTooltip(p.X);
        SetTip(tip);
    }

    /// <summary>
    /// 拖动 BPM 关键帧 (实时 A: 鼠标跟着关键帧) 时网格在鼠标下移动了: 把系统光标横向移到被拖的关键帧上。
    /// 不能移动光标的系统上什么都不做 (下一次移动照常按鼠标处计算)。
    /// </summary>
    private void WarpPointer(TimelineViewModel vm, Point p)
    {
        double dx = vm.TakePointerCorrection();
        if (dx == 0 || !CursorWarp.IsSupported) return;
        var screen = this.PointToScreen(p);
        if (CursorWarp.AreaAt(this, screen) is null) return; // macOS: 先定出坐标换算比例
        CursorWarp.TryMoveTo(this.PointToScreen(new Point(p.X + dx, p.Y)), out _);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        SetStackBadge(null);
        ViewModel?.ClearBpmRampHover();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var vm = ViewModel;
        if (vm is null || TryEndPan(e)) return;
        var p = e.GetPosition(this);
        StopAutoScroll();
        vm.GraphPointerReleased(p.X, p.Y, PlatformInput.Modifiers(e.KeyModifiers));
        e.Pointer.Capture(null);
        if (e.InitialPressMouseButton == MouseButton.Right) ContextMenuRequested?.Invoke(this, p);
    }

    /// <summary>右键 (松开时): 关键帧的右键菜单。</summary>
    public event EventHandler<Point>? ContextMenuRequested;
}
