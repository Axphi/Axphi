namespace Axphi.Core.IO.Official;

/// <summary>
/// 把任意采样曲线 (例如编辑时换算出来的局部坐标) 拟合成带缓动的关键帧, 复用导入官谱的 <see cref="EventCurveFitter"/>:
/// 相邻两个采样之间当作一个线性事件, 和官谱"按 1 T 烘焙的折线"是同一种输入。
/// <para>时间单位由调用方决定 (推荐 T = 1/32 拍, 采样间隔约 1 个单位, 与官谱一致), <paramref name="sampleStep"/> 是名义采样间隔。</para>
/// </summary>
internal static class SampledCurveFitter
{
    /// <summary>
    /// 拟合一条采样曲线。<paramref name="times"/> 非递减; 相邻两个采样时间相同表示跳变 (前一个是左极限, 后一个是右极限),
    /// 拟合结果在那里断开 (同一时刻两个关键帧, 或常值缓动)。<paramref name="ys"/> 为 null 时是标量曲线。
    /// 返回的关键帧缓动作用于到下一个关键帧的那一段 (向后); 首尾不变的部分会被裁掉 (同导入)。
    /// </summary>
    /// <param name="toleranceX">X 分量的容差 (与采样值同单位)。</param>
    /// <param name="toleranceY">Y 分量的容差; 标量曲线传任意正数。</param>
    public static List<FitKey> Fit(IReadOnlyList<double> times, IReadOnlyList<double> xs, IReadOnlyList<double>? ys,
        double toleranceX, double toleranceY, double sampleStep = 1, bool allowBezier = true)
    {
        int n = times.Count;
        if (xs.Count != n || ys is not null && ys.Count != n) throw new ArgumentException("采样数组长度不一致。");
        if (n == 0) return [];
        if (n == 1) return [new FitKey(times[0], xs[0], ys?[0] ?? 0, Animation.Easing.Linear, FitSegmentKind.None)];

        var pieces = new List<LinearPiece>(n - 1);
        for (int i = 0; i + 1 < n; i++)
        {
            if (times[i + 1] < times[i] || !double.IsFinite(times[i + 1])) throw new ArgumentException("采样时间必须非递减。", nameof(times));
            if (times[i + 1] == times[i]) continue; // 跳变: 前后两段在这里不相连
            pieces.Add(new LinearPiece(times[i], times[i + 1], xs[i], xs[i + 1], ys?[i] ?? 0, ys?[i + 1] ?? 0));
        }
        var fitter = new EventCurveFitter(toleranceX, toleranceY)
        {
            AllowBezier = allowBezier,
            SampleStep = sampleStep,
        };
        return fitter.Fit(pieces);
    }
}
