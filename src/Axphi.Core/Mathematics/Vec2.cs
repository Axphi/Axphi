namespace Axphi.Core.Mathematics;

/// <summary>
/// 双精度二维向量。不用 System.Numerics.Vector2, 因为它是 float, 长时间累积误差较大。
/// </summary>
public readonly record struct Vec2(double X, double Y)
{
    public static readonly Vec2 Zero = new(0, 0);
    public static readonly Vec2 One = new(1, 1);

    public double Length => Math.Sqrt(X * X + Y * Y);

    public static Vec2 operator +(Vec2 a, Vec2 b) => new(a.X + b.X, a.Y + b.Y);
    public static Vec2 operator -(Vec2 a, Vec2 b) => new(a.X - b.X, a.Y - b.Y);
    public static Vec2 operator -(Vec2 a) => new(-a.X, -a.Y);
    public static Vec2 operator *(Vec2 a, double k) => new(a.X * k, a.Y * k);
    public static Vec2 operator *(double k, Vec2 a) => new(a.X * k, a.Y * k);
    public static Vec2 operator /(Vec2 a, double k) => new(a.X / k, a.Y / k);

    public static Vec2 Lerp(Vec2 a, Vec2 b, double t) => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);

    /// <summary>绕原点逆时针旋转 (角度制)。</summary>
    public Vec2 Rotate(double degrees)
    {
        double r = degrees * (Math.PI / 180.0);
        double c = Math.Cos(r), s = Math.Sin(r);
        return new(X * c - Y * s, X * s + Y * c);
    }
}
