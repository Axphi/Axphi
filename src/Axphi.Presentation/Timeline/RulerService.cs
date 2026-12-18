using Axphi.Core.Editing;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Editing;

namespace Axphi.Presentation.Timeline;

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
/// 尺子服务 (单例): 编辑尺子的地方都走这里 —— "变成 N 连音"、删除、改等分数、改范围, 创建尺子 (工具条上的 "创建尺子" 按钮, Ctrl+R),
/// 尺子道的排法 (按尺子图的版本缓存), 尺子的名字和说明。修改都是一步撤销; 纯计算在 Core (<see cref="RulerEdits"/>、
/// <see cref="RulerNames"/>、<see cref="RulerLaneLayout"/>)。时间换算和拍号用 <see cref="TimeGrid"/> 的 (拖动 BPM 关键帧时是冻结的快照)。
/// 选中的尺子在 <see cref="SelectionService.Ruler"/>。时间线只管画和指针手势。
/// <para>
/// 创建尺子: 进入"创建尺子"状态时在游标处给一个默认范围 (见 <see cref="RulerEdits.DefaultDraft"/>): 游标所在的小节 (被截短的小节就是这个短小节);
/// 游标在派生尺子 (显示尺) 的范围里时是那把尺子的范围; 游标在毫秒尺上 (BPM=0 的冻结里只有毫秒) 时提示"此处不允许创建尺子", 不进入。
/// 两个临时把手 (像两根游标) 夹着这个范围, 可以在时间尺上拖动 (时间线的手势, 落点同关键帧; 左右不能交换, 左把手停在右把手前面的刻度上)。
/// 左把手上的数字是等分数 N: 这个状态里数字键输入、↑ / ↓ ±1、退格删掉最后一位 (<see cref="DraftKeyDown"/>)。
/// 再按 Ctrl+R、按钮或 Enter 确定 (一步撤销); Esc 取消。新尺子的两端是把手所在的那把尺子 (显示尺) 上的刻度, 所以它挂在那把尺子下面。
/// 撤销等改了尺子、把手所在的尺子不在了时取消; 换了文档时取消。
/// </para>
/// </summary>
public sealed class RulerService
{
    private readonly DocumentSession _session;
    private readonly TimeGrid _grid;
    private readonly SelectionService _selection;
    private readonly Playhead _playhead;
    private RulerLaneLayout? _layout;

    private RulerDraft? _draft;

    /// <summary>正在拖动的把手 (0 左, 1 右; -1 没有) 和拖动开始时的位置。</summary>
    private int _handle = -1;
    private TimeRef _handleFrom;

    public RulerService(DocumentSession session, TimeGrid grid, SelectionService selection, Playhead playhead)
    {
        _session = session;
        _grid = grid;
        _selection = selection;
        _playhead = playhead;
        session.ChartChanged += (_, _) => ValidateDraft();
        session.DocumentReplaced += (_, _) => CancelCreation();
    }

    private Chart Chart => _session.Chart;
    private RulerGraph Rulers => _grid.Rulers;
    private MeterMap Meters => _grid.Meters;

    /// <summary>请求界面显示一条简短的提示 (例如"此处不允许创建尺子")。</summary>
    public event EventHandler<string>? NoticeRaised;

    /// <summary>最近一次提示 (测试用)。</summary>
    public string? LastNotice { get; private set; }

    private void RaiseNotice(string message)
    {
        LastNotice = message;
        NoticeRaised?.Invoke(this, message);
    }

    // ================= 尺子道的排法 =================

    /// <summary>尺子道的排法 (所有派生尺子和各自所在的排), 尺子图变了才重排。</summary>
    public RulerLaneLayout Layout
    {
        get
        {
            if (_layout is { } c && c.IsCurrentFor(Rulers)) return c;
            return _layout = RulerLaneLayout.Of(Rulers);
        }
    }

    // ================= 名字 =================

    /// <summary>尺子的描述, 例如 "第 41–44 小节, 三连音 (每拍 3 等分), 共 48 格"。</summary>
    public string Describe(Ruler r) => RulerNames.Describe(Rulers, Meters, r);

    /// <summary>尺子的范围 (见 <see cref="RulerNames.Range"/>)。</summary>
    public string RangeName(Ruler r) => RulerNames.Range(Rulers, Meters, r);

    /// <summary>第 <paramref name="sb"/> 拍到第 <paramref name="eb"/> 拍 (见 <see cref="RulerNames.BeatRange"/>)。</summary>
    public string BeatRangeName(double sb, double eb) => RulerNames.BeatRange(Meters, sb, eb);

    /// <summary>等分方式 (见 <see cref="RulerNames.Division"/>)。</summary>
    public string DivisionName(Ruler r) => RulerNames.Division(Rulers, Meters, r);

    // ================= N 连音 =================

    /// <summary>
    /// 把第 [<paramref name="firstBar"/>, <paramref name="endBar"/>) 小节变成 N 连音 (见 <see cref="RulerEdits.BuildTuplets"/>)。
    /// 生成的尺子参与吸附 (吸附时就能落在连音上)。可撤销; 返回是否生成了尺子。
    /// </summary>
    public bool MakeTuplet(long firstBar, long endBar, TupletMode mode, int n)
    {
        var rulers = RulerEdits.BuildTuplets(Rulers, Meters, firstBar, endBar, mode, n);
        if (rulers.Count == 0) return false;
        _session.Execute(new AddRulersCommand(Rulers, rulers, $"变成{RulerNames.Tuplet(mode, n)}"));
        return true;
    }

    /// <summary>"变成 N 连音" 一共多少格。</summary>
    public long TupletSegments(long firstBar, long endBar, TupletMode mode, int n) =>
        RulerEdits.TupletSegments(Meters, firstBar, endBar, mode, n);

    /// <summary>包含第 <paramref name="beat"/> 拍的派生尺子 (拍域)。</summary>
    public IEnumerable<Ruler> DerivedRulersAt(double beat) => RulerEdits.DerivedAt(Rulers, beat);

    // ================= 删除、修改 =================

    /// <summary>尺子不能删除的原因 (仍被使用), 能删除返回 null。</summary>
    public string? RemovalBlocker(Ruler ruler) => Chart.RulerInUse(ruler.Id);

    /// <summary>删除一把没有被使用的派生尺子 (一步撤销)。返回是否删除了。</summary>
    public bool Remove(Ruler ruler)
    {
        if (ruler.IsRoot || !Rulers.Contains(ruler.Id) || RemovalBlocker(ruler) is not null) return false;
        _session.Execute(new RemoveRulerCommand(Chart.Rulers, ruler, "删除连音尺", _session.Metadata));
        return true;
    }

    /// <summary>选中的尺子改了会跟着变的尺子: 直接或间接挂在它上面的 (选中母尺时是所有挂在母尺上的)。</summary>
    public IReadOnlySet<RulerId> AffectedBySelection() =>
        _selection.Ruler is { } sel ? Rulers.GetDependents(sel).ToHashSet() : new HashSet<RulerId>();

    /// <summary>删除选中的尺子 (快捷键 Delete / X): 母尺不能删; 仍被使用的提示原因。返回是否删除了。</summary>
    public bool DeleteSelected()
    {
        if (_selection.Ruler is not { } id || Rulers.Find(id) is not { } r) return false;
        if (r.IsRoot)
        {
            RaiseNotice("母尺不能删除");
            return false;
        }
        if (RemovalBlocker(r) is { } blocker)
        {
            RaiseNotice($"不能删除这把尺子: {blocker}");
            return false;
        }
        bool removed = Remove(r);
        _selection.SelectRuler(null);
        return removed;
    }

    /// <summary>把尺子改成每份 <paramref name="divisions"/> 等分 (见 <see cref="RulerEdits.WithDivisions"/>)。一步撤销; 返回是否改了。</summary>
    public bool SetDivision(Ruler ruler, int divisions)
    {
        if (Rulers.Find(ruler.Id) is not { } current || RulerEdits.WithDivisions(Rulers, Meters, current, divisions) is not { } changed) return false;
        _session.Execute(new EditRulerCommand(Chart, changed, $"连音尺改为{DivisionName(changed)}", _session.Metadata));
        return true;
    }

    /// <summary>把尺子的起点 (<paramref name="start"/>) 或终点拖到第 <paramref name="beat"/> 拍附近后的新定义 (见 <see cref="RulerEdits.Resized"/>)。</summary>
    public Ruler? Resized(Ruler ruler, bool start, double beat) => RulerEdits.Resized(Rulers, Meters, ruler, start, beat);

    /// <summary>拖两端改范围松开: 范围变了 (尺子还在) 就一步撤销地改成 <paramref name="changed"/>。返回是否改了。</summary>
    public bool CommitResize(Ruler original, Ruler changed)
    {
        if (changed.Equals(original) || !Rulers.Contains(original.Id)) return false;
        _session.Execute(new EditRulerCommand(Chart, changed, "修改连音尺范围", _session.Metadata));
        return true;
    }

    // ================= 创建尺子 =================

    /// <summary>正在创建的尺子 (没有时为 null)。</summary>
    public RulerDraft? Draft => _draft;

    /// <summary>正在创建尺子。</summary>
    public bool IsCreating => _draft is not null;

    /// <summary>正在用数字键输入等分数 (再按数字键接在后面; 否则数字键从头输入)。</summary>
    public bool DraftTyping { get; private set; }

    /// <summary>正在拖动的把手 (0 左, 1 右, -1 没有)。</summary>
    public int DraggingHandle => _handle;

    /// <summary>正在拖动的把手在拖动开始时的位置。</summary>
    public TimeRef HandleFrom => _handleFrom;

    /// <summary>新尺子将用的颜色 (把手、刻度都用它, 和建好后的尺子同色)。</summary>
    public int DraftColorIndex => RulerColors.IndexOf(Chart.Rulers.NextFreeId());

    /// <summary>进入 / 退出创建尺子状态。</summary>
    public event EventHandler? CreatingChanged;

    /// <summary>创建中的尺子变了 (等分数、把手), 要重画。</summary>
    public event EventHandler? DraftChanged;

    /// <summary>拖动把手的时候确定 / 取消了创建: 拖动手势要跟着结束 (时间线取消当前交互)。</summary>
    public event EventHandler? HandleDragInterrupted;

    /// <summary>进入创建尺子状态 (默认范围见类的说明)。返回是否进入了。</summary>
    public bool BeginCreation()
    {
        if (IsCreating) return true;
        if (!ReferenceEquals(Rulers, Chart.Rulers)) return false; // 正在拖动 BPM 关键帧
        var (draft, problem) = RulerEdits.DefaultDraft(Rulers, Meters, _grid.DisplayRulers.At(_playhead.Ms), _playhead.Ms);
        if (draft is null)
        {
            if (problem is not null) RaiseNotice(problem);
            return false;
        }
        _draft = draft;
        DraftTyping = false;
        CreatingChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>确定: 按两个把手和等分数加一把尺子 (一步撤销), 退出创建尺子状态。返回是否加了。</summary>
    public bool CommitCreation()
    {
        if (_draft is not { } d) return false;
        InterruptHandleDrag();
        var (ruler, problem) = RulerEdits.Create(Chart.Rulers, Rulers, Meters, d);
        if (ruler is null)
        {
            RaiseNotice(problem!);
            return false;
        }
        _draft = null;
        _session.Execute(new AddRulersCommand(Chart.Rulers, [ruler], "创建尺子"));
        CreatingChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>取消创建尺子 (Esc)。</summary>
    public void CancelCreation()
    {
        if (_draft is null) return;
        InterruptHandleDrag();
        _draft = null;
        CreatingChanged?.Invoke(this, EventArgs.Empty);
    }

    private void InterruptHandleDrag()
    {
        if (_handle < 0) return;
        HandleDragInterrupted?.Invoke(this, EventArgs.Empty);
        _handle = -1;
    }

    /// <summary>撤销等改了尺子之后: 把手所在的尺子不在了就取消。</summary>
    private void ValidateDraft()
    {
        if (_draft is { } d && (!Chart.Rulers.Contains(d.Start.Ruler) || !Chart.Rulers.Contains(d.End.Ruler))) CancelCreation();
    }

    /// <summary>
    /// 创建尺子状态里的按键: 数字键 (<paramref name="digit"/>) 输入等分数 (接着上一次输入的; 超过上限时从这一位重新开始),
    /// ↑ / ↓ ±1, 退格删掉最后一位, Enter 确定, Esc 取消。不在这个状态时返回 false (按键交给别人)。
    /// </summary>
    public bool DraftKeyDown(RulerDraftKey key, int digit = 0)
    {
        if (_draft is not { } d) return false;
        switch (key)
        {
            case RulerDraftKey.Digit:
            {
                if (digit is < 0 or > 9) return false;
                int n = DraftTyping ? d.Divisions * 10 + digit : digit;
                if (n > RulerEdits.MaxDivisions) n = digit;
                if (n < RulerEdits.MinDivisions) return true; // 开头的 0 不算
                SetDraftDivisions(n);
                DraftTyping = true;
                return true;
            }
            case RulerDraftKey.Up:
            case RulerDraftKey.Down:
                SetDraftDivisions(Math.Clamp(d.Divisions + (key == RulerDraftKey.Up ? 1 : -1), RulerEdits.MinDivisions, RulerEdits.MaxDivisions));
                DraftTyping = false;
                return true;
            case RulerDraftKey.Backspace:
                SetDraftDivisions(Math.Max(RulerEdits.MinDivisions, d.Divisions / 10));
                DraftTyping = true;
                return true;
            case RulerDraftKey.Enter:
                CommitCreation();
                return true;
            case RulerDraftKey.Escape:
                CancelCreation();
                return true;
        }
        return false;
    }

    private void SetDraftDivisions(int n)
    {
        if (_draft is not { } d) return;
        _draft = d with { Divisions = n };
        DraftChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---------------- 把手 (时间线的拖动手势调用) ----------------

    /// <summary>开始拖动把手 (0 左, 1 右)。返回是否开始了 (不在创建尺子状态时不开始)。</summary>
    public bool BeginHandleDrag(int handle)
    {
        if (_draft is not { } d) return false;
        _handle = handle;
        _handleFrom = handle == 0 ? d.Start : d.End;
        DraftTyping = false;
        DraftChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>
    /// 正在拖动的把手落到 <paramref name="to"/> (调用方按关键帧的规则放好的位置): 落到毫秒尺上 (冻结里) 时不动;
    /// 越过另一个把手时停在它前面 (后面) 的刻度上。
    /// </summary>
    public void DragHandleTo(TimeRef to)
    {
        if (_draft is not { } d || _handle < 0) return;
        bool left = _handle == 0;
        double other = Rulers.ToMs(left ? d.End : d.Start);
        bool Valid(TimeRef t) => t.Ruler != RulerId.Time && double.IsFinite(Rulers.ToMs(t))
                                 && (left ? Rulers.ToMs(t) < other - 1e-6 : Rulers.ToMs(t) > other + 1e-6);
        if (!Valid(to)) to = _grid.Snapper.Place(left ? other - 1e-3 : other + 1e-3, Rulers, left ? -1 : +1);
        if (!Valid(to) || to == (left ? d.Start : d.End)) return;
        _draft = left ? d with { Start = to } : d with { End = to };
        DraftChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>拖动把手结束 (松开)。</summary>
    public void EndHandleDrag()
    {
        _handle = -1;
        DraftChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>取消拖动把手 (Esc、失去指针捕获): 把手回到拖动前的位置 (不发通知, 调用方重画)。</summary>
    public void RestoreHandle()
    {
        if (_draft is { } d && _handle >= 0)
            _draft = _handle == 0 ? d with { Start = _handleFrom } : d with { End = _handleFrom };
        _handle = -1;
    }

    /// <summary>手势结束时清掉把手的拖动状态 (不发通知)。</summary>
    internal void ClearHandle() => _handle = -1;
}
