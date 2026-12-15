namespace Axphi.Core.IO.Official;

/// <summary>
/// 把逐刻采样的曲线压成尽量少的线性段 (官谱事件都是线性的)。
/// <para>每段的两端取采样值本身 (相邻段首尾相接, 不会累积误差), 段内每个采样点到弦的偏差不超过容差。
/// 用"可行斜率区间"一次扫描: 从段首出发, 每个采样点把允许的斜率收窄到一个区间, 区间为空时在最后一个"弦仍可行"的点断开。</para>
/// <para>时间相同的相邻采样表示跳变 (左极限, 右值): 段在这里强制断开, 下一段从右值开始。</para>
/// </summary>
internal static class LinearEventFitter
{
    /// <summary>一段: 采样下标 [From, To]。</summary>
    public readonly record struct Segment(int From, int To);

    /// <param name="t">采样时间, 非递减。</param>
    /// <param name="channels">各通道的采样值 (同一组断点, 例如位移的 x 与 y)。</param>
    /// <param name="tolerances">各通道的容差。</param>
    public static List<Segment> Fit(IReadOnlyList<double> t, IReadOnlyList<IReadOnlyList<double>> channels, IReadOnlyList<double> tolerances)
    {
        int n = t.Count;
        int c = channels.Count;
        var result = new List<Segment>();
        if (n == 0) return result;
        if (n == 1)
        {
            result.Add(new Segment(0, 0));
            return result;
        }

        var lo = new double[c];
        var hi = new double[c];
        int i0 = 0;
        while (i0 < n - 1)
        {
            if (t[i0 + 1] <= t[i0])
            {
                // 跳变: 段在 i0 结束, 下一段从 i0+1 开始
                i0++;
                continue;
            }
            Array.Fill(lo, double.NegativeInfinity);
            Array.Fill(hi, double.PositiveInfinity);
            int good = i0 + 1;
            for (int j = i0 + 1; j < n; j++)
            {
                if (t[j] <= t[j - 1]) break;
                double dt = t[j] - t[i0];
                bool chordOk = true;
                bool empty = false;
                for (int k = 0; k < c; k++)
                {
                    double v0 = channels[k][i0], vj = channels[k][j];
                    double slope = (vj - v0) / dt;
                    double eps = 1e-12 * (1 + Math.Abs(slope));
                    if (slope < lo[k] - eps || slope > hi[k] + eps) chordOk = false;
                    lo[k] = Math.Max(lo[k], (vj - tolerances[k] - v0) / dt);
                    hi[k] = Math.Min(hi[k], (vj + tolerances[k] - v0) / dt);
                    if (lo[k] > hi[k]) empty = true;
                }
                if (chordOk) good = j;
                if (empty) break;
            }
            result.Add(new Segment(i0, good));
            i0 = good;
        }
        return result;
    }

    /// <summary>单通道。</summary>
    public static List<Segment> Fit(IReadOnlyList<double> t, IReadOnlyList<double> values, double tolerance) =>
        Fit(t, [values], [tolerance]);
}
