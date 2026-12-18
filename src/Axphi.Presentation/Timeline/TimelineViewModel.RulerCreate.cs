using Axphi.Core.Timing;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.Timeline;

/// <summary>
/// 正在创建的尺子在视图里的样子 (绘制用): 两个把手的 x (<see cref="X0"/> 左, <see cref="X1"/> 右), 左把手上的数字 <see cref="Divisions"/>
/// (<see cref="Typing"/>: 正在用数字键输入), 松开后的刻度 (<see cref="Ticks"/>, 不含两端; 太密时为空),
/// 正在拖动的把手 (0 左, 1 右, -1 没有), 新尺子将用的颜色 (<see cref="ColorIndex"/>, 见 <see cref="RulerColors"/>: 把手、刻度都用它)。
/// <see cref="IsFree"/>: 建成自由尺 (没有刻度, 把手上写 <see cref="Label"/> = "自由"; 否则 <see cref="Label"/> 是等分数)。
/// </summary>
public sealed record RulerDraftView(double X0, double X1, int Divisions, bool Typing, IReadOnlyList<double> Ticks, int DraggingHandle, int ColorIndex = 0,
    bool IsFree = false)
{
    /// <summary>左把手上写的字: 等分数, 自由尺是 "自由"。</summary>
    public string Label => IsFree ? RulerNames.FreeLabel : Divisions.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>
/// 时间线: 创建尺子 (状态和规则在 <see cref="RulerService"/>) 的绘制数据、工具条按钮; 在时间尺上拖动把手的手势见 <see cref="Gestures.RulerHandleGesture"/>:
/// 落点同关键帧 (吸附看工具条的"吸附", Shift 反转; 只落在显示尺的刻度上)。点别处不影响创建尺子状态
/// (可以照常移动游标、滚动、缩放, 然后再拖把手)。
/// </summary>
public sealed partial class TimelineViewModel
{
    /// <summary>时间尺上把手左右多少像素内可以抓住。</summary>
    public const double RulerHandleGrabPx = 6;

    /// <summary>正在创建尺子。</summary>
    public bool IsCreatingRuler => RulerService.IsCreating;

    /// <summary>工具条按钮上的字: 平时 "创建尺子", 创建尺子状态里 "确定尺子"。</summary>
    public string CreateRulerButtonText => IsCreatingRuler ? "确定尺子" : "创建尺子";

    /// <summary>Ctrl+R / 工具条按钮: 不在创建尺子状态时开始创建, 在的话确定。</summary>
    [RelayCommand]
    private void CreateOrCommitRuler()
    {
        if (RulerService.IsCreating) RulerService.CommitCreation();
        else RulerService.BeginCreation();
    }

    // ---------------- 绘制 ----------------

    /// <summary>正在创建的尺子 (视图坐标); 不在创建尺子状态时为 null。</summary>
    public RulerDraftView? RulerDraftViewData()
    {
        if (RulerService.Draft is not { } d) return null;
        double a = Rulers.ToMs(d.Start), b = Rulers.ToMs(d.End);
        if (!double.IsFinite(a) || !double.IsFinite(b)) return null;
        double x0 = MsToX(a), x1 = MsToX(b);
        var ticks = new List<double>();
        if (!d.Free && (x1 - x0) / d.Divisions >= 3)
        {
            double sb = Rulers.ToBeat(d.Start), eb = Rulers.ToBeat(d.End);
            for (int k = 1; k < d.Divisions; k++)
            {
                double x = MsToX(Rulers.ToMs(TimeRef.Beat(sb + (eb - sb) * k / d.Divisions)));
                if (x >= -1 && x <= ViewportWidth + 1) ticks.Add(x);
            }
        }
        return new RulerDraftView(x0, x1, d.Divisions, RulerService.DraftTyping, ticks, RulerService.DraggingHandle, RulerService.DraftColorIndex, d.Free);
    }

    /// <summary>时间尺上 <paramref name="x"/> 处的把手 (0 左, 1 右; 都在附近时取近的), 没有时返回 -1。</summary>
    public int HitTestRulerHandle(double x)
    {
        if (RulerDraftViewData() is not { } v) return -1;
        double d0 = Math.Abs(x - v.X0), d1 = Math.Abs(x - v.X1);
        if (Math.Min(d0, d1) > RulerHandleGrabPx) return -1;
        // 重合时: 往右拖的是右把手 (指针在右边), 否则左把手
        return d0 < d1 || d0 == d1 && x < v.X0 ? 0 : 1;
    }
}
