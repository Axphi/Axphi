using Axphi.Core.Editing;
using Axphi.Core.Timing;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.Timeline;

/// <summary>正在创建的尺子: 两个把手的位置 (<see cref="Start"/> 在左, <see cref="End"/> 在右) 和等分数 <see cref="Divisions"/>。</summary>
public sealed record RulerDraft(TimeRef Start, TimeRef End, int Divisions);

/// <summary>
/// 正在创建的尺子在视图里的样子 (绘制用): 两个把手的 x (<see cref="X0"/> 左, <see cref="X1"/> 右), 左把手上的数字 <see cref="Divisions"/>
/// (<see cref="Typing"/>: 正在用数字键输入), 松开后的刻度 (<see cref="Ticks"/>, 不含两端; 太密时为空),
/// 正在拖动的把手 (0 左, 1 右, -1 没有), 新尺子将用的颜色 (<see cref="ColorIndex"/>, 见 <see cref="TimelineViewModel.RulerColorIndex"/>: 把手、刻度都用它)。
/// </summary>
public sealed record RulerDraftView(double X0, double X1, int Divisions, bool Typing, IReadOnlyList<double> Ticks, int DraggingHandle, int ColorIndex = 0);

/// <summary>创建尺子状态里的按键。</summary>
public enum RulerDraftKey
{
    Digit,
    Up,
    Down,
    Backspace,
    Enter,
    Escape,
}

/// <summary>
/// 时间线: 创建尺子 (工具条上的 "创建尺子" 按钮, Ctrl+R)。按下后进入"创建尺子"状态, 在游标处给一个默认范围:
/// 游标所在的小节 (被截短的小节就是这个短小节); 游标在派生尺子 (显示尺) 的范围里时是那把尺子的范围;
/// 游标在毫秒尺上 (BPM=0 的冻结里只有毫秒) 时提示"此处不允许创建尺子", 不进入。
/// <para>
/// 两个临时把手 (像两根游标) 夹着这个范围, 可以在时间尺上拖动, 落点同关键帧 (吸附看工具条的"吸附", Shift 反转; 只落在显示尺的刻度上);
/// 左右不能交换 (左把手停在右把手前面的刻度上)。左把手上的数字是等分数 N: 这个状态里数字键输入、↑ / ↓ ±1 (优先于判定线编辑区的 ↑ / ↓)、
/// 退格删掉最后一位。再按 Ctrl+R、按钮 (这时写着 "确定尺子") 或 Enter 确定 (一步撤销); Esc 取消。
/// 点别处不影响这个状态 (可以照常移动游标、滚动、缩放, 然后再拖把手)。
/// </para>
/// 新尺子的两端是把手所在的那把尺子 (显示尺) 上的刻度, 所以它挂在那把尺子下面 (尺子 DAG)。
/// </summary>
public sealed partial class TimelineViewModel
{
    /// <summary>新尺子等分数的范围。</summary>
    public const int MinRulerDivisions = 1, MaxRulerDivisions = 256;

    /// <summary>时间尺上把手左右多少像素内可以抓住。</summary>
    public const double RulerHandleGrabPx = 6;

    private RulerDraft? _rulerDraft;

    /// <summary>正在用数字键输入等分数 (再按数字键接在后面; 否则数字键从头输入)。</summary>
    private bool _draftTyping;

    /// <summary>正在拖动的把手 (0 左, 1 右) 和拖动开始时的位置。</summary>
    private int _draftHandle = -1;
    private TimeRef _draftHandleFrom;

    /// <summary>正在创建尺子。</summary>
    public bool IsCreatingRuler => _rulerDraft is not null;

    /// <summary>正在创建的尺子 (没有时为 null)。</summary>
    public RulerDraft? CurrentRulerDraft => _rulerDraft;

    /// <summary>工具条按钮上的字: 平时 "创建尺子", 创建尺子状态里 "确定尺子"。</summary>
    public string CreateRulerButtonText => IsCreatingRuler ? "确定尺子" : "创建尺子";

    /// <summary>请求视图显示一条简短的提示 (例如"此处不允许创建尺子")。</summary>
    public event EventHandler<string>? RulerNoticeRaised;

    /// <summary>最近一次提示 (测试用)。</summary>
    public string? LastRulerNotice { get; private set; }

    private void RaiseRulerNotice(string message)
    {
        LastRulerNotice = message;
        RulerNoticeRaised?.Invoke(this, message);
    }

    /// <summary>Ctrl+R / 工具条按钮: 不在创建尺子状态时开始创建, 在的话确定。</summary>
    [RelayCommand]
    private void CreateOrCommitRuler()
    {
        if (IsCreatingRuler) CommitRulerCreation();
        else BeginRulerCreation();
    }

    /// <summary>进入创建尺子状态 (默认范围见类的说明)。返回是否进入了。</summary>
    public bool BeginRulerCreation()
    {
        if (IsCreatingRuler) return true;
        if (!ReferenceEquals(Rulers, Chart.Rulers)) return false; // 正在拖动 BPM 关键帧
        double ms = Playhead.Ms;
        var id = DisplayRulers.At(ms);
        TimeRef start, end;
        int n;
        if (id == RulerId.Beat)
        {
            double beat = Rulers.ToLocal(RulerId.Beat, ms);
            if (Snapper.IsFrozen(ms, Rulers) || !double.IsFinite(beat))
            {
                RaiseRulerNotice("此处不允许创建尺子");
                return false;
            }
            var bar = Meters.BarAt(beat);
            start = TimeRef.Beat(Snapper.Normalize(bar.Start));
            end = TimeRef.Beat(Snapper.Normalize(bar.End));
            // 默认每拍 3 等分 (三连音): 4/4 一小节 12 等分; 被截短的小节按它的拍数
            n = Math.Max(2, (int)Math.Round((bar.IsTruncated ? bar.Pulses : bar.Signature.Numerator) * 3));
        }
        else if (Rulers.Find(id) is { } r)
        {
            start = new TimeRef(r.Id, 0);
            end = new TimeRef(r.Id, r.Segments);
            if (Rulers.ToMs(end) < Rulers.ToMs(start)) (start, end) = (end, start);
            // 默认把那把尺子的每一格再分成两份
            n = r.Segments * 2;
        }
        else return false;
        if (!(Rulers.ToMs(end) - Rulers.ToMs(start) > 1e-6))
        {
            RaiseRulerNotice("此处不允许创建尺子");
            return false;
        }
        _rulerDraft = new RulerDraft(start, end, Math.Clamp(n, MinRulerDivisions, MaxRulerDivisions));
        _draftTyping = false;
        RaiseRulerDraftChanged();
        return true;
    }

    /// <summary>确定: 按两个把手和等分数加一把尺子 (一步撤销), 退出创建尺子状态。返回是否加了。</summary>
    public bool CommitRulerCreation()
    {
        if (_rulerDraft is not { } d) return false;
        if (_draftHandle >= 0) CancelInteraction();
        var ruler = new Ruler
        {
            Id = Chart.Rulers.NextFreeId(),
            Domain = RulerDomain.Beat,
            Start = d.Start,
            End = d.End,
            DivisionsPerBeat = d.Divisions,
            Beats = 1,
        };
        ruler = ruler with { Name = RulerNameFor(ruler) };
        if (Chart.Rulers.Validate(ruler) is { } error)
        {
            RaiseRulerNotice(error);
            return false;
        }
        double a = Rulers.ToMs(d.Start), b = Rulers.ToMs(d.End);
        if (Chart.Rulers.Rulers.Any(r => !r.IsRoot && r.Segments == d.Divisions
                                         && Math.Abs(Rulers.ToMs(r.Start) - a) < 1e-6 && Math.Abs(Rulers.ToMs(r.End) - b) < 1e-6))
        {
            RaiseRulerNotice("这里已经有一把同样的尺子");
            return false;
        }
        // 新尺子用的标识以前可能被指定为显示尺 (那把尺子已删除): 不继承
        if (IsDisplayRulerChosen(ruler.Id)) SetDisplayRulerChosen(ruler.Id, false);
        _rulerDraft = null;
        Session.Execute(new AddRulersCommand(Chart.Rulers, [ruler], "创建尺子"));
        RaiseRulerDraftChanged();
        return true;
    }

    /// <summary>取消创建尺子 (Esc)。</summary>
    public void CancelRulerCreation()
    {
        if (_rulerDraft is null) return;
        if (_draftHandle >= 0) CancelInteraction();
        _rulerDraft = null;
        RaiseRulerDraftChanged();
    }

    /// <summary>撤销等改了尺子之后: 把手所在的尺子不在了就取消。</summary>
    private void ValidateRulerDraft()
    {
        if (_rulerDraft is { } d && (!Chart.Rulers.Contains(d.Start.Ruler) || !Chart.Rulers.Contains(d.End.Ruler))) CancelRulerCreation();
    }

    private void RaiseRulerDraftChanged()
    {
        OnPropertyChanged(nameof(IsCreatingRuler));
        OnPropertyChanged(nameof(CreateRulerButtonText));
        Invalidate();
    }

    // ---------------- 等分数 ----------------

    /// <summary>
    /// 创建尺子状态里的按键: 数字键 (<paramref name="digit"/>) 输入等分数 (接着上一次输入的; 超过上限时从这一位重新开始),
    /// ↑ / ↓ ±1, 退格删掉最后一位, Enter 确定, Esc 取消。不在这个状态时返回 false (按键交给别人)。
    /// </summary>
    public bool RulerDraftKeyDown(RulerDraftKey key, int digit = 0)
    {
        if (_rulerDraft is not { } d) return false;
        switch (key)
        {
            case RulerDraftKey.Digit:
            {
                if (digit is < 0 or > 9) return false;
                int n = _draftTyping ? d.Divisions * 10 + digit : digit;
                if (n > MaxRulerDivisions) n = digit;
                if (n < MinRulerDivisions) return true; // 开头的 0 不算
                SetDraftDivisions(n);
                _draftTyping = true;
                return true;
            }
            case RulerDraftKey.Up:
            case RulerDraftKey.Down:
                SetDraftDivisions(Math.Clamp(d.Divisions + (key == RulerDraftKey.Up ? 1 : -1), MinRulerDivisions, MaxRulerDivisions));
                _draftTyping = false;
                return true;
            case RulerDraftKey.Backspace:
                SetDraftDivisions(Math.Max(MinRulerDivisions, d.Divisions / 10));
                _draftTyping = true;
                return true;
            case RulerDraftKey.Enter:
                CommitRulerCreation();
                return true;
            case RulerDraftKey.Escape:
                CancelRulerCreation();
                return true;
        }
        return false;
    }

    private void SetDraftDivisions(int n)
    {
        if (_rulerDraft is not { } d) return;
        _rulerDraft = d with { Divisions = n };
        Invalidate();
    }

    // ---------------- 绘制 ----------------

    /// <summary>正在创建的尺子 (视图坐标); 不在创建尺子状态时为 null。</summary>
    public RulerDraftView? RulerDraftViewData()
    {
        if (_rulerDraft is not { } d) return null;
        double a = Rulers.ToMs(d.Start), b = Rulers.ToMs(d.End);
        if (!double.IsFinite(a) || !double.IsFinite(b)) return null;
        double x0 = MsToX(a), x1 = MsToX(b);
        var ticks = new List<double>();
        if ((x1 - x0) / d.Divisions >= 3)
        {
            double sb = Rulers.ToBeat(d.Start), eb = Rulers.ToBeat(d.End);
            for (int k = 1; k < d.Divisions; k++)
            {
                double x = MsToX(Rulers.ToMs(TimeRef.Beat(sb + (eb - sb) * k / d.Divisions)));
                if (x >= -1 && x <= ViewportWidth + 1) ticks.Add(x);
            }
        }
        return new RulerDraftView(x0, x1, d.Divisions, _draftTyping, ticks, _draftHandle, RulerColorIndex(Chart.Rulers.NextFreeId()));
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

    // ---------------- 拖动把手 ----------------

    /// <summary>开始拖动把手 (时间尺上按下时, 由 <see cref="RulerPointerPressed"/> 调用)。</summary>
    private void BeginRulerHandleDrag(int handle)
    {
        if (_rulerDraft is not { } d) return;
        _draftHandle = handle;
        _draftHandleFrom = handle == 0 ? d.Start : d.End;
        _draftTyping = false;
        _drag = DragKind.RulerHandle;
        // 吸附目标同关键帧, 只取落在刻度上的 (尺子的端点要在刻度上)
        _snapTargets = CollectSnapTargets().Where(IsOnRulerTick).ToList();
        Invalidate();
    }

    /// <summary>时间引用落在某把尺子的刻度上 (母尺: 最小单位上; 毫秒尺不算)。</summary>
    private static bool IsOnRulerTick(TimeRef t) =>
        t.Ruler == RulerId.Beat ? Math.Abs(t.Local * MeterMap.UnitsPerBeat - Math.Round(t.Local * MeterMap.UnitsPerBeat)) < 1e-9
        : t.Ruler != RulerId.Time && t.IsOnTick;

    /// <summary>
    /// 把手拖到 <paramref name="x"/>: 落点同关键帧 (吸附时吸到显示尺的刻度、关键帧等, 否则落到显示尺最近的刻度上);
    /// 落到毫秒尺上 (冻结里) 时不动; 越过另一个把手时停在它前面 (后面) 的刻度上。
    /// </summary>
    private void DragRulerHandleTo(double x, bool snap)
    {
        if (_rulerDraft is not { } d || _draftHandle < 0) return;
        bool left = _draftHandle == 0;
        double ms = Rulers.ToMs(_draftHandleFrom) + XToMs(x) - _pressTimeMs;
        var to = snap ? Snapper.Snap(ms, Rulers, PxPerMs, Playhead.Ms, targets: _snapTargets) : Snapper.Place(ms, Rulers);
        double other = Rulers.ToMs(left ? d.End : d.Start);
        bool Valid(TimeRef t) => t.Ruler != RulerId.Time && double.IsFinite(Rulers.ToMs(t))
                                 && (left ? Rulers.ToMs(t) < other - 1e-6 : Rulers.ToMs(t) > other + 1e-6);
        if (!Valid(to)) to = Snapper.Place(left ? other - 1e-3 : other + 1e-3, Rulers, left ? -1 : +1);
        if (!Valid(to) || to == (left ? d.Start : d.End)) return;
        _rulerDraft = left ? d with { Start = to } : d with { End = to };
        Invalidate();
    }

    /// <summary>拖动把手结束 (松开)。</summary>
    private void EndRulerHandleDrag()
    {
        _draftHandle = -1;
        Invalidate();
    }

    /// <summary>取消拖动把手 (Esc、失去指针捕获): 把手回到拖动前的位置。</summary>
    private void RestoreRulerHandle()
    {
        if (_rulerDraft is { } d && _draftHandle >= 0)
            _rulerDraft = _draftHandle == 0 ? d with { Start = _draftHandleFrom } : d with { End = _draftHandleFrom };
        _draftHandle = -1;
    }
}
