namespace Axphi.Core.Mathematics;

/// <summary>
/// 二维仿射变换 (双精度), 行向量约定, 与 System.Numerics.Matrix3x2 相同:
/// p' = (x·M11 + y·M21 + M31, x·M12 + y·M22 + M32); <c>a * b</c> 表示先做 a 再做 b。
/// </summary>
public readonly record struct Affine2(double M11, double M12, double M21, double M22, double M31, double M32)
{
    public static readonly Affine2 Identity = new(1, 0, 0, 1, 0, 0);

    public static Affine2 Translation(double x, double y) => new(1, 0, 0, 1, x, y);

    public static Affine2 Translation(Vec2 v) => new(1, 0, 0, 1, v.X, v.Y);

    public static Affine2 Scale(double sx, double sy) => new(sx, 0, 0, sy, 0, 0);

    /// <summary>逆时针旋转 (角度制, +Y 向上时)。</summary>
    public static Affine2 Rotation(double degrees)
    {
        double r = degrees * (Math.PI / 180.0);
        double c = Math.Cos(r), s = Math.Sin(r);
        return new(c, s, -s, c, 0, 0);
    }

    /// <summary>绕 <paramref name="pivot"/> 先缩放再旋转。</summary>
    public static Affine2 ScaleRotateAround(Vec2 pivot, Vec2 scale, double degrees)
    {
        var sr = Scale(scale.X, scale.Y) * Rotation(degrees);
        return Translation(-pivot) * sr * Translation(pivot);
    }

    public static Affine2 operator *(Affine2 a, Affine2 b) => new(
        a.M11 * b.M11 + a.M12 * b.M21,
        a.M11 * b.M12 + a.M12 * b.M22,
        a.M21 * b.M11 + a.M22 * b.M21,
        a.M21 * b.M12 + a.M22 * b.M22,
        a.M31 * b.M11 + a.M32 * b.M21 + b.M31,
        a.M31 * b.M12 + a.M32 * b.M22 + b.M32);

    public Vec2 Transform(Vec2 p) => new(p.X * M11 + p.Y * M21 + M31, p.X * M12 + p.Y * M22 + M32);

    public Vec2 TransformVector(Vec2 v) => new(v.X * M11 + v.Y * M21, v.X * M12 + v.Y * M22);

    public double Determinant => M11 * M22 - M12 * M21;

    public bool TryInvert(out Affine2 inverse)
    {
        double det = Determinant;
        if (Math.Abs(det) < 1e-12)
        {
            inverse = Identity;
            return false;
        }
        double id = 1 / det;
        inverse = new(
            M22 * id, -M12 * id,
            -M21 * id, M11 * id,
            (M21 * M32 - M22 * M31) * id,
            (M12 * M31 - M11 * M32) * id);
        return true;
    }
}
