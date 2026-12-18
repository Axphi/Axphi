using System.Collections.ObjectModel;
using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Editing;
using Axphi.Presentation.Input;
using Axphi.Presentation.Services;
using Axphi.Presentation.Timeline;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.Easings;

/// <summary>
/// 缓动面板 (与 UI 框架无关): 一支"刷子"。面板里有一条"当前曲线" (<see cref="Curve"/>),
/// 拖动控制点、输入数值、点预设、选收藏都只改当前曲线, 点"应用"后才写入所有选中的关键帧 (一步撤销, 同 AE)。
/// <para>选中关键帧不会改变当前曲线 (不自动载入关键帧的缓动): 先选好或调好曲线, 再选关键帧点"应用"。
/// 要取关键帧的缓动, 点"读取" (<see cref="ReadCommand"/>): 只改当前曲线, 不写关键帧;
/// 缓动不止一种时列出候选 (<see cref="Candidates"/>) 让用户挑。</para>
/// <para>特殊缓动 (Penner 公式) 不能直接编辑: 曲线上显示它的贝塞尔近似的控制点 (暗色), 拖动或输入数值即转为贝塞尔。</para>
/// <para>预设分四栏: 特殊缓动 (Penner 公式; 官谱用到的 12 个 / 其余 18 个)、贝塞尔预设 (线性、ease 系列、定格)、收藏、
/// 自定义 (输入公式 f(x) 和定义域 [a, b], 按定义域归一化成 0→1 的曲线, 见 <see cref="MathEasing"/>)。</para>
/// <para>收藏: 存在 %APPDATA%/Axphi/easing-favorites.json, 所有工程共用; 可收藏任何类型的缓动, 可改名、删除、调整顺序。</para>
/// </summary>
public sealed partial class EasingPanelViewModel : ObservableObject
{
    private const int SampleCount = 96;

    /// <summary>控制点的命中半径 (像素)。</summary>
    public const double HandleHitRadius = 8;

    private readonly EasingFavoritesStore _store;
    private readonly UserPreferences _prefs;
    private Easing _curve = Easing.Linear;
    private (double X, double Y)[] _samples = [];

    // 编辑过程 (拖动控制点或数值框)
    private bool _editing;
    private Easing? _curveAtBegin;
    private int _dragHandle;

    public EasingPanelViewModel(DocumentSession session, SelectionService selection, EasingFavoritesStore favorites,
        UserPreferences? preferences = null)
    {
        Session = session;
        Selection = selection;
        _store = favorites;
        _prefs = preferences ?? new UserPreferences();
        _prefs.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(UserPreferences.MathEasingLimitFactor)) OnDefaultLimitChanged();
        };
        X1 = new ControlPointValue(this, 0);
        Y1 = new ControlPointValue(this, 1);
        X2 = new ControlPointValue(this, 2);
        Y2 = new ControlPointValue(this, 3);
        Favorites = new ObservableCollection<EasingFavorite>(_store.Load());

        selection.Changed += (_, _) => RefreshSelectionInfo();
        session.ChartChanged += (_, _) => RefreshSelectionInfo();
        session.DocumentReplaced += (_, _) => RefreshSelectionInfo();
        session.ModelChanged += (_, _) => OnPropertyChanged(nameof(DirectionHint));
        UpdateSamples();
        RefreshSelectionInfo();
    }

    public DocumentSession Session { get; }

    /// <summary>选中的关键帧 (缓动应用到它们上面)。</summary>
    public SelectionService Selection { get; }

    /// <summary>关键帧的缓动作用于哪一段 (谱面的缓动方向, 在 编辑 → 设置 里修改)。</summary>
    public string DirectionHint => Session.Chart.EasingDirection == EasingDirection.FromPrevious
        ? "作用于: 从上一个关键帧"
        : "作用于: 到下一个关键帧";

    /// <summary>曲线或控制点变化, 需要重绘曲线编辑器。</summary>
    public event EventHandler? Invalidated;

    private void Invalidate() => Invalidated?.Invoke(this, EventArgs.Empty);

    // ================= 当前曲线 =================

    /// <summary>当前曲线 (编辑缓冲)。</summary>
    public Easing Curve => _curve;

    /// <summary>当前曲线的显示名 (预设名或 cubic-bezier(...))。</summary>
    public string CurveName => EasingPresets.DisplayName(_curve);

    /// <summary>当前曲线的文本形式 (例如 cubic-bezier(...))。</summary>
    public string CurveText => EasingText.Format(_curve);

    /// <summary>可直接拖动的控制点: 贝塞尔取自身, 线性取对角线三等分点; 其他曲线为 null (拖动 <see cref="HandlePoints"/> 时转为贝塞尔)。</summary>
    public BezierEasing? EditablePoints => _curve switch
    {
        BezierEasing b => b,
        LinearEasing => EasingPresets.LinearBezier,
        _ => null,
    };

    public bool IsEditable => EditablePoints is not null;

    /// <summary>曲线上显示并可拖动的控制点: 可编辑时为自身控制点, 特殊缓动为它的贝塞尔近似 (拖动即转为贝塞尔); 无法近似时为 null。</summary>
    public BezierEasing? HandlePoints =>
        EditablePoints ?? (EasingPresets.TryToBezier(_curve, out var b) ? b : null);

    public ControlPointValue X1 { get; }
    public ControlPointValue Y1 { get; }
    public ControlPointValue X2 { get; }
    public ControlPointValue Y2 { get; }

    /// <summary>曲线采样点 (t, 进度), 曲线变化时重新计算。</summary>
    public IReadOnlyList<(double X, double Y)> Samples => _samples;

    private IReadOnlyList<(double X, double Y)[]> _segments = [];
    private IReadOnlyList<CurveExit> _exits = [];

    /// <summary>
    /// 要画的曲线 (一段或几段折线, 绘制时直接用): 通常就是整条 <see cref="Samples"/>;
    /// 被截取的公式曲线 (<see cref="IsViewCapped"/>) 在显示范围边上剪断成几段。
    /// </summary>
    public IReadOnlyList<(double X, double Y)[]> CurveSegments => _segments;

    /// <summary>曲线飞出显示范围的地方 (画箭头); 只有 <see cref="IsViewCapped"/> 时才有。</summary>
    public IReadOnlyList<CurveExit> CurveExits => _exits;

    /// <summary>
    /// 当前曲线是被截取的公式 (例如 1/x 在 [−1, 1] 上; 或值大到上百的公式, 见 <see cref="ClampedCurveView.Applies"/>): 纵向范围不跟着放大到装下截取后上万的值,
    /// 只装下曲线正常的部分 (最多 [−1, 2]), 飞出去的部分剪掉并画箭头 (见 <see cref="ClampedCurveView"/>)。
    /// </summary>
    public bool IsViewCapped { get; private set; }

    /// <summary>纵向显示范围在 [0,1] (或曲线、控制点的范围) 之外留的余量。上下各 0.1, 与左右留白大致相等。</summary>
    public const double ViewMargin = 0.1;

    /// <summary>曲线编辑器纵向显示范围 (含过冲余量)。拖动过程中保持不变, 松开后适应曲线。</summary>
    public double ViewMinY { get; private set; } = -ViewMargin;
    public double ViewMaxY { get; private set; } = 1 + ViewMargin;

    public EasingGraphLayout LayoutFor(double width, double height) => new(width, height, ViewMinY, ViewMaxY);

    /// <summary>提示信息 (例如收藏保存失败)。</summary>
    [ObservableProperty] private string _message = "";

    /// <summary>中性的一次性提示 (例如"已收藏为「收藏 3」"); 当前曲线一变就清掉。</summary>
    [ObservableProperty] private string _notice = "";

    /// <summary>设为当前曲线 (预设、收藏、数值输入都走这里)。只改编辑缓冲, 点"应用"才写入关键帧。</summary>
    public void UseCurve(Easing easing)
    {
        if (_editing) return;
        SetCurveCore(easing);
    }

    private void SetCurveCore(Easing easing)
    {
        if (_curve.Equals(easing)) return;
        _curve = easing;
        Notice = "";
        // 从收藏等处选了公式曲线: 填回"自定义"栏的三个输入框 (自定义栏自己设的不回填, 保留用户的原文, 如 pi/2)
        if (!_settingFromCustom && easing is MathEasing m) LoadCustomFields(m);
        UpdateSamples();
        OnPropertyChanged(nameof(Curve));
        OnPropertyChanged(nameof(CurveName));
        OnPropertyChanged(nameof(CurveText));
        OnPropertyChanged(nameof(EditablePoints));
        OnPropertyChanged(nameof(IsEditable));
        OnPropertyChanged(nameof(HandlePoints));
        OnPropertyChanged(nameof(HasPendingChange));
        X1.Refresh(); Y1.Refresh(); X2.Refresh(); Y2.Refresh();
        RefreshAmplitude();
        Invalidate();
    }

    /// <summary>被截取的公式曲线的采样数 (比平常密, 靠近奇点的地方很陡)。</summary>
    private const int CappedSampleCount = 256;

    private void UpdateSamples()
    {
        if (_curve is MathEasing formula && ClampedCurveView.Applies(formula))
        {
            var view = ClampedCurveView.Build(formula, CappedSampleCount, ViewMargin);
            _samples = view.Samples;
            _segments = view.Segments;
            _exits = view.Exits;
            IsViewCapped = true;
            if (_editing) return;
            ViewMinY = view.MinY;
            ViewMaxY = view.MaxY;
            return;
        }
        IsViewCapped = false;
        _exits = [];
        var pts = new List<(double X, double Y)>(SampleCount + 2);
        double lo = 0, hi = 1;
        for (int i = 0; i <= SampleCount; i++)
        {
            double t = (double)i / SampleCount, y = _curve.Shape(t);
            if (!double.IsFinite(y)) y = 0;
            pts.Add((t, y));
            lo = Math.Min(lo, y);
            hi = Math.Max(hi, y);
        }
        // 定格等在终点处跳变到 1 的曲线, 补一段竖线 (两端值相同的公式按自身值域显示, 终点本来就不在 1, 不补)
        if (Math.Abs(pts[^1].Y - 1) > 1e-9 && _curve is not MathEasing { HasFlatEnds: true }) pts.Add((1, 1));
        _samples = pts.ToArray();
        _segments = [_samples];

        if (HandlePoints is { } b)
        {
            lo = Math.Min(lo, Math.Min(b.Y1, b.Y2));
            hi = Math.Max(hi, Math.Max(b.Y1, b.Y2));
        }
        if (_editing) return; // 拖动中不变, 否则控制点会在指针下乱跳; 松开后再适应
        ViewMinY = lo - ViewMargin;
        ViewMaxY = hi + ViewMargin;
    }

    /// <summary>控制点 <paramref name="index"/> (0..3 = x1, y1, x2, y2) 的值; 当前曲线不可编辑时为 null。</summary>
    public double? GetPoint(int index) => EditablePoints is { } b ? Component(b, index) : null;

    private static double Component(BezierEasing b, int index) => index switch
    {
        0 => b.X1,
        1 => b.Y1,
        2 => b.X2,
        _ => b.Y2,
    };

    /// <summary>编辑的起点: 可编辑就用自身控制点, 否则用贝塞尔近似 (没有近似就用线性)。</summary>
    internal BezierEasing BaseBezier() =>
        EditablePoints ?? (EasingPresets.TryToBezier(_curve, out var b) ? b : EasingPresets.LinearBezier);

    private static BezierEasing MakeBezier(double x1, double y1, double x2, double y2) =>
        new(Math.Clamp(x1, 0, 1), Math.Clamp(y1, -10, 10), Math.Clamp(x2, 0, 1), Math.Clamp(y2, -10, 10));

    private static BezierEasing WithComponent(BezierEasing b, int index, double v) => index switch
    {
        0 => MakeBezier(v, b.Y1, b.X2, b.Y2),
        1 => MakeBezier(b.X1, v, b.X2, b.Y2),
        2 => MakeBezier(b.X1, b.Y1, v, b.Y2),
        _ => MakeBezier(b.X1, b.Y1, b.X2, v),
    };


    /// <summary>输入数值 (一次修改)。</summary>
    internal void CommitPoint(int index, double value)
    {
        if (!double.IsFinite(value)) return;
        UseCurve(WithComponent(BaseBezier(), index, value));
    }

    /// <summary>拖动数值框: 从 <paramref name="start"/> 起变化 <paramref name="delta"/>。须在 <see cref="BeginEdit"/> 之后。</summary>
    internal void ScrubPoint(int index, double start, double delta)
    {
        if (!_editing) return;
        SetCurveCore(WithComponent(BaseBezier(), index, Math.Round(start + delta, 3)));
    }

    // ================= 编辑过程 (拖动) =================

    public bool IsEditing => _editing;

    /// <summary>开始一次连续修改 (拖动控制点或数值框)。过程中曲线编辑器的纵向范围不变。</summary>
    public void BeginEdit()
    {
        if (_editing) return;
        Session.NotifyInteractiveEditStarted(); // 暂停播放
        _editing = true;
        _curveAtBegin = _curve;
    }

    public void EndEdit()
    {
        if (!_editing) return;
        _editing = false;
        UpdateSamples(); // 松开后纵向范围再收紧
        RefreshSelectionInfo();
        Invalidate();
    }

    /// <summary>取消: 曲线恢复原样。</summary>
    public void CancelEdit()
    {
        if (!_editing) return;
        _editing = false;
        SetCurveCore(_curveAtBegin!);
        UpdateSamples();
        RefreshSelectionInfo();
        Invalidate();
    }

    // ================= 指针 (曲线编辑器) =================

    /// <summary>正在拖动的控制点: 0 无, 1 第一个 (起点侧), 2 第二个 (终点侧)。</summary>
    public int DragHandle => _dragHandle;

    /// <summary>指针下的控制点: 0 无, 1, 2。</summary>
    public int HitTestHandle(EasingGraphLayout layout, double px, double py)
    {
        if (HandlePoints is not { } b) return 0;
        double d1 = Dist(layout.ToPixelX(b.X1), layout.ToPixelY(b.Y1));
        double d2 = Dist(layout.ToPixelX(b.X2), layout.ToPixelY(b.Y2));
        if (Math.Min(d1, d2) > HandleHitRadius) return 0;
        return d2 < d1 ? 2 : 1;

        double Dist(double x, double y) => Math.Sqrt((x - px) * (x - px) + (y - py) * (y - py));
    }

    /// <summary>按下: 命中控制点则开始拖动, 返回是否命中。</summary>
    public bool PointerPressed(EasingGraphLayout layout, double px, double py)
    {
        if (_editing) return false;
        int h = HitTestHandle(layout, px, py);
        if (h == 0) return false;
        _dragHandle = h;
        BeginEdit();
        Invalidate();
        return true;
    }

    /// <summary>
    /// 拖动控制点。X 限制在 [0,1]。
    /// <para>Shift: 吸附到 0.05 的倍数。Ctrl: 贴到单位方格最近的一条边 (x=0、x=1、y=0、y=1) 上, 沿边滑动。
    /// Ctrl+Shift: 贴边, 并沿边吸附到 0.05。</para>
    /// </summary>
    public void PointerMoved(EasingGraphLayout layout, double px, double py, InputModifiers mods)
    {
        if (_dragHandle == 0) return;
        double x = layout.ToUnitX(px), y = layout.ToUnitY(py);
        if (mods.HasFlag(InputModifiers.Ctrl)) (x, y) = SnapToEdge(x, y);
        if (mods.HasFlag(InputModifiers.Shift))
        {
            x = Math.Round(x * 20) / 20;
            y = Math.Round(y * 20) / 20;
        }
        else
        {
            x = Math.Round(x, 3);
            y = Math.Round(y, 3);
        }
        var b = BaseBezier();
        SetCurveCore(_dragHandle == 1 ? MakeBezier(x, y, b.X2, b.Y2) : MakeBezier(b.X1, b.Y1, x, y));
    }

    /// <summary>
    /// 单位方格边上离 (<paramref name="x"/>, <paramref name="y"/>) 最近的点: 分别投影到四条边 (线段, 不是直线) 上取最近的,
    /// 所以过冲很大时贴到上下边而不是跳到左右边。
    /// </summary>
    internal static (double X, double Y) SnapToEdge(double x, double y)
    {
        double cx = Math.Clamp(x, 0, 1), cy = Math.Clamp(y, 0, 1);
        (double X, double Y)[] candidates = [(0, cy), (1, cy), (cx, 0), (cx, 1)];
        var best = candidates[0];
        double bestD = double.MaxValue;
        foreach (var c in candidates)
        {
            double d = (c.X - x) * (c.X - x) + (c.Y - y) * (c.Y - y);
            if (d < bestD)
            {
                bestD = d;
                best = c;
            }
        }
        return best;
    }

    public void PointerReleased()
    {
        if (_dragHandle == 0) return;
        _dragHandle = 0;
        EndEdit();
    }

    /// <summary>拖动被打断 (Esc、失去捕获)。</summary>
    public void CancelInteraction()
    {
        if (_dragHandle == 0) return;
        _dragHandle = 0;
        CancelEdit();
    }

    // ================= 选中的关键帧 =================

    /// <summary>选中且支持缓动的关键帧个数 (离散属性的关键帧不计)。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasKeyframes))]
    [NotifyPropertyChangedFor(nameof(HasPendingChange))]
    [NotifyPropertyChangedFor(nameof(CanApply))]
    [NotifyCanExecuteChangedFor(nameof(ReadCommand))]
    [NotifyCanExecuteChangedFor(nameof(ConvertToExpressionCommand))]
    private int _eligibleCount;

    /// <summary>选中的关键帧缓动不全相同。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingChange))]
    private bool _isMixed;

    /// <summary>选中的关键帧共同的缓动; 没有选中或"多个"时为 null。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingChange))]
    private Easing? _selectedEasing;

    /// <summary>选中关键帧的描述, 例如 "3 个关键帧: 多个"。</summary>
    [ObservableProperty] private string _selectionText = "";

    public bool HasKeyframes => EligibleCount > 0;

    /// <summary>当前曲线与选中关键帧的缓动不同 (点"应用"会有变化)。</summary>
    public bool HasPendingChange => EligibleCount > 0 && (IsMixed || SelectedEasing is null || !SelectedEasing.Equals(_curve));

    /// <summary>
    /// 这个属性的关键帧能否设置缓动: 数值属性可以 (包括 BPM: 缓动不是定格时到下一个 BPM 关键帧之间是 BPM 曲线, 见 <see cref="Core.Timing.TempoCurve"/>);
    /// 离散值 (种类、开关) 不插值。
    /// </summary>
    public static bool SupportsEasing(IAnimatedProperty property) =>
        property.ValueType == typeof(double) || property.ValueType == typeof(Vec2);

    /// <summary>
    /// 这个关键帧能否设置缓动: 属性支持缓动 (<see cref="SupportsEasing"/>), 且不是合法模式下的判定线缩放
    /// (只能 ±100%, 翻转是瞬间的, 只能定格; 见 <see cref="PropertyRules.AllowsEasing"/>)。
    /// </summary>
    private bool IsEligible(KeyframeRef r) =>
        SupportsEasing(r.Property) && PropertyRules.AllowsEasing(r.Property, Session.Chart.IsIllegalMode);

    /// <summary>
    /// 应用时真正要改的关键帧: 同一属性选中两个及以上时, 只改选中的关键帧之间的那几段,
    /// 所以缓动方向为"到下一个"时最后一个不改, "从上一个"时第一个不改
    /// (选中 A-B-C 里的 A、B, 用户想改的是 A→B 这一段, 不应连带 B→C); 只选中一个时改它。
    /// </summary>
    internal List<KeyframeRef> ApplyTargets(IEnumerable<KeyframeRef> eligible)
    {
        bool fromPrevious = Session.Chart.EasingDirection == EasingDirection.FromPrevious;
        var result = new List<KeyframeRef>();
        foreach (var group in eligible.GroupBy(r => r.Property))
        {
            var list = group.ToList();
            if (list.Count < 2) { result.AddRange(list); continue; }
            var edge = fromPrevious
                ? list.MinBy(r => Session.Chart.Rulers.ToMs(r.Keyframe.Time))
                : list.MaxBy(r => Session.Chart.Rulers.ToMs(r.Keyframe.Time));
            result.AddRange(list.Where(r => r != edge));
        }
        return result;
    }

    /// <summary>选择或谱面变化: 只更新选中信息, 不改当前曲线 (面板是刷子, 不载入关键帧的缓动)。</summary>
    private void RefreshSelectionInfo()
    {
        var all = Selection.Keyframes;
        var eligible = all.Where(IsEligible).ToList();
        int flips = all.Count(r => SupportsEasing(r.Property) && !IsEligible(r));
        int ignored = all.Count - eligible.Count - flips;
        var distinct = ApplyTargets(eligible).Select(r => r.Keyframe.Easing).Distinct().ToList();

        EligibleCount = eligible.Count;
        IsMixed = distinct.Count > 1;
        SelectedEasing = distinct.Count == 1 ? distinct[0] : null;
        string text = eligible.Count == 0
            ? flips > 0 ? "合法模式下缩放只能是 ±100% (翻转), 关键帧固定为定格"
                : ignored > 0 ? "选中的关键帧不支持缓动 (离散属性)" : "未选中关键帧"
            : $"{eligible.Count} 个关键帧: {(IsMixed ? "多个" : distinct.Count == 0 ? "" : EasingPresets.DisplayName(distinct[0]))}";
        if (eligible.Count > 0 && ignored > 0) text += $" (另有 {ignored} 个不支持缓动)";
        if (eligible.Count > 0 && flips > 0) text += $" (另有 {flips} 个缩放关键帧: 合法模式下只能定格)";
        SelectionText = text;
        RefreshAmplitude();
        ApplyCommand.NotifyCanExecuteChanged();
        // 候选是按当时选中的关键帧列的: 选择或关键帧 (的缓动) 变了就过时, 收起
        if (_candidateSource is not null && !_candidateSource.SetEquals(eligible)) CloseCandidates();
    }

    /// <summary>
    /// 把 <paramref name="curve"/> 写入选中且支持缓动的关键帧 (同一属性选中多个时只改它们之间的段, 见 <see cref="ApplyTargets"/>), 作为一条命令。
    /// 关键帧是不可变记录, 修改即替换; 选择自动换成新关键帧 (见 <see cref="SelectionService"/>)。
    /// </summary>
    private bool ApplyCore(Easing curve, string description)
    {
        var changes = new List<KeyframeChange>();
        var targets = ApplyTargets(Selection.Keyframes.Where(IsEligible)).ToHashSet();
        foreach (var r in Selection.Keyframes)
        {
            if (!targets.Contains(r) || r.Keyframe.Easing.Equals(curve)) continue;
            changes.Add(new KeyframeChange(r.Property, r.Keyframe, r.Keyframe.WithEasing(curve)));
        }
        if (changes.Count == 0) return false;
        Session.Execute(new KeyframesCommand(description, changes));
        return true;
    }

    /// <summary>
    /// "应用"能否点: 有选中的关键帧, 且不在"自定义"栏输入有误的状态
    /// (输入有误时当前曲线还是上一条有效曲线, 但用户以为自己在应用刚输入的公式, 所以禁止)。
    /// </summary>
    public bool CanApply => HasKeyframes && !(IsCustomTabActive && HasCustomError);

    /// <summary>把当前曲线应用到选中的关键帧 (一步撤销)。</summary>
    [RelayCommand(CanExecute = nameof(CanApply))]
    private void Apply()
    {
        if (_editing) return;
        ApplyCore(_curve, "应用缓动");
    }

    // ================= 转成表达式 =================

    /// <summary>"转成表达式"能否点: 有选中且支持缓动的关键帧。</summary>
    public bool CanConvertToExpression => HasKeyframes;

    /// <summary>
    /// 把选中的段 (与"应用"相同, 见 <see cref="ApplyTargets"/>) 现有的缓动 (包括幅度 k) 写进两端关键帧的值表达式, 求值结果不变,
    /// 这些段的缓动改成线性 (一步撤销)。表达式自成一体 (曲线内联, 不依赖预设和收藏), 时刻和两端的值按转换时的关键帧
    /// (之后挪动关键帧曲线不跟着变, 见 <see cref="EasingToExpression"/>)。两端已有表达式的段和 BPM 不转换, 结果写在 <see cref="Notice"/>。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanConvertToExpression))]
    private void ConvertToExpression()
    {
        if (_editing) return;
        var segments = new List<(IAnimatedProperty, IKeyframe, IKeyframe)>();
        foreach (var r in ApplyTargets(Selection.Keyframes.Where(IsEligible)))
            if (SegmentOf(r) is { } s) segments.Add((r.Property, s.From, s.To));
        var result = EasingToExpression.Convert(segments, Session.Chart.Time, Session.Chart.EasingDirection);
        if (result.Changes.Count > 0) Session.Execute(new KeyframesCommand("缓动转成表达式", result.Changes));
        string text = result.Converted > 0 ? $"已把 {result.Converted} 段的缓动转成表达式" : "没有要转换的段 (线性的段不用转换)";
        if (result.Skipped > 0) text += $"; 跳过 {result.Skipped} 段 (两端已有表达式, 或是 BPM)";
        Notice = text;
    }

    // ================= 读取 (选中关键帧的缓动 → 当前曲线) =================

    private HashSet<KeyframeRef>? _candidateSource;

    /// <summary>"读取"能否点: 有选中且支持缓动的关键帧。</summary>
    public bool CanRead => HasKeyframes;

    /// <summary>
    /// 读取选中关键帧的缓动作为当前曲线 (只改当前曲线, 不写关键帧), 并切到对应的分栏 (<see cref="TabFor"/>):
    /// 一个关键帧读它的; 两个关键帧读它们之间那一段的 (见 <see cref="PickForRead"/>); 更多时缓动都相同就读它,
    /// 否则列出候选 (<see cref="Candidates"/>), 由用户点选 (<see cref="UseCandidateCommand"/>)。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRead))]
    private void Read()
    {
        if (_editing) return;
        var eligible = Selection.Keyframes.Where(IsEligible).ToList();
        if (eligible.Count == 0) return;
        if (PickForRead(eligible) is { } easing)
        {
            CloseCandidates();
            LoadCurve(easing);
            return;
        }
        ShowCandidates(eligible);
    }

    /// <summary>
    /// 不用挑就能确定的缓动: 只有一个关键帧; 缓动全相同; 或两个时刻不同的关键帧 (读它们之间那一段的缓动:
    /// 缓动方向为"到下一个"时是前一个关键帧的, "从上一个"时是后一个的)。否则 (要用户挑) 为 null。
    /// </summary>
    internal Easing? PickForRead(IReadOnlyList<KeyframeRef> eligible)
    {
        if (eligible.Count == 0) return null;
        var first = eligible[0].Keyframe.Easing;
        if (eligible.All(r => r.Keyframe.Easing.Equals(first))) return first;
        if (eligible.Count == 2)
        {
            double t0 = Session.Chart.Rulers.ToMs(eligible[0].Keyframe.Time), t1 = Session.Chart.Rulers.ToMs(eligible[1].Keyframe.Time);
            if (t0 != t1)
            {
                bool fromPrevious = Session.Chart.EasingDirection == EasingDirection.FromPrevious;
                bool pickFirst = (t0 < t1) != fromPrevious;
                return eligible[pickFirst ? 0 : 1].Keyframe.Easing;
            }
        }
        return null;
    }

    /// <summary>曲线所在的分栏: 特殊缓动 → 特殊, 公式 → 自定义, 其余 (贝塞尔、线性、定格) → 贝塞尔。</summary>
    public static int TabFor(Easing easing) => easing switch
    {
        PresetEasing => SpecialTabIndex,
        MathEasing => CustomTabIndex,
        _ => BezierTabIndex,
    };

    /// <summary>
    /// 载入一条曲线 (读取、点候选): 设为当前曲线并切到它所在的分栏; 公式曲线同时填回自定义栏
    /// (即使与当前曲线相同, 也把自定义栏里可能输错的文字换成它)。不写关键帧。
    /// </summary>
    public void LoadCurve(Easing easing)
    {
        if (_editing) return;
        SetCurveCore(easing);
        if (easing is MathEasing m) LoadCustomFields(m);
        PresetTabIndex = TabFor(easing);
    }

    /// <summary>读取时选中的关键帧缓动不止一种: 每种一项, 按使用的关键帧数从多到少排 (一样多时按最早的关键帧排)。</summary>
    public ObservableCollection<EasingCandidate> Candidates { get; } = [];

    /// <summary>候选列表是否展开。</summary>
    [ObservableProperty] private bool _hasCandidates;

    /// <summary>候选列表的说明, 例如 "6 个关键帧有 4 种缓动, 点一种读取"。</summary>
    [ObservableProperty] private string _candidatesTitle = "";

    private void ShowCandidates(List<KeyframeRef> eligible)
    {
        var groups = eligible
            .GroupBy(r => r.Keyframe.Easing)
            .Select(g => (Easing: g.Key, Count: g.Count(), First: g.Min(r => Session.Chart.Rulers.ToMs(r.Keyframe.Time))))
            .OrderByDescending(g => g.Count).ThenBy(g => g.First)
            .ToList();
        Candidates.Clear();
        foreach (var g in groups) Candidates.Add(new EasingCandidate(g.Easing, CandidateName(g.Easing), g.Count));
        _candidateSource = [.. eligible];
        CandidatesTitle = $"{eligible.Count} 个关键帧有 {groups.Count} 种缓动, 点一种读取";
        HasCandidates = true;
    }

    /// <summary>候选的名字: 预设名; 不是预设但收藏过的用收藏名; 否则同 <see cref="EasingPresets.DisplayName"/>。</summary>
    private string CandidateName(Easing e)
    {
        if (EasingPresets.All.FirstOrDefault(p => p.Easing.Equals(e)) is { } preset) return preset.Name;
        if (Favorites.FirstOrDefault(f => f.Easing.Equals(e)) is { } fav) return fav.Name;
        return EasingPresets.DisplayName(e);
    }

    /// <summary>点候选: 载入它 (同 <see cref="LoadCurve"/>)。列表保持展开, 可以接着点别的比较。</summary>
    [RelayCommand]
    private void UseCandidate(EasingCandidate? candidate)
    {
        if (candidate is not null && Candidates.Contains(candidate)) LoadCurve(candidate.Easing);
    }

    /// <summary>收起候选列表。</summary>
    [RelayCommand]
    private void CloseCandidates()
    {
        _candidateSource = null;
        Candidates.Clear();
        HasCandidates = false;
        CandidatesTitle = "";
    }

    // ================= 预设 (分栏: 特殊缓动 / 贝塞尔预设 / 收藏) =================

    /// <summary>特殊缓动栏上组: 官谱用到的 12 个 Penner 缓动。</summary>
    public IReadOnlyList<EasingPresetItem> OfficialSpecialPresets => EasingPresets.OfficialSpecial;

    /// <summary>特殊缓动栏下组: 其余 18 个 Penner 缓动。</summary>
    public IReadOnlyList<EasingPresetItem> OtherSpecialPresets => EasingPresets.OtherSpecial;

    /// <summary>贝塞尔预设栏: 线性、ease 系列、定格。</summary>
    public IReadOnlyList<EasingPresetItem> BezierPresets => EasingPresets.Bezier;

    [RelayCommand]
    private void UsePreset(EasingPresetItem? item)
    {
        if (item is not null) UseCurve(item.Easing);
    }

    // ================= 自定义 (公式 + 定义域) =================

    /// <summary>预设分栏的序号: 0 特殊, 1 贝塞尔, 2 收藏, 3 自定义。</summary>
    public const int SpecialTabIndex = 0, BezierTabIndex = 1, FavoritesTabIndex = 2, CustomTabIndex = 3;

    private string _customFormula = "";
    private string _customStart = "0";
    private string _customEnd = "1";
    private string _customLimit = "";
    private string _customKx = "1";
    private string _customKy = "1";
    private bool _settingFromCustom;
    /// <summary>上一次由自定义栏的输入生成的曲线 (设置里的默认倍数变化时, 只有当前曲线仍是它才重新求值)。</summary>
    private Easing? _customCurve;
    private bool _loadingCustom;

    /// <summary>当前选中的预设分栏 (与界面的分栏双向绑定)。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomTabActive))]
    [NotifyPropertyChangedFor(nameof(CanApply))]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
    [NotifyCanExecuteChangedFor(nameof(AddCurrentToFavoritesCommand))]
    private int _presetTabIndex;

    public bool IsCustomTabActive => PresetTabIndex == CustomTabIndex;

    /// <summary>
    /// 公式 f(x)。边输入边更新当前曲线。也可以粘贴一行写法 <c>f(x); a, b</c> (或 <c>f(x); a; b</c>):
    /// 一次插入多个字符 (粘贴) 时立即拆到三个框里; 逐字输入时先按这一行求值, 回车或离开输入框 (<see cref="CommitCustomFormula"/>) 时再拆,
    /// 免得输入到一半光标所在的文字被挪走。
    /// </summary>
    public string CustomFormula
    {
        get => _customFormula;
        set
        {
            value ??= "";
            if (value == _customFormula) return;
            bool bulk = value.Length - _customFormula.Length > 1;
            _customFormula = value;
            OnPropertyChanged();
            UpdateCustom(distribute: bulk);
        }
    }

    /// <summary>定义域起点 a (文本; 可以是常量表达式, 如 pi/2)。</summary>
    public string CustomStart
    {
        get => _customStart;
        set
        {
            value ??= "";
            if (value == _customStart) return;
            _customStart = value;
            OnPropertyChanged();
            UpdateCustom(distribute: false);
        }
    }

    /// <summary>定义域终点 b (文本)。</summary>
    public string CustomEnd
    {
        get => _customEnd;
        set
        {
            value ??= "";
            if (value == _customEnd) return;
            _customEnd = value;
            OnPropertyChanged();
            UpdateCustom(distribute: false);
        }
    }

    /// <summary>
    /// 截取倍数 (文本; 可写 1e6、10^6 这样的常量表达式)。空 = 用设置里新公式的默认倍数 (输入框里以灰色占位文字显示, 见 <see cref="CustomLimitPlaceholder"/>)。
    /// 公式有值被截取时才显示 (见 <see cref="ShowCustomLimit"/>)。
    /// </summary>
    public string CustomLimit
    {
        get => _customLimit;
        set
        {
            value ??= "";
            if (value == _customLimit) return;
            _customLimit = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowCustomLimit));
            UpdateCustom(distribute: false);
        }
    }

    /// <summary>倍数输入框为空时的占位文字: 设置里新公式的默认倍数, 例如 1e4。</summary>
    public string CustomLimitPlaceholder => MathEasing.FactorText(_prefs.MathEasingLimitFactor);

    /// <summary>
    /// 显示倍数输入框: 公式有值被截取 (有黄色警告), 或倍数是自己填的 (改大到不再截取后输入框不会在手底下消失)。
    /// 正常的公式不显示, 面板保持简洁。
    /// </summary>
    public bool ShowCustomLimit => HasCustomWarning || !string.IsNullOrWhiteSpace(_customLimit);

    /// <summary>设置里的默认倍数变了: 倍数框为空 (用默认) 且当前曲线是自定义栏刚生成的, 按新的默认倍数重新求值。</summary>
    private void OnDefaultLimitChanged()
    {
        OnPropertyChanged(nameof(CustomLimitPlaceholder));
        if (string.IsNullOrWhiteSpace(_customLimit) && _customCurve is not null && _curve.Equals(_customCurve))
            UpdateCustom(distribute: false);
    }

    /// <summary>自定义输入的问题 (显示在输入框下面); 没有问题时为空。有问题时当前曲线保持上一条有效曲线。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomError))]
    [NotifyPropertyChangedFor(nameof(CanApply))]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
    [NotifyCanExecuteChangedFor(nameof(AddCurrentToFavoritesCommand))]
    private string _customError = "";

    public bool HasCustomError => CustomError.Length > 0;

    /// <summary>中性的提示 (例如 f(a) &gt; f(b) 时曲线上下翻转), 不是错误。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomHint))]
    private string _customHint = "";

    public bool HasCustomHint => CustomHint.Length > 0;

    /// <summary>
    /// 警告 (黄色): 公式可用, 但有值被截取 (奇点附近, 见 <see cref="MathEasing.Warning"/>)。不妨碍"应用"。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomWarning))]
    [NotifyPropertyChangedFor(nameof(ShowCustomLimit))]
    private string _customWarning = "";

    public bool HasCustomWarning => CustomWarning.Length > 0;

    /// <summary>回车或离开公式框: 把一行写法 <c>f(x); a, b</c> 拆到三个框里。</summary>
    public void CommitCustomFormula() => UpdateCustom(distribute: true);

    private const string MirroredHint = "f(a) > f(b): 曲线已上下翻转";
    private const string ReversedHint = "a > b: x 从 a 倒着取到 b";
    private const string FlatEndsHint = "f(a) = f(b): 前后值相同时按 A + k·(f(x) − f(a)) 动";

    /// <summary>公式曲线的中性提示: 定义域倒着取、上下翻转、两端相同 (各占一行)。</summary>
    private static string HintFor(MathEasing m) =>
        !m.IsValid ? "" : string.Join("\n", new[]
        {
            m.IsReversed ? ReversedHint : null, m.IsMirrored ? MirroredHint : null, m.HasFlatEnds ? FlatEndsHint : null,
        }.OfType<string>());

    private void UpdateCustom(bool distribute)
    {
        if (_loadingCustom) return;
        string formula = _customFormula.Trim(), startText = _customStart, endText = _customEnd, limitText = _customLimit;
        string kxText = _customKx, kyText = _customKy;
        if (CustomEasingInput.TrySplitSuffixes(formula, out var withoutSuffix, out var pastedLimit, out var pastedK))
        {
            // 一行写法末尾带倍数、幅度: f(x); a, b; limit 1e6; k 50
            formula = withoutSuffix;
            if (pastedLimit is not null) limitText = pastedLimit;
            if (pastedK is { } k) (kxText, kyText) = k;
            if (distribute)
            {
                if (pastedLimit is not null) SetCustomLimitField(pastedLimit);
                if (pastedK is { } k2) SetCustomAmplitudeFields(k2.X, k2.Y);
                if (!formula.Contains(';')) SetCustomFields(formula, startText, endText);
            }
        }
        if (formula.Contains(';'))
        {
            if (!CustomEasingInput.TrySplit(formula, out var f, out var sa, out var sb))
            {
                SetCustomStatus("定义域写法: f(x); a, b", "");
                return;
            }
            (formula, startText, endText) = (f, sa, sb);
            if (distribute) SetCustomFields(f, sa, sb);
        }
        if (formula.Length == 0)
        {
            // 空公式不算错误, 也不改当前曲线
            SetCustomStatus("", "");
            return;
        }
        if (!CustomEasingInput.TryParseNumber(startText, out double a))
        {
            SetCustomStatus(string.IsNullOrWhiteSpace(startText) ? "请填写定义域起点 a" : $"定义域起点 a 不是数: {startText.Trim()}", "");
            return;
        }
        if (!CustomEasingInput.TryParseNumber(endText, out double b))
        {
            SetCustomStatus(string.IsNullOrWhiteSpace(endText) ? "请填写定义域终点 b" : $"定义域终点 b 不是数: {endText.Trim()}", "");
            return;
        }
        double factor = _prefs.MathEasingLimitFactor;
        if (!string.IsNullOrWhiteSpace(limitText) && !CustomEasingInput.TryParseNumber(limitText, out factor))
        {
            SetCustomStatus($"限制倍数不是数: {limitText.Trim()}", "");
            return;
        }
        var m = new MathEasing(formula, a, b, factor);
        if (!m.IsValid)
        {
            SetCustomStatus(m.Error!, "");
            return;
        }
        if (m.HasFlatEnds)
        {
            // 幅度: 空 = 1; 框可编辑 (选中里有要用它的段) 时才检查写错, 否则 (框里显示"自动") 按 1
            var info = AnalyzeAmplitude(m);
            if (!TryParseAmplitude(kxText, out double kx) && info.KxEnabled)
            {
                SetCustomStatus($"幅度 k{(info.ShowKy ? " (x)" : "")} 不是数: {kxText.Trim()}", "");
                return;
            }
            if (!TryParseAmplitude(kyText, out double ky) && info.KyEnabled)
            {
                SetCustomStatus($"幅度 k (y) 不是数: {kyText.Trim()}", "");
                return;
            }
            m = m.WithAmplitude(kx, ky);
        }
        SetCustomStatus("", HintFor(m), m.Warning ?? "");
        _settingFromCustom = true;
        try { UseCurve(m); }
        finally { _settingFromCustom = false; }
        _customCurve = _curve;
    }

    /// <summary>设置倍数输入框而不触发求值。</summary>
    private void SetCustomLimitField(string text)
    {
        if (text == _customLimit) return;
        _customLimit = text;
        OnPropertyChanged(nameof(CustomLimit));
        OnPropertyChanged(nameof(ShowCustomLimit));
    }

    private void SetCustomStatus(string error, string hint, string warning = "")
    {
        CustomError = error;
        CustomHint = hint;
        CustomWarning = warning;
    }

    /// <summary>设置三个输入框而不触发求值。</summary>
    private void SetCustomFields(string formula, string start, string end)
    {
        _loadingCustom = true;
        try
        {
            CustomFormula = formula;
            CustomStart = start;
            CustomEnd = end;
        }
        finally { _loadingCustom = false; }
    }

    /// <summary>
    /// 把公式曲线填回输入框 (定义域用精确形式, 可原样读回)。倍数影响这条曲线 (有值被截取) 或不是默认值时填它自己的倍数,
    /// 之后修改公式仍沿用 (例如为了不截取而改大的倍数不会丢); 否则倍数框留空 (之后按设置里的默认值)。
    /// </summary>
    private void LoadCustomFields(MathEasing m)
    {
        SetCustomFields(m.Expression, CustomEasingInput.Exact(m.DomainStart), CustomEasingInput.Exact(m.DomainEnd));
        SetCustomLimitField(m.StoresLimitFactor ? MathEasing.FactorText(m.LimitFactor) : "");
        SetCustomAmplitudeFields(CustomEasingInput.Exact(m.AmplitudeX), CustomEasingInput.Exact(m.AmplitudeY));
        _customCurve = m;
        SetCustomStatus(m.Error ?? "", HintFor(m), m.Warning ?? "");
    }

    // ================= 幅度 k =================
    // 两端值相同的公式 (f(a) = f(b), 例如 sin 在 [0, 2π] 上) 无法归一化: 前后值相同的关键帧之间按 A + k·(f(x) − f(a)) 动,
    // k 是曲线带的参数 (见 MathEasing.AmplitudeX)。按分量 (标量属性、Vec2 的 x / y) 分四种情况 (见 MathEasing.CaseOf):
    // 只有情况 2 (A = B 且 f(a) = f(b)) 用这里填的 k, 其余是自动的。情况按当前曲线 (刷子) 和点"应用"会改的那几段算。

    /// <summary>
    /// 选中的关键帧 (点"应用"会改的段, 见 <see cref="ApplyTargets"/>) 对一条曲线的幅度情况:
    /// k 框 (x / y) 能否编辑、是否有 Vec2 的段 (显示 y 框)、有没有走不到 B 的段、只有一段时自动的 k。
    /// </summary>
    internal readonly record struct AmplitudeInfo(bool KxEnabled, bool KyEnabled, bool ShowKy, bool Unreachable, string AutoX, string AutoY);

    private AmplitudeInfo _amplitude = new(false, false, false, false, AutoText, AutoText);
    private bool _refreshingAmplitude;

    private const string AutoText = "自动";

    /// <summary>选中的段里有和当前曲线冲突的 (A ≠ B 而公式两端相同, 退化为线性, 见 <see cref="EasingConflicts"/>) 时的提示。</summary>
    public const string UnreachableMessage = EasingConflicts.LinearFallbackMessage;

    /// <summary>
    /// 幅度 k (标量属性, 或 Vec2 的 x) 的输入框。能编辑 (<see cref="IsKxEnabled"/>) 时是自己填的 k (空 = 1);
    /// 否则显示"自动" (只有一段时带上算出的 k, 例如"自动 = 100"), 不能改。
    /// </summary>
    public string CustomKx
    {
        get => _amplitude.KxEnabled ? _customKx : _amplitude.AutoX;
        set
        {
            value ??= "";
            if (!_amplitude.KxEnabled || value == _customKx) return;
            _customKx = value;
            OnPropertyChanged();
            UpdateCustom(distribute: false);
        }
    }

    /// <summary>Vec2 属性 y 分量的幅度 k 输入框 (同 <see cref="CustomKx"/>); 选中的段里有 Vec2 属性时才显示 (<see cref="ShowKy"/>)。</summary>
    public string CustomKy
    {
        get => _amplitude.KyEnabled ? _customKy : _amplitude.AutoY;
        set
        {
            value ??= "";
            if (!_amplitude.KyEnabled || value == _customKy) return;
            _customKy = value;
            OnPropertyChanged();
            UpdateCustom(distribute: false);
        }
    }

    /// <summary>k 框可以编辑: 当前曲线两端值相同, 且选中的段里有前后值相同的 (标量属性, 或 Vec2 的 x)。</summary>
    public bool IsKxEnabled => _amplitude.KxEnabled;

    /// <summary>y 的 k 框可以编辑: 同 <see cref="IsKxEnabled"/>, 看 Vec2 的 y 分量。</summary>
    public bool IsKyEnabled => _amplitude.KyEnabled;

    /// <summary>选中的段里有 Vec2 属性 (例如位置): 显示 x、y 两个 k 框; 否则只有一个 (标量属性)。</summary>
    public bool ShowKy => _amplitude.ShowKy;

    /// <summary>选中的段里有走不到 B 的 (<see cref="UnreachableMessage"/>); 没有时为空。</summary>
    public string AmplitudeWarning => _amplitude.Unreachable ? UnreachableMessage : "";

    public bool HasAmplitudeWarning => _amplitude.Unreachable;

    /// <summary>幅度的文字: 空 = 1; 也可以是常量表达式 (如 pi)。</summary>
    private static bool TryParseAmplitude(string text, out double k)
    {
        k = 1;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (CustomEasingInput.TryParseNumber(text, out double v)) { k = v; return true; }
        return false;
    }

    /// <summary>设置两个 k 框而不触发求值。</summary>
    private void SetCustomAmplitudeFields(string kx, string ky)
    {
        if (kx == _customKx && ky == _customKy) return;
        _customKx = kx;
        _customKy = ky;
        OnPropertyChanged(nameof(CustomKx));
        OnPropertyChanged(nameof(CustomKy));
    }

    /// <summary>按当前曲线和选中的关键帧重新算幅度的情况; 框能否编辑变了而框里写错了时, 重新检查自定义输入 (错误提示跟着变)。</summary>
    private void RefreshAmplitude()
    {
        var info = AnalyzeAmplitude(_curve);
        if (info == _amplitude) return;
        bool enablementChanged = info.KxEnabled != _amplitude.KxEnabled || info.KyEnabled != _amplitude.KyEnabled;
        _amplitude = info;
        OnPropertyChanged(nameof(CustomKx));
        OnPropertyChanged(nameof(CustomKy));
        OnPropertyChanged(nameof(IsKxEnabled));
        OnPropertyChanged(nameof(IsKyEnabled));
        OnPropertyChanged(nameof(ShowKy));
        OnPropertyChanged(nameof(AmplitudeWarning));
        OnPropertyChanged(nameof(HasAmplitudeWarning));
        if (enablementChanged && !_refreshingAmplitude && (!TryParseAmplitude(_customKx, out _) || !TryParseAmplitude(_customKy, out _))
            && _customCurve is not null && _curve.Equals(_customCurve))
        {
            _refreshingAmplitude = true;
            try { UpdateCustom(distribute: false); }
            finally { _refreshingAmplitude = false; }
        }
    }

    /// <summary>
    /// 选中的关键帧对曲线 <paramref name="curve"/> 的幅度情况 (见 <see cref="AmplitudeInfo"/>)。
    /// 每个目标关键帧取它的那一段 (缓动方向为"到下一个"时是它到下一个, "从上一个"时是上一个到它), 两端值按段起点的时刻求
    /// (值槽带表达式时是表达式在那一刻的结果; 求值时按每一刻的值判断, 见 <see cref="MathEasing.Mix"/>)。BPM 曲线不用幅度 (只参与走不到 B 的提示)。
    /// </summary>
    internal AmplitudeInfo AnalyzeAmplitude(Easing curve)
    {
        var m = curve as MathEasing;
        bool kx = false, ky = false, vec = false, unreachable = false;
        var segments = new List<(double[] A, double[] B)>();
        foreach (var r in ApplyTargets(Selection.Keyframes.Where(IsEligible)))
        {
            if (SegmentOf(r) is not { } keys) continue;
            var seg = Values(r.Property, keys.From, keys.To);
            if (seg is null) continue;
            unreachable |= EasingConflicts.DegradesToLinear(r.Property, keys.From, keys.To, Session.Chart.Time, curve);
            // BPM 曲线不用幅度 (前后 BPM 相同就不变), 只看走不到 B 的情况
            bool tempo = r.Property is TempoProperty;
            if (!tempo)
            {
                segments.Add(seg.Value);
                vec |= seg.Value.A.Length > 1;
            }
            if (m is null) continue;
            for (int c = 0; c < seg.Value.A.Length; c++)
            {
                switch (m.CaseOf(seg.Value.A[c], seg.Value.B[c]))
                {
                    case 2 when tempo: break;
                    case 2 when c == 0: kx = true; break;
                    case 2: ky = true; break;
                }
            }
        }
        string autoX = AutoText, autoY = AutoText;
        if (segments.Count == 1)
        {
            var (a, b) = segments[0];
            autoX = AutoFor(m, a[0], b[0]);
            if (a.Length > 1) autoY = AutoFor(m, a[1], b[1]);
        }
        return new AmplitudeInfo(kx, ky, vec, unreachable, autoX, autoY);
    }

    /// <summary>"自动" 框里的文字: 公式曲线一段时带上算出的 k (情况 1: (B − A) / (f(b) − f(a)); 情况 3: 0), 走不到 B 或不是公式时只写"自动"。</summary>
    private static string AutoFor(MathEasing? m, double a, double b)
    {
        if (m is null) return AutoText;
        return m.CaseOf(a, b) switch
        {
            1 when double.IsFinite((b - a) / m.EndpointSpan) => $"{AutoText} = {CustomEasingInput.Short((b - a) / m.EndpointSpan)}",
            3 => $"{AutoText} = 0",
            _ => AutoText,
        };
    }

    /// <summary>
    /// 目标关键帧的缓动作用的那一段 (缓动方向为"到下一个"时是它到下一个, "从上一个"时是上一个到它), 按时间先后;
    /// 没有这一段 (最后一个 / 第一个, 或两端同一时刻) 时为 null。
    /// </summary>
    internal (IKeyframe From, IKeyframe To)? SegmentOf(KeyframeRef r)
    {
        var (kfs, times) = r.Property.ResolveSorted(Session.Chart.Time);
        int i = -1;
        for (int j = 0; j < kfs.Count; j++)
            if (ReferenceEquals(kfs[j], r.Keyframe)) { i = j; break; }
        if (i < 0) return null;
        int lo = Session.Chart.EasingDirection == EasingDirection.FromPrevious ? i - 1 : i, hi = lo + 1;
        if (lo < 0 || hi >= kfs.Count || !(times[hi] > times[lo])) return null;
        return (kfs[lo], kfs[hi]);
    }

    /// <summary>一段两端的值 (按分量), 在段起点时刻求 (值槽带表达式时是表达式在那一刻的结果)。不是数值时为 null。</summary>
    private (double[] A, double[] B)? Values(IAnimatedProperty property, IKeyframe from, IKeyframe to)
    {
        var time = Session.Chart.Time;
        double t = time.ToMs(from.Time);
        var a = Components(property.EvaluateSlotBoxed(from, false, t, time));
        var b = Components(property.EvaluateSlotBoxed(to, true, t, time));
        return a is null || b is null ? null : (a, b);

        static double[]? Components(object v) => v switch
        {
            double d => [d],
            Vec2 p => [p.X, p.Y],
            _ => null,
        };
    }

    // ================= 收藏 =================
    // 用户自己的曲线集合 (可修改的自定义预设): 任何类型的缓动都能收藏, 可改名、删除、调整顺序。
    // 文件里的顺序即显示顺序。

    public ObservableCollection<EasingFavorite> Favorites { get; }

    public string FavoritesPath => _store.FilePath;

    /// <summary>点收藏: 载入它的曲线。</summary>
    [RelayCommand]
    private void UseFavorite(EasingFavorite? favorite)
    {
        if (favorite is not null && Favorites.Contains(favorite)) UseCurve(favorite.Easing);
    }

    /// <summary>把当前曲线存为收藏 (名称为空或重名时自动编号)。</summary>
    public EasingFavorite AddFavorite(string? name)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name) || Favorites.Any(f => f.Name == name)) name = UniqueName(string.IsNullOrEmpty(name) ? "收藏" : name);
        var f = new EasingFavorite(name, _curve);
        Favorites.Add(f);
        SaveFavorites();
        return f;
    }

    /// <summary>
    /// "+" 按钮: 立即把当前曲线加入收藏 (默认名, 同 <see cref="AddFavorite"/> 名称留空)。已经收藏过同样的曲线时不重复添加, 只提示。
    /// 自定义栏输入有误时不能点 (同"应用": 当前曲线还是上一条有效曲线, 不是用户以为的那条)。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanAddCurrentToFavorites))]
    private void AddCurrentToFavorites()
    {
        if (_editing) return;
        if (Favorites.FirstOrDefault(f => f.Easing.Equals(_curve)) is { } existing)
        {
            Notice = $"已在收藏里: {existing.Name}";
            return;
        }
        var added = AddFavorite(null);
        Notice = $"已收藏为「{added.Name}」";
    }

    public bool CanAddCurrentToFavorites => !(IsCustomTabActive && HasCustomError);

    private string UniqueName(string stem)
    {
        for (int i = 1; ; i++)
        {
            var n = $"{stem} {i}";
            if (Favorites.All(f => f.Name != n)) return n;
        }
    }

    public bool RenameFavorite(EasingFavorite favorite, string? name)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name) || !Favorites.Contains(favorite)) return false;
        if (favorite.Name == name) return true;
        favorite.Name = name;
        SaveFavorites();
        return true;
    }

    [RelayCommand]
    private void DeleteFavorite(EasingFavorite? favorite)
    {
        if (favorite is not null && Favorites.Remove(favorite)) SaveFavorites();
    }

    /// <summary>往前移一位 (右键菜单)。</summary>
    [RelayCommand]
    private void MoveFavoriteBack(EasingFavorite? favorite)
    {
        if (favorite is not null) MoveFavorite(favorite, -1);
    }

    /// <summary>往后移一位 (右键菜单)。</summary>
    [RelayCommand]
    private void MoveFavoriteForward(EasingFavorite? favorite)
    {
        if (favorite is not null) MoveFavorite(favorite, +1);
    }

    /// <summary>把收藏移动 <paramref name="delta"/> 位 (负数向前), 超出范围时停在两端。返回是否移动了。</summary>
    public bool MoveFavorite(EasingFavorite favorite, int delta)
    {
        int from = Favorites.IndexOf(favorite);
        if (from < 0) return false;
        int to = Math.Clamp(from + delta, 0, Favorites.Count - 1);
        if (to == from) return false;
        Favorites.Move(from, to);
        SaveFavorites();
        return true;
    }

    /// <summary>
    /// 拖动排序: 把收藏移到插入位置 <paramref name="insertBefore"/> (0..Count, 指移动前列表里"插在第几个之前";
    /// Count 表示放到最后)。放回原处 (自己前后) 不算移动。返回是否移动了。
    /// </summary>
    public bool MoveFavoriteTo(EasingFavorite favorite, int insertBefore)
    {
        int from = Favorites.IndexOf(favorite);
        if (from < 0) return false;
        insertBefore = Math.Clamp(insertBefore, 0, Favorites.Count);
        int to = insertBefore > from ? insertBefore - 1 : insertBefore;
        if (to == from) return false;
        Favorites.Move(from, to);
        SaveFavorites();
        return true;
    }

    private void SaveFavorites()
    {
        Message = _store.Save(Favorites) ? "" : "无法保存收藏: " + _store.FilePath;
    }
}

/// <summary>
/// 控制点的一个分量 (x1, y1, x2, y2) 的数值框。可拖动 (一次拖动 = 一次编辑过程), 也可输入。
/// X 限制在 [0,1]; 当前曲线不是贝塞尔时显示近似值 (≈), 修改时先转为贝塞尔。
/// </summary>
public sealed class ControlPointValue : ObservableObject, Inspector.IScrubValue
{
    private readonly EasingPanelViewModel _owner;
    private readonly int _index;
    private double _start;
    private bool _scrubbing;

    internal ControlPointValue(EasingPanelViewModel owner, int index)
    {
        _owner = owner;
        _index = index;
    }

    public double? Value => _owner.GetPoint(_index);

    /// <summary>特殊缓动显示贝塞尔近似值 (前缀 ≈), 无法近似时为 "—"。</summary>
    public string DisplayText => Value is { } v ? TimeFormat.Number(v)
        : _owner.HandlePoints is { } b ? "≈" + TimeFormat.Number(Math.Round(Pick(b), 3)) : "—";

    private double Pick(BezierEasing b) => _index switch
    {
        0 => b.X1,
        1 => b.Y1,
        2 => b.X2,
        _ => b.Y2,
    };

    public string EditText => TimeFormat.Number(Value ?? Base);

    public double ScrubStep => 0.005;

    private double Base => Pick(_owner.BaseBezier());

    public void BeginScrub()
    {
        if (_scrubbing || _owner.IsEditing) return;
        _scrubbing = true;
        _start = Base;
        _owner.BeginEdit();
    }

    public void ScrubTo(double delta)
    {
        if (_scrubbing) _owner.ScrubPoint(_index, _start, delta);
    }

    public void EndScrub()
    {
        if (!_scrubbing) return;
        _scrubbing = false;
        _owner.EndEdit();
    }

    public void CancelScrub()
    {
        if (!_scrubbing) return;
        _scrubbing = false;
        _owner.CancelEdit();
    }

    public bool TryCommitText(string text)
    {
        double current = Value ?? Base;
        if (!ValueFormat.TryParse(typeof(double), text, current, out var v)) return false;
        _owner.CommitPoint(_index, (double)v);
        return true;
    }

    internal void Refresh() => OnPropertyChanged(string.Empty);
}

/// <summary>"读取"的一个候选: 选中的关键帧里的一种缓动, 以及用它的关键帧个数。</summary>
public sealed record EasingCandidate(Easing Easing, string Name, int Count)
{
    /// <summary>格子上的个数, 例如 "×12"。</summary>
    public string CountText => $"×{Count}";

    /// <summary>悬停提示: 名字、文本形式、个数 (格子上的名字可能被截断)。</summary>
    public string ToolTip => $"{Name}\n{EasingText.Format(Easing)}\n{Count} 个关键帧";
}
