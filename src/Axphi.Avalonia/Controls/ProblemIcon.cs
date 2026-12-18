using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Axphi.Controls;

/// <summary>问题图标的种类。</summary>
public enum ProblemIconKind
{
    /// <summary>错误: 红色圆形里一个白色 ×。</summary>
    Error,

    /// <summary>警告: 黄色三角形里一个深色 !。</summary>
    Warning,

    /// <summary>没有问题: 绿色的 ✓。</summary>
    Ok,
}

/// <summary>
/// 问题栏和问题列表里的图标 (矢量绘制, 按 16×16 设计, 缩放到控件大小)。
/// 时间线上原地的错误 / 警告标记也用它画 (<see cref="Draw"/>), 两处的级别和样子一致。
/// </summary>
public class ProblemIcon : Control
{
    public static readonly StyledProperty<ProblemIconKind> KindProperty =
        AvaloniaProperty.Register<ProblemIcon, ProblemIconKind>(nameof(Kind));

    private static readonly IBrush ErrorFill = new ImmutableSolidColorBrush(Color.Parse("#E5484D"));
    private static readonly IBrush WarningFill = new ImmutableSolidColorBrush(Color.Parse("#F2C037"));
    private static readonly IPen ErrorMark = new ImmutablePen(Brushes.White, 1.7, lineCap: PenLineCap.Round);
    private static readonly IPen WarningMark = new ImmutablePen(new ImmutableSolidColorBrush(Color.Parse("#1E1E1E")), 1.8, lineCap: PenLineCap.Round);
    private static readonly IBrush WarningDot = new ImmutableSolidColorBrush(Color.Parse("#1E1E1E"));
    private static readonly IPen OkMark = new ImmutablePen(new ImmutableSolidColorBrush(Color.Parse("#3DCB6C")), 2.2,
        lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
    private static readonly Geometry Triangle = Geometry.Parse("M 8,1.3 C 8.5,1.3 8.9,1.55 9.15,2 L 15.3,13.2 C 15.8,14.1 15.2,15 14.2,15 L 1.8,15 C 0.8,15 0.2,14.1 0.7,13.2 L 6.85,2 C 7.1,1.55 7.5,1.3 8,1.3 Z");
    private static readonly Geometry Check = Geometry.Parse("M 3.2,8.6 L 6.4,11.8 L 12.8,4.6");

    static ProblemIcon()
    {
        AffectsRender<ProblemIcon>(KindProperty);
    }

    public ProblemIcon()
    {
        Width = 14;
        Height = 14;
    }

    public ProblemIconKind Kind
    {
        get => GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        double size = Math.Min(Bounds.Width, Bounds.Height);
        if (size <= 0) return;
        Draw(context, Kind, new Point(Bounds.Width / 2, Bounds.Height / 2), size);
    }

    /// <summary>以 <paramref name="center"/> 为中心画一个边长 <paramref name="size"/> 的图标。</summary>
    public static void Draw(DrawingContext context, ProblemIconKind kind, Point center, double size)
    {
        double scale = size / 16;
        using var _ = context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(center.X - size / 2, center.Y - size / 2));
        switch (kind)
        {
            case ProblemIconKind.Error:
                context.DrawEllipse(ErrorFill, null, new Point(8, 8), 7.5, 7.5);
                context.DrawLine(ErrorMark, new Point(5.4, 5.4), new Point(10.6, 10.6));
                context.DrawLine(ErrorMark, new Point(10.6, 5.4), new Point(5.4, 10.6));
                break;
            case ProblemIconKind.Warning:
                context.DrawGeometry(WarningFill, null, Triangle);
                context.DrawLine(WarningMark, new Point(8, 5.6), new Point(8, 9.7));
                context.DrawEllipse(WarningDot, null, new Point(8, 12.3), 1.05, 1.05);
                break;
            default:
                context.DrawGeometry(null, OkMark, Check);
                break;
        }
    }
}
