namespace Axphi.Presentation.Easings;

/// <summary>
/// 曲线编辑器的坐标换算: 横轴 t∈[0,1] 占满宽度 (两侧留 <see cref="Pad"/>), 纵轴显示 [MinY, MaxY] (上方为大)。
/// 纵向范围比 [0,1] 大, 给过冲的曲线和控制点留出空间。
/// </summary>
public readonly record struct EasingGraphLayout(double Width, double Height, double MinY, double MaxY, double Pad = 12)
{
    private double PlotW => Math.Max(1, Width - 2 * Pad);
    private double PlotH => Math.Max(1, Height - 2 * Pad);

    public double ToPixelX(double x) => Pad + x * PlotW;

    public double ToPixelY(double y) => Pad + (MaxY - y) / (MaxY - MinY) * PlotH;

    public double ToUnitX(double px) => (px - Pad) / PlotW;

    public double ToUnitY(double py) => MaxY - (py - Pad) / PlotH * (MaxY - MinY);
}
