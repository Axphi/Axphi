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

    /// <summary>
    /// 解析拍数: "12", "12.25", "12+1/4", "1/4", "-1/2", "3-1/8" (若干个数或分数相加减)。
    /// </summary>
    public static bool TryParseBeat(string? text, out double beat)
    {
        beat = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Replace(" ", "").Replace("＋", "+").Replace("－", "-");
        int i = 0;
        bool any = false;
        while (i < s.Length)
        {
            int sign = 1;
            if (s[i] is '+' or '-')
            {
                sign = s[i] == '-' ? -1 : 1;
                i++;
            }
            int start = i;
            while (i < s.Length && s[i] is not ('+' or '-')) i++;
            if (!TryTerm(s[start..i], out double v)) return false;
            beat += sign * v;
            any = true;
        }
        return any && double.IsFinite(beat);

        static bool TryTerm(string t, out double v)
        {
            v = 0;
            if (t.Length == 0) return false;
            int slash = t.IndexOf('/');
            if (slash < 0) return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
            if (!double.TryParse(t[..slash], NumberStyles.Float, CultureInfo.InvariantCulture, out double n)
                || !double.TryParse(t[(slash + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out double d)
                || d == 0) return false;
            v = n / d;
            return true;
        }
    }

    /// <summary>解析时长: "90" / "90.5" (秒), "1:30.5" (分:秒), "1:02:03" (时:分:秒)。</summary>
    public static bool TryParseClock(string? text, out double ms)
    {
        ms = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Trim().Replace('：', ':').Split(':');
        if (parts.Length > 3) return false;
        double seconds = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            bool last = i == parts.Length - 1;
            if (!double.TryParse(parts[i], last ? NumberStyles.Float : NumberStyles.Integer, CultureInfo.InvariantCulture, out double v)
                || v < 0 || !double.IsFinite(v)) return false;
            seconds = seconds * 60 + v;
        }
        ms = seconds * 1000;
        return true;
    }
}
