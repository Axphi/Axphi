using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Axphi.Presentation.Timeline;

/// <summary>曲线用的值与属性栏一致，已换成显示单位。</summary>
public readonly record struct CurvePoint(double Ms, double X, double? Y, IKeyframe? Key = null);

public sealed record PropertyCurve(PropertyRow Row, ValueDisplay Display, double Start, double End, double OriginMs, double Scale,
    CurvePoint[] Points, double Min, double Max);

public sealed partial class TimelineViewModel
{
    [ObservableProperty] private bool _showCurves;
    private readonly Dictionary<IAnimatedProperty, PropertyCurve> _curves = [];

    partial void OnShowCurvesChanged(bool value)
    {
        _curves.Clear();
        Invalidate();
    }

    public CurvePoint CurveValue(PropertyRow row, double ms) => CurveValue(row, ms, DisplayOf(row));

    private CurvePoint CurveValue(PropertyRow row, double ms, ValueDisplay display)
    {
        object value = PropertyRules.Effective(row.Property, Chart.IsIllegalMode, row.Property.EvaluateBoxed(ms, Rulers));
        return value is Vec2 v
            ? new(ms, display.ToDisplay(v.X), display.ToDisplay(v.Y, 1))
            : new(ms, display.ToDisplay(Convert.ToDouble(value)), null);
    }

    /// <summary>只采样可见区。游标移动、悬停不重新计算曲线，关键帧和跳变两侧另取准确值。</summary>
    public PropertyCurve? VisibleCurve() => VisibleCurves().LastOrDefault();

    public IReadOnlyList<PropertyCurve> VisibleCurves()
    {
        if (ViewportWidth <= 0) return [];
        var selected = Selection.Properties;
        if (selected.Count == 0) selected = Selection.Keyframes.Select(k => k.Property).ToHashSet();
        var curves = new List<PropertyCurve>();
        foreach (var row in Rows.OfType<PropertyRow>())
            if (selected.Contains(row.Property) && Sample(row) is { } curve) curves.Add(curve);
        if (_curves.Count > curves.Count)
            foreach (var key in _curves.Keys.Where(k => !curves.Any(c => c.Row.Property == k)).ToArray())
                _curves.Remove(key);
        return curves;
    }

    private PropertyCurve? Sample(PropertyRow row)
    {
        var property = row.Property;
        double start = Math.Max(0, ScrollMs), end = Math.Min(Grid.DurationMs, XToMs(ViewportWidth));
        if (end <= start) return null;
        var display = DisplayOf(row);
        if (_curves.TryGetValue(property, out var cached) && cached.Row == row && cached.Start == start && cached.End == end
            && cached.Display == display && cached.OriginMs == ScrollMs && cached.Scale == PxPerMs) return cached;

        var (keys, times) = property.ResolveSorted(Rulers);
        var samples = new List<CurvePoint>();
        int i = 0;
        while (i < times.Count && times[i] < start) i++;
        int count = (int)Math.Ceiling((end - start) * PxPerMs);
        for (int j = 0; j <= count; j++)
        {
            double ms = j == count ? end : start + j / PxPerMs;
            while (i < times.Count && times[i] <= ms)
            {
                double at = times[i];
                if (at > start && (samples.Count == 0 || samples[^1].Ms < at))
                    samples.Add(CurveValue(row, Math.BitDecrement(at), display));
                samples.Add(CurveValue(row, at, display) with { Key = keys[i++] });
            }
            if (samples.Count == 0 || samples[^1].Ms < ms) samples.Add(CurveValue(row, ms, display));
        }
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        foreach (var p in samples)
        {
            Include(p.X);
            if (p.Y is { } y) Include(y);
        }
        if (min > max) return null;
        if (min == max) { min -= 1; max += 1; }
        return _curves[property] = new(row, display, start, end, ScrollMs, PxPerMs, samples.ToArray(), min, max);

        void Include(double v)
        {
            if (!double.IsFinite(v)) return;
            min = Math.Min(min, v);
            max = Math.Max(max, v);
        }
    }

    public void SelectCurveKey(PropertyCurve curve, CurvePoint point)
    {
        if (point.Key is null) return;
        if (Playback.IsPlaying) Playback.Pause();
        Selection.SelectKeyframes([new KeyframeRef(curve.Row.Property, point.Key)]);
        Playhead.Ms = point.Ms;
    }
}
