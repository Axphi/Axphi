namespace Axphi.Presentation.Easings;

/// <summary>
/// 曲线编辑器的坐标换算 (上方为大)。横纵同一比例 <see cref="Scale"/>, 所以单位方格 [0,1]×[0,1] 是正方形:
/// 纵向要显示 [MinY, MaxY] (比 [0,1] 大, 给过冲的曲线和控制点留空间), 横向要显示 [0,1], 四周至少留 <see cref="Pad"/>;
/// 取两者都放得下的最大比例。单位方格水平居中, 显示范围垂直居中; 过冲越大方格越小 (等比缩小)。
/// </summary>
public readonly record struct EasingGraphLayout(double Width, double Height, double MinY, double MaxY, double Pad = 12)
{
    /// <summary>单位长度对应的像素 (单位方格的边长)。</summary>
    public double Scale => Math.Max(1, Math.Min(Width - 2 * Pad, (Height - 2 * Pad) / Math.Max(1e-6, MaxY - MinY)));

    /// <summary>单位方格左边 (x = 0) 的像素位置; 左右留白相等。</summary>
    public double UnitLeft => (Width - Scale) / 2;

    /// <summary>纵向显示范围顶端 (y = MaxY) 的像素位置; 上下留白相等。</summary>
    private double Top => (Height - Scale * (MaxY - MinY)) / 2;

    public double ToPixelX(double x) => UnitLeft + x * Scale;

    public double ToPixelY(double y) => Top + (MaxY - y) * Scale;

    public double ToUnitX(double px) => (px - UnitLeft) / Scale;

    public double ToUnitY(double py) => MaxY - (py - Top) / Scale;
}
