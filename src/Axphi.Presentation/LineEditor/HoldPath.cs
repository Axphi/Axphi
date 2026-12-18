namespace Axphi.Presentation.LineEditor;

/// <summary>
/// 横向位置会变的 Hold 在判定线编辑区里的形状: 每个时刻 t (打击 ~ 结束) 身体画在 X(t), 也就是那一刻判定的位置。
/// 这里只决定在哪些时刻采样 (纯计算): 可见的时间范围里按像素密集采样, 再加上两端和关键帧 (折角、定格的跳变) ——
/// 可见范围外只有这几个点, 画不到, 只为两端的连线方向对。
/// </summary>
public static class HoldPath
{
    /// <summary>可见范围里最多采样这么多段 (再密也看不出来)。</summary>
    public const int MaxSegments = 1024;

    /// <summary>关键帧处在它前面这么近 (毫秒) 再取一个点, 定格缓动的跳变画成 (几乎) 水平的一段。</summary>
    public const double JumpEpsilonMs = 1e-3;

    /// <summary>
    /// 采样时刻 (升序、去重, 都在 [<paramref name="hitMs"/>, <paramref name="endMs"/>] 里): 两端; 区间里的关键帧时刻 <paramref name="breakpoints"/>
    /// (和它前面一点点); 与可见范围 [<paramref name="visibleLo"/>, <paramref name="visibleHi"/>] 的交集里每 <paramref name="stepMs"/> 一个
    /// (最多 <see cref="MaxSegments"/> 段)。
    /// </summary>
    public static List<double> SampleTimes(double hitMs, double endMs, double visibleLo, double visibleHi, double stepMs,
        IEnumerable<double> breakpoints)
    {
        var list = new List<double> { hitMs };
        if (!(endMs > hitMs)) return list;
        list.Add(endMs);
        foreach (double b in breakpoints)
        {
            if (!(b > hitMs && b < endMs)) continue;
            list.Add(b);
            if (b - JumpEpsilonMs > hitMs) list.Add(b - JumpEpsilonMs);
        }
        double lo = Math.Max(hitMs, visibleLo), hi = Math.Min(endMs, visibleHi);
        if (hi > lo && stepMs > 0 && double.IsFinite(stepMs))
        {
            int n = (int)Math.Clamp(Math.Ceiling((hi - lo) / stepMs), 1, MaxSegments);
            for (int i = 0; i <= n; i++) list.Add(lo + (hi - lo) * i / n);
        }
        list.Sort();
        int w = 1;
        for (int i = 1; i < list.Count; i++)
            if (list[i] - list[w - 1] > 1e-9) list[w++] = list[i];
        list.RemoveRange(w, list.Count - w);
        return list;
    }
}
