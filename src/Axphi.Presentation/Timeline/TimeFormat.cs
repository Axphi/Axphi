using System.Globalization;

namespace Axphi.Presentation.Timeline;

public static class TimeFormat
{
    /// <summary>毫秒 → "mm:ss.fff" (负数带负号)。</summary>
    public static string Clock(double ms)
    {
        if (!double.IsFinite(ms)) return "--:--.---";
        string sign = ms < 0 ? "-" : "";
        long total = (long)Math.Round(Math.Abs(ms));
        long m = total / 60000, s = total / 1000 % 60, f = total % 1000;
        return $"{sign}{m:00}:{s:00}.{f:000}";
    }

    /// <summary>拍 → "12", "12+1/4", "12+2/3"; 无法用小分母表示时用小数 "12.371"。</summary>
    public static string Beat(double beat)
    {
        if (!double.IsFinite(beat)) return "-";
        double whole = Math.Floor(beat);
        double frac = beat - whole;
        if (frac < 1e-6) return whole.ToString(CultureInfo.InvariantCulture);
        if (1 - frac < 1e-6) return (whole + 1).ToString(CultureInfo.InvariantCulture);
        if (TryRational(frac, 64, out int num, out int den))
            return $"{whole.ToString(CultureInfo.InvariantCulture)}+{num}/{den}";
        return beat.ToString("0.###", CultureInfo.InvariantCulture);
    }

    /// <summary>找分母不超过 <paramref name="maxDen"/> 的分数逼近 (误差 1e-6 内)。</summary>
    public static bool TryRational(double x, int maxDen, out int num, out int den)
    {
        for (den = 1; den <= maxDen; den++)
        {
            double n = Math.Round(x * den);
            if (Math.Abs(n / den - x) < 1e-6)
            {
                num = (int)n;
                return true;
            }
        }
        num = 0;
        return false;
    }

    public static string Number(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
}
