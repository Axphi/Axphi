using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Axphi.Presentation.Timeline;
using P = Axphi.Controls.Timeline.TimelinePalette;

namespace Axphi.Controls.Timeline;

/// <summary>
/// BPM 曲线的浮出小图 (悬停在 BPM 行的连接条上, 或正在改采样方式时): 精确的缓动曲线 (橙) 和实际生效的阶梯 (青绿, 画在上层)。
/// 直角的正方形; 顶上左边是等分数 ("16 等分"), 右边是采样方式; 绘图区上下两条横线标出 BPM 的范围 (一般就是起止 BPM)。
/// 这一层盖住时间尺、尺子道和关键帧区域 (不接收指针), 所以 BPM 行靠近顶部时小图也能画在它上方。
/// 位置和曲线由 <see cref="TimelineViewModel.BpmRampPopupView"/> 给出 (相对关键帧区域); <see cref="GraphOffsetX"/> / <see cref="GraphOffsetY"/>
/// 是关键帧区域左上角在这一层里的位置。这一层放在窗口的浮层 (OverlayLayer) 里, 所以小图可以伸出时间线面板, 盖在预览区上。
/// </summary>
public sealed class BpmRampPopupLayer : Control
{
    private TimelineViewModel? _vm;

    public BpmRampPopupLayer()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
    }

    /// <summary>关键帧区域顶边在这一层里的 Y。</summary>
    public double GraphOffsetY { get; set; }

    /// <summary>关键帧区域左边在这一层里的 X。</summary>
    public double GraphOffsetX { get; set; }

    public TimelineViewModel? ViewModel
    {
        get => _vm;
        set
        {
            if (_vm is not null) _vm.Invalidated -= OnInvalidated;
            _vm = value;
            if (_vm is not null) _vm.Invalidated += OnInvalidated;
            InvalidateVisual();
        }
    }

    private void OnInvalidated(object? sender, EventArgs e) => InvalidateVisual();

    public override void Render(DrawingContext dc)
    {
        if (_vm?.BpmRampPopupView() is not { } pop) return;
        var box = new Rect(Math.Round(pop.X + GraphOffsetX) + 0.5, Math.Round(pop.Y + GraphOffsetY) + 0.5, pop.Width, pop.Height);
        dc.DrawRectangle(P.BpmPopupBg, P.BpmPopupBorder, box);

        // 顶上一行: 左 "N 等分", 右 采样方式
        var sampling = P.TextOf(pop.SamplingText, P.Text, 10);
        double samplingX = Math.Max(box.X + box.Width / 2, box.Right - 8 - sampling.Width);
        P.DrawTextClipped(dc, sampling, samplingX, box.Y + 12, box.Right - 6);
        var steps = P.TextOf(pop.StepsText, P.Text, 10);
        P.DrawTextClipped(dc, steps, box.X + 8, box.Y + 12, samplingX - 8);

        // 绘图区: 左边留出 BPM 刻度的位置
        var maxText = P.TextOf(TimeFormat.Number(Math.Round(pop.MaxBpm, 1)), P.TextDim, 9);
        var minText = P.TextOf(TimeFormat.Number(Math.Round(pop.MinBpm, 1)), P.TextDim, 9);
        double left = box.X + 8 + Math.Max(maxText.Width, minText.Width), right = box.Right - 8;
        double top = box.Y + 26, bottom = box.Bottom - 18;
        if (right - left < 20 || bottom - top < 10) return;
        dc.DrawText(maxText, new Point(left - 3 - maxText.Width, top - maxText.Height / 2));
        dc.DrawText(minText, new Point(left - 3 - minText.Width, bottom - minText.Height / 2));
        dc.DrawLine(P.BpmPopupGrid, new Point(left, top), new Point(right, top));
        dc.DrawLine(P.BpmPopupGrid, new Point(left, bottom), new Point(right, bottom));

        double span = pop.MaxBpm - pop.MinBpm;
        double X(double u) => left + (right - left) * u;
        double Y(double bpm) => bottom - (bottom - top) * (bpm - pop.MinBpm) / span;

        using (dc.PushClip(new Rect(left - 1, top - 2, right - left + 2, bottom - top + 4)))
        {
            // 精确曲线
            var curve = new StreamGeometry();
            using (var ctx = curve.Open())
            {
                ctx.BeginFigure(new Point(X(pop.Curve[0].U), Y(pop.Curve[0].Bpm)), false);
                for (int i = 1; i < pop.Curve.Count; i++) ctx.LineTo(new Point(X(pop.Curve[i].U), Y(pop.Curve[i].Bpm)));
                ctx.EndFigure(false);
            }
            dc.DrawGeometry(null, P.BpmPopupCurve, curve);

            // 实际生效的阶梯 (上层)
            int n = pop.Steps.Count;
            var stairs = new StreamGeometry();
            using (var ctx = stairs.Open())
            {
                ctx.BeginFigure(new Point(X(0), Y(pop.Steps[0])), false);
                for (int i = 0; i < n; i++)
                {
                    double y = Y(pop.Steps[i]);
                    if (i > 0) ctx.LineTo(new Point(X((double)i / n), y));
                    ctx.LineTo(new Point(X((double)(i + 1) / n), y));
                }
                ctx.EndFigure(false);
            }
            dc.DrawGeometry(null, P.BpmPopupSteps, stairs);
        }

        // 图例
        var curveLabel = P.TextOf("— 曲线", P.BpmPopupCurveText, 9);
        var stepsLabel = P.TextOf("— 实际", P.BpmPopupStepsText, 9);
        double ly = box.Bottom - 14;
        dc.DrawText(stepsLabel, new Point(right - stepsLabel.Width, ly));
        dc.DrawText(curveLabel, new Point(right - stepsLabel.Width - 10 - curveLabel.Width, ly));
    }
}
