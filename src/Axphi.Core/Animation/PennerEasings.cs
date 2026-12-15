namespace Axphi.Core.Animation;

public enum EasingPreset
{
    SineIn, SineOut, SineInOut,
    QuadIn, QuadOut, QuadInOut,
    CubicIn, CubicOut, CubicInOut,
    QuartIn, QuartOut, QuartInOut,
    QuintIn, QuintOut, QuintInOut,
    ExpoIn, ExpoOut, ExpoInOut,
    CircIn, CircOut, CircInOut,
    BackIn, BackOut, BackInOut,
    ElasticIn, ElasticOut, ElasticInOut,
    BounceIn, BounceOut, BounceInOut,
}

/// <summary>标准 Penner 缓动函数 (参考 easings.net)。</summary>
public static class PennerEasings
{
    private const double C1 = 1.70158, C2 = C1 * 1.525, C3 = C1 + 1;
    private const double C4 = 2 * Math.PI / 3, C5 = 2 * Math.PI / 4.5;

    public static Func<double, double> Get(EasingPreset preset) => preset switch
    {
        EasingPreset.SineIn => t => 1 - Math.Cos(t * Math.PI / 2),
        EasingPreset.SineOut => t => Math.Sin(t * Math.PI / 2),
        EasingPreset.SineInOut => t => -(Math.Cos(Math.PI * t) - 1) / 2,

        EasingPreset.QuadIn => t => t * t,
        EasingPreset.QuadOut => t => 1 - (1 - t) * (1 - t),
        EasingPreset.QuadInOut => t => t < 0.5 ? 2 * t * t : 1 - Math.Pow(-2 * t + 2, 2) / 2,

        EasingPreset.CubicIn => t => t * t * t,
        EasingPreset.CubicOut => t => 1 - Math.Pow(1 - t, 3),
        EasingPreset.CubicInOut => t => t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2,

        EasingPreset.QuartIn => t => Math.Pow(t, 4),
        EasingPreset.QuartOut => t => 1 - Math.Pow(1 - t, 4),
        EasingPreset.QuartInOut => t => t < 0.5 ? 8 * Math.Pow(t, 4) : 1 - Math.Pow(-2 * t + 2, 4) / 2,

        EasingPreset.QuintIn => t => Math.Pow(t, 5),
        EasingPreset.QuintOut => t => 1 - Math.Pow(1 - t, 5),
        EasingPreset.QuintInOut => t => t < 0.5 ? 16 * Math.Pow(t, 5) : 1 - Math.Pow(-2 * t + 2, 5) / 2,

        EasingPreset.ExpoIn => t => t == 0 ? 0 : Math.Pow(2, 10 * t - 10),
        EasingPreset.ExpoOut => t => t == 1 ? 1 : 1 - Math.Pow(2, -10 * t),
        EasingPreset.ExpoInOut => t => t == 0 ? 0 : t == 1 ? 1
            : t < 0.5 ? Math.Pow(2, 20 * t - 10) / 2 : (2 - Math.Pow(2, -20 * t + 10)) / 2,

        EasingPreset.CircIn => t => 1 - Math.Sqrt(1 - t * t),
        EasingPreset.CircOut => t => Math.Sqrt(1 - (t - 1) * (t - 1)),
        EasingPreset.CircInOut => t => t < 0.5
            ? (1 - Math.Sqrt(1 - 4 * t * t)) / 2
            : (Math.Sqrt(1 - Math.Pow(-2 * t + 2, 2)) + 1) / 2,

        EasingPreset.BackIn => t => C3 * t * t * t - C1 * t * t,
        EasingPreset.BackOut => t => 1 + C3 * Math.Pow(t - 1, 3) + C1 * Math.Pow(t - 1, 2),
        EasingPreset.BackInOut => t => t < 0.5
            ? Math.Pow(2 * t, 2) * ((C2 + 1) * 2 * t - C2) / 2
            : (Math.Pow(2 * t - 2, 2) * ((C2 + 1) * (t * 2 - 2) + C2) + 2) / 2,

        EasingPreset.ElasticIn => t => t == 0 ? 0 : t == 1 ? 1
            : -Math.Pow(2, 10 * t - 10) * Math.Sin((t * 10 - 10.75) * C4),
        EasingPreset.ElasticOut => t => t == 0 ? 0 : t == 1 ? 1
            : Math.Pow(2, -10 * t) * Math.Sin((t * 10 - 0.75) * C4) + 1,
        EasingPreset.ElasticInOut => t => t == 0 ? 0 : t == 1 ? 1
            : t < 0.5
                ? -(Math.Pow(2, 20 * t - 10) * Math.Sin((20 * t - 11.125) * C5)) / 2
                : Math.Pow(2, -20 * t + 10) * Math.Sin((20 * t - 11.125) * C5) / 2 + 1,

        EasingPreset.BounceIn => t => 1 - BounceOut(1 - t),
        EasingPreset.BounceOut => BounceOut,
        EasingPreset.BounceInOut => t => t < 0.5 ? (1 - BounceOut(1 - 2 * t)) / 2 : (1 + BounceOut(2 * t - 1)) / 2,

        _ => throw new ArgumentOutOfRangeException(nameof(preset), preset, null),
    };

    private static double BounceOut(double t)
    {
        const double n1 = 7.5625, d1 = 2.75;
        if (t < 1 / d1) return n1 * t * t;
        if (t < 2 / d1) { t -= 1.5 / d1; return n1 * t * t + 0.75; }
        if (t < 2.5 / d1) { t -= 2.25 / d1; return n1 * t * t + 0.9375; }
        t -= 2.625 / d1;
        return n1 * t * t + 0.984375;
    }
}
