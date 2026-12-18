using Axphi.Core.Timing;

namespace Axphi.Presentation.Timeline;

/// <summary>拖动多个关键帧 (或 note) 时吸附哪一个 (设置 → 编辑器 → 时间线, 本机)。</summary>
public enum GroupDragSnap
{
    /// <summary>只吸附抓着的那个, 其他的等量平移 (默认)。</summary>
    Grabbed,

    /// <summary>谁离吸附点近就吸谁: 整组平移, 让离吸附点最近的那个 (在吸附距离内) 落上去。</summary>
    Nearest,
}

/// <summary>
/// 一组时间位置整体拖动时的落点 (时间线上的关键帧、note、拍号点、图层、工作区、合成结尾、尺子把手, 判定线编辑区里的 note 共用)。
/// <list type="bullet">
/// <item>不吸附: 抓着的那个按 <see cref="Snapper.Place"/> 放置, 其余等量平移。</item>
/// <item>吸附, <see cref="GroupDragSnap.Grabbed"/>: 抓着的那个吸附 (<see cref="Snapper.Snap"/>), 其余等量平移。</item>
/// <item>吸附, <see cref="GroupDragSnap.Nearest"/>: 先按指针平移整组, 每个位置都试吸附, 取离吸附点最近的那个 (一样近时抓着的优先),
/// 整组按它平移; 都不在吸附距离内时同不吸附的抓着的那个 (自由位置)。</item>
/// </list>
/// "等量平移"见 <see cref="TimePlacement.Shift"/>: 存成拍 (B0) 的按拍差平移 (变速前后仍在刻度上), 存成毫秒 (T0) 的按毫秒差,
/// 别的尺子上的仍留在自己的尺子上。图层、工作区整体移动时按两端吸附, 见 <see cref="PlaceEdges"/>。
/// </summary>
public static class GroupTimeDrag
{
    /// <summary>吸附参数 (同 <see cref="Snapper.TrySnap"/>)。<paramref name="IsCandidate"/>: 哪些位置 (毫秒) 参与"谁近吸谁" (例如只看视图里的), null 为全部。</summary>
    public readonly record struct SnapOptions(
        double PxPerMs,
        double ThresholdPx = Snapper.DefaultThresholdPx,
        double? PlayheadMs = null,
        IReadOnlyCollection<TimeRef>? Targets = null,
        Func<double, bool>? IsCandidate = null);

    /// <summary>一个时间被拖到 <paramref name="ms"/> (指针给的、未吸附的毫秒): 吸附时 <see cref="Snapper.Snap"/>, 否则 <see cref="Snapper.Place"/>。</summary>
    public static TimeRef PlaceOne(Snapper snapper, RulerGraph rulers, double ms, bool snap, SnapOptions options) =>
        snap ? snapper.Snap(ms, rulers, options.PxPerMs, options.PlayheadMs, options.ThresholdPx, options.Targets) : snapper.Place(ms, rulers);

    /// <summary>
    /// 一组位置 <paramref name="items"/> 里第 <paramref name="grabbed"/> 个被拖到 <paramref name="grabbedMs"/> (指针给的、未吸附的毫秒) 时,
    /// 每一个的新位置 (与 <paramref name="items"/> 一一对应)。
    /// </summary>
    public static TimeRef[] Place(Snapper snapper, RulerGraph rulers, IReadOnlyList<TimeRef> items, int grabbed, double grabbedMs,
        bool snap, GroupDragSnap mode, SnapOptions options)
    {
        if (!snap || mode == GroupDragSnap.Grabbed || items.Count == 1)
            return ShiftAll(items, grabbed, PlaceOne(snapper, rulers, grabbedMs, snap, options), rulers);

        // 谁近吸谁: 先自由平移整组, 每个都试吸附
        var from = items[grabbed];
        var free = TimePlacement.Free(grabbedMs, rulers);
        int best = -1;
        TimeRef bestTo = default;
        double bestDist = double.PositiveInfinity;
        void Try(int i, double ms)
        {
            if (snapper.TrySnap(ms, rulers, options.PxPerMs, out var to, out double d, options.PlayheadMs, options.ThresholdPx, options.Targets)
                && d < bestDist)
            {
                best = i;
                bestTo = to;
                bestDist = d;
            }
        }
        Try(grabbed, grabbedMs); // 先试抓着的: 一样近时它优先
        for (int i = 0; i < items.Count; i++)
        {
            if (i == grabbed) continue;
            double ms = rulers.ToMs(TimePlacement.Shift(items[i], from, free, rulers));
            if (!double.IsFinite(ms) || options.IsCandidate?.Invoke(ms) == false) continue;
            Try(i, ms);
        }
        return best < 0 ? ShiftAll(items, grabbed, free, rulers) : ShiftAll(items, best, bestTo, rulers);
    }

    /// <summary>
    /// 按两端 (或几个端点) 整体移动 (图层、工作区): 所有东西移动 <paramref name="deltaMs"/> 毫秒。不吸附时第一个端点按 <see cref="Snapper.Place"/> 放置;
    /// 吸附时每个端点都试吸附, 取离吸附点最近的那个 (一样近时前面的); 都不在吸附距离内时同不吸附。
    /// 返回锚点 (按它平移) 原来的和新的位置; 其余按 <see cref="TimePlacement.Shift"/> 等量平移。
    /// </summary>
    public static (TimeRef From, TimeRef To) PlaceEdges(Snapper snapper, RulerGraph rulers, IReadOnlyList<TimeRef> edges, double deltaMs,
        bool snap, SnapOptions options)
    {
        TimeRef from = edges[0], to = snapper.Place(rulers.ToMs(from) + deltaMs, rulers);
        if (!snap) return (from, to);
        double best = double.PositiveInfinity;
        foreach (var edge in edges)
        {
            if (snapper.TrySnap(rulers.ToMs(edge) + deltaMs, rulers, options.PxPerMs, out var t, out double dist, options.PlayheadMs,
                    options.ThresholdPx, options.Targets) && dist < best)
            {
                best = dist;
                from = edge;
                to = t;
            }
        }
        return (from, to);
    }

    /// <summary>第 <paramref name="pivot"/> 个落到 <paramref name="pivotTo"/>, 其余按 <see cref="TimePlacement.Shift"/> 等量平移。</summary>
    public static TimeRef[] ShiftAll(IReadOnlyList<TimeRef> items, int pivot, TimeRef pivotTo, RulerGraph rulers)
    {
        var from = items[pivot];
        var result = new TimeRef[items.Count];
        for (int i = 0; i < items.Count; i++)
            result[i] = i == pivot ? pivotTo : TimePlacement.Shift(items[i], from, pivotTo, rulers);
        return result;
    }
}
