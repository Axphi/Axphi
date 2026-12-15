using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using CoreEasing = Axphi.Core.Animation.Easing;

namespace Axphi.Controls.EasingEditor;

/// <summary>缓动曲线的小缩略图 (预设、收藏列表里用)。曲线在 <see cref="Easing"/> 或尺寸变化时采样一次。</summary>
public sealed class EasingThumbnail : Control
{
    public static readonly StyledProperty<CoreEasing?> EasingProperty =
        AvaloniaProperty.Register<EasingThumbnail, CoreEasing?>(nameof(Easing));

    private static readonly IPen CurvePen = new ImmutablePen(Color.Parse("#C8C8C8").ToUInt32(), 1.5, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
    private static readonly IPen FramePen = new ImmutablePen(Color.Parse("#3A3A3A").ToUInt32(), 1);
    private const int SampleCount = 40;
    private const double Pad = 3;

    private StreamGeometry? _geometry;
    private Rect _unit;

    public CoreEasing? Easing
    {
        get => GetValue(EasingProperty);
        set => SetValue(EasingProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == EasingProperty || change.Property == BoundsProperty) Rebuild();
    }

    private void Rebuild()
    {
        _geometry = null;
        double w = Bounds.Width - 2 * Pad, h = Bounds.Height - 2 * Pad;
        if (Easing is { } easing && w > 0 && h > 0)
        {
            var ys = new double[SampleCount + 1];
            double lo = 0, hi = 1;
            for (int i = 0; i <= SampleCount; i++)
            {
                double y = easing.Evaluate((double)i / SampleCount);
                ys[i] = double.IsFinite(y) ? y : 0;
                lo = Math.Min(lo, ys[i]);
                hi = Math.Max(hi, ys[i]);
            }
            double Y(double v) => Pad + (hi - v) / (hi - lo) * h;
            _unit = new Rect(Pad, Y(1), w, Y(0) - Y(1));
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(new Point(Pad, Y(ys[0])), false);
                for (int i = 1; i <= SampleCount; i++) ctx.LineTo(new Point(Pad + w * i / SampleCount, Y(ys[i])));
                if (Math.Abs(ys[^1] - 1) > 1e-9) ctx.LineTo(new Point(Pad + w, Y(1))); // 定格: 终点跳变
                ctx.EndFigure(false);
            }
            _geometry = g;
        }
        InvalidateVisual();
    }

    public override void Render(DrawingContext dc)
    {
        if (_geometry is null) return;
        dc.DrawRectangle(null, FramePen, _unit);
        dc.DrawGeometry(null, CurvePen, _geometry);
    }
}
