using Avalonia;
using Avalonia.Controls;

namespace Axphi.Controls.EasingEditor;

/// <summary>
/// 缩略图网格: 固定宽度的格子按可用宽度排成尽量多的列 (不超过格子个数), 整个网格水平居中 (左右留白相等)。
/// 多于一行时列数只看宽度, 所以同样宽的几组网格 (特殊缓动的两组) 列对齐; 最后一行不满时从左边的列开始排。
/// 每行的高度取这一行里最高的格子。
/// </summary>
public sealed class TileGridPanel : Panel
{
    public static readonly StyledProperty<double> CellWidthProperty =
        AvaloniaProperty.Register<TileGridPanel, double>(nameof(CellWidth), 40);

    public static readonly StyledProperty<double> SpacingProperty =
        AvaloniaProperty.Register<TileGridPanel, double>(nameof(Spacing), 4);

    public static readonly StyledProperty<double> RowSpacingProperty =
        AvaloniaProperty.Register<TileGridPanel, double>(nameof(RowSpacing), 4);

    static TileGridPanel()
    {
        AffectsMeasure<TileGridPanel>(CellWidthProperty, SpacingProperty, RowSpacingProperty);
    }

    /// <summary>格子宽度。</summary>
    public double CellWidth
    {
        get => GetValue(CellWidthProperty);
        set => SetValue(CellWidthProperty, value);
    }

    /// <summary>列间距。</summary>
    public double Spacing
    {
        get => GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    /// <summary>行间距。</summary>
    public double RowSpacing
    {
        get => GetValue(RowSpacingProperty);
        set => SetValue(RowSpacingProperty, value);
    }

    private int Columns(double width)
    {
        int count = Math.Max(1, Children.Count);
        return double.IsFinite(width) ? Math.Clamp((int)Math.Floor((width + Spacing) / (CellWidth + Spacing)), 1, count) : count;
    }

    private double BlockWidth(int columns) => columns * CellWidth + (columns - 1) * Spacing;

    protected override Size MeasureOverride(Size availableSize)
    {
        int cols = Columns(availableSize.Width);
        foreach (var c in Children) c.Measure(new Size(CellWidth, double.PositiveInfinity));
        double height = 0;
        int rows = 0;
        for (int start = 0; start < Children.Count; start += cols, rows++) height += RowHeight(start, cols);
        if (rows > 1) height += (rows - 1) * RowSpacing;
        // 占满可用宽度 (居中在排列时做); 宽度无限时取网格本身的宽度
        double width = double.IsFinite(availableSize.Width) ? availableSize.Width : BlockWidth(cols);
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        int cols = Columns(finalSize.Width);
        double left = Math.Max(0, (finalSize.Width - BlockWidth(cols)) / 2);
        double y = 0;
        for (int start = 0; start < Children.Count; start += cols)
        {
            double rowH = RowHeight(start, cols);
            for (int i = start; i < Math.Min(start + cols, Children.Count); i++)
            {
                double x = left + (i - start) * (CellWidth + Spacing);
                Children[i].Arrange(new Rect(x, y, CellWidth, rowH));
            }
            y += rowH + RowSpacing;
        }
        return finalSize;
    }

    private double RowHeight(int start, int cols)
    {
        double h = 0;
        for (int i = start; i < Math.Min(start + cols, Children.Count); i++)
            h = Math.Max(h, Children[i].DesiredSize.Height);
        return h;
    }
}
