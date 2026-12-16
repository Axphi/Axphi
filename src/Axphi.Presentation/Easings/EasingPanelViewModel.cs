using System.Collections.ObjectModel;
using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.Mathematics;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Services;
using Axphi.Presentation.Timeline;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.Easings;

/// <summary>
/// 缓动面板 (与 UI 框架无关): 显示并编辑时间线上选中关键帧的缓动 (到下一个关键帧的曲线)。
/// <para>面板里有一条"当前曲线" (<see cref="Curve"/>) 作为编辑缓冲: 选中的关键帧变化时, 若它们的缓动都相同就载入它;
/// 拖动控制点、输入数值、点预设、选收藏都只改当前曲线, 点"应用"后才写入所有选中的关键帧 (一步撤销, 同 AE)。
/// 打开"实时应用"后每次修改立即写入, 一次拖动合并为一步撤销。</para>
/// <para>复制/粘贴: 复制当前曲线 (同时以 <c>cubic-bezier(...)</c> 等文本放进系统剪贴板, 可在多开的窗口间传递);
/// 粘贴设为当前曲线, 并直接应用到选中的关键帧。</para>
/// <para>预设分三栏: 特殊缓动 (Penner 公式; 官谱用到的 12 个 / 其余 18 个)、贝塞尔预设 (线性、ease 系列、定格)、收藏。</para>
/// <para>收藏: 存在 %APPDATA%/Axphi/easing-favorites.json, 所有工程共用; 可收藏任何类型的缓动, 可改名、删除、调整顺序。</para>
/// </summary>
public sealed partial class EasingPanelViewModel : ObservableObject
{
    private const string EditMergeKey = "easing-edit";
    private const int SampleCount = 96;

    /// <summary>控制点的命中半径 (像素)。</summary>
    public const double HandleHitRadius = 8;

    private readonly IClipboardService _clipboard;
    private readonly EasingFavoritesStore _store;
    private Easing _curve = Easing.Linear;
    private Easing? _copied;
    private (double X, double Y)[] _samples = [];
    private HashSet<KeyframeRef> _lastSelection = [];
    private bool _selfSelecting;
    private bool _loadingFavorite;

    // 编辑过程 (拖动控制点或数值框): 实时应用时是一个事务
    private bool _editing;
    private Transaction? _tx;
    private List<KeyframeRef>? _selectionAtBegin;
    private Easing? _curveAtBegin;
    private int _dragHandle;

    public EasingPanelViewModel(DocumentSession session, TimelineViewModel timeline, IClipboardService clipboard, EasingFavoritesStore favorites)
    {
        Session = session;
        Timeline = timeline;
        _clipboard = clipboard;
        _store = favorites;
        X1 = new ControlPointValue(this, 0);
        Y1 = new ControlPointValue(this, 1);
        X2 = new ControlPointValue(this, 2);
        Y2 = new ControlPointValue(this, 3);
        Favorites = new ObservableCollection<EasingFavorite>(_store.Load());
        Favorites.CollectionChanged += (_, _) =>
        {
            // 增删、移动后选中项的位置可能变了
            MoveFavoriteUpCommand.NotifyCanExecuteChanged();
            MoveFavoriteDownCommand.NotifyCanExecuteChanged();
        };

        timeline.SelectionChanged += (_, _) => OnSelectionChanged();
        session.ChartChanged += (_, _) => { if (!_selfSelecting) RefreshSelectionInfo(); };
        session.DocumentReplaced += (_, _) => OnSelectionChanged();
        session.ModelChanged += (_, _) => OnPropertyChanged(nameof(DirectionHint));
        UpdateSamples();
        OnSelectionChanged();
    }

    public DocumentSession Session { get; }
    public TimelineViewModel Timeline { get; }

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

    /// <summary>当前曲线的文本形式 (即复制到剪贴板的内容)。</summary>
    public string CurveText => EasingText.Format(_curve);

    /// <summary>可直接拖动的控制点: 贝塞尔取自身, 线性取对角线三等分点; 其他曲线为 null (需先"转为贝塞尔")。</summary>
    public BezierEasing? EditablePoints => _curve switch
    {
        BezierEasing b => b,
        LinearEasing => EasingPresets.LinearBezier,
        _ => null,
    };

    public bool IsEditable => EditablePoints is not null;

    public ControlPointValue X1 { get; }
    public ControlPointValue Y1 { get; }
    public ControlPointValue X2 { get; }
    public ControlPointValue Y2 { get; }

    /// <summary>曲线采样点 (t, 进度), 曲线变化时重新计算, 绘制时直接用。</summary>
    public IReadOnlyList<(double X, double Y)> Samples => _samples;

    /// <summary>曲线编辑器纵向显示范围 (含过冲余量)。拖动过程中保持不变, 松开后适应曲线。</summary>
    public double ViewMinY { get; private set; } = -0.25;
    public double ViewMaxY { get; private set; } = 1.25;

    public EasingGraphLayout LayoutFor(double width, double height) => new(width, height, ViewMinY, ViewMaxY);

    /// <summary>实时应用: 每次修改当前曲线都立即写入选中的关键帧。</summary>
    [ObservableProperty] private bool _liveApply;

    /// <summary>提示信息 (例如剪贴板里没有缓动)。</summary>
    [ObservableProperty] private string _message = "";

    /// <summary>设为当前曲线 (预设、收藏、粘贴、数值输入都走这里)。实时应用时同时写入选中的关键帧。</summary>
    public void UseCurve(Easing easing, string description = "修改缓动")
    {
        if (_editing) return;
        SetCurveCore(easing);
        if (LiveApply) ApplyCore(easing, description, null);
    }

    private void SetCurveCore(Easing easing)
    {
        if (_curve.Equals(easing)) return;
        _curve = easing;
        UpdateSamples();
        OnPropertyChanged(nameof(Curve));
        OnPropertyChanged(nameof(CurveName));
        OnPropertyChanged(nameof(CurveText));
        OnPropertyChanged(nameof(EditablePoints));
        OnPropertyChanged(nameof(IsEditable));
        OnPropertyChanged(nameof(HasPendingChange));
        ConvertToBezierCommand.NotifyCanExecuteChanged();
        X1.Refresh(); Y1.Refresh(); X2.Refresh(); Y2.Refresh();
        Invalidate();
    }

    private void UpdateSamples()
    {
        var pts = new List<(double X, double Y)>(SampleCount + 2);
        double lo = 0, hi = 1;
        for (int i = 0; i <= SampleCount; i++)
        {
            double t = (double)i / SampleCount, y = _curve.Evaluate(t);
            if (!double.IsFinite(y)) y = 0;
            pts.Add((t, y));
            lo = Math.Min(lo, y);
            hi = Math.Max(hi, y);
        }
        // 定格等在终点处跳变到 1 的曲线, 补一段竖线
        if (Math.Abs(pts[^1].Y - 1) > 1e-9) pts.Add((1, 1));
        _samples = pts.ToArray();

        if (EditablePoints is { } b)
        {
            lo = Math.Min(lo, Math.Min(b.Y1, b.Y2));
            hi = Math.Max(hi, Math.Max(b.Y1, b.Y2));
        }
        if (_editing) return; // 拖动中不变, 否则控制点会在指针下乱跳; 松开后再适应
        ViewMinY = Math.Min(-0.25, lo - 0.15);
        ViewMaxY = Math.Max(1.25, hi + 0.15);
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

    /// <summary>编辑过程中改控制点。实时应用时写入关键帧 (在事务里合并)。</summary>
    private void SetDuringEdit(BezierEasing b)
    {
        SetCurveCore(b);
        if (_tx is not null) ApplyCore(b, "修改缓动", EditMergeKey);
    }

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
        SetDuringEdit(WithComponent(BaseBezier(), index, Math.Round(start + delta, 3)));
    }

    [RelayCommand(CanExecute = nameof(CanConvertToBezier))]
    private void ConvertToBezier()
    {
        if (EasingPresets.TryToBezier(_curve, out var b)) UseCurve(b);
    }

    private bool CanConvertToBezier() => _curve is not BezierEasing && EasingPresets.TryToBezier(_curve, out _);

    // ================= 编辑过程 (拖动) =================

    public bool IsEditing => _editing;

    /// <summary>开始一次连续修改 (拖动控制点或数值框)。实时应用且有选中的关键帧时开事务, 整个过程一步撤销。</summary>
    public void BeginEdit()
    {
        if (_editing) return;
        _editing = true;
        _curveAtBegin = _curve;
        if (LiveApply && EligibleCount > 0)
        {
            _selectionAtBegin = Timeline.SelectedKeyframes.ToList();
            _tx = Session.BeginTransaction("修改缓动");
        }
    }

    public void EndEdit()
    {
        if (!_editing) return;
        _editing = false;
        _tx?.Commit();
        _tx = null;
        _selectionAtBegin = null;
        UpdateSamples(); // 松开后纵向范围再收紧
        RefreshSelectionInfo();
        Invalidate();
    }

    /// <summary>取消: 曲线恢复原样; 实时应用时回滚事务, 选择恢复为原来的关键帧。</summary>
    public void CancelEdit()
    {
        if (!_editing) return;
        _editing = false;
        if (_tx is not null)
        {
            SelectSelf(_selectionAtBegin!); // 先改选择: 回滚后才清理失效的选择
            _tx.Rollback();
        }
        _tx = null;
        _selectionAtBegin = null;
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
        if (EditablePoints is not { } b) return 0;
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

    /// <summary>拖动控制点。X 限制在 [0,1]; <paramref name="snap"/> (Shift) 时吸附到 0.05 的倍数。</summary>
    public void PointerMoved(EasingGraphLayout layout, double px, double py, bool snap)
    {
        if (_dragHandle == 0) return;
        double x = layout.ToUnitX(px), y = layout.ToUnitY(py);
        if (snap)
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
        SetDuringEdit(_dragHandle == 1 ? MakeBezier(x, y, b.X2, b.Y2) : MakeBezier(b.X1, b.Y1, x, y));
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

    /// <summary>选中且支持缓动的关键帧个数 (BPM、离散属性的关键帧不计)。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasKeyframes))]
    [NotifyPropertyChangedFor(nameof(HasPendingChange))]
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

    /// <summary>这个属性的关键帧能否设置缓动: BPM 固定为定格, 离散值 (种类、开关) 不插值。</summary>
    public static bool SupportsEasing(IAnimatedProperty property) =>
        property is not TempoProperty && (property.ValueType == typeof(double) || property.ValueType == typeof(Vec2));

    private void OnSelectionChanged()
    {
        if (_selfSelecting) return;
        var now = Timeline.SelectedKeyframes.ToHashSet();
        bool changed = !now.SetEquals(_lastSelection);
        _lastSelection = now;
        RefreshSelectionInfo();
        // 只有关键帧选择真的变了才载入 (选图层等也会触发 SelectionChanged, 不能冲掉正在编辑的曲线)
        if (changed && !_editing && SelectedEasing is { } e) SetCurveCore(e);
    }

    private void RefreshSelectionInfo()
    {
        var all = Timeline.SelectedKeyframes;
        var eligible = all.Where(r => SupportsEasing(r.Property)).ToList();
        int ignored = all.Count - eligible.Count;
        var distinct = eligible.Select(r => r.Keyframe.Easing).Distinct().ToList();

        EligibleCount = eligible.Count;
        IsMixed = distinct.Count > 1;
        SelectedEasing = distinct.Count == 1 ? distinct[0] : null;
        string text = eligible.Count == 0
            ? ignored > 0 ? "选中的关键帧不支持缓动 (BPM、离散属性)" : "未选中关键帧"
            : $"{eligible.Count} 个关键帧: {(IsMixed ? "多个" : EasingPresets.DisplayName(distinct[0]))}";
        if (eligible.Count > 0 && ignored > 0) text += $" (另有 {ignored} 个不支持缓动)";
        SelectionText = text;
        ApplyCommand.NotifyCanExecuteChanged();
    }

    private void SelectSelf(IEnumerable<KeyframeRef> refs)
    {
        _selfSelecting = true;
        try { Timeline.SelectKeyframes(refs); }
        finally { _selfSelecting = false; }
        _lastSelection = Timeline.SelectedKeyframes.ToHashSet();
    }

    /// <summary>
    /// 把 <paramref name="curve"/> 写入所有选中且支持缓动的关键帧, 作为一条命令。
    /// 关键帧是不可变记录, 修改即替换: 先把选择换成新关键帧再执行 (执行后时间线会清理失效的选择)。
    /// </summary>
    private bool ApplyCore(Easing curve, string description, string? mergeKey)
    {
        var changes = new List<KeyframeChange>();
        var selection = new List<KeyframeRef>();
        foreach (var r in Timeline.SelectedKeyframes)
        {
            if (!SupportsEasing(r.Property) || r.Keyframe.Easing.Equals(curve))
            {
                selection.Add(r);
                continue;
            }
            var nk = r.Keyframe.WithEasing(curve);
            changes.Add(new KeyframeChange(r.Property, r.Keyframe, nk));
            selection.Add(new KeyframeRef(r.Property, nk));
        }
        if (changes.Count == 0) return false;
        SelectSelf(selection);
        Session.Execute(new KeyframesCommand(description, changes, mergeKey));
        return true;
    }

    /// <summary>把当前曲线应用到选中的关键帧 (一步撤销)。</summary>
    [RelayCommand(CanExecute = nameof(HasKeyframes))]
    private void Apply()
    {
        if (_editing) return;
        ApplyCore(_curve, "应用缓动", null);
    }

    // ================= 复制 / 粘贴 =================

    /// <summary>复制当前曲线: 面板内部保存一份, 同时把文本形式放进系统剪贴板。</summary>
    [RelayCommand]
    private async Task Copy()
    {
        _copied = _curve;
        Message = await _clipboard.SetTextAsync(EasingText.Format(_curve)) ? "" : "无法写入系统剪贴板 (仅在本窗口内可粘贴)";
    }

    /// <summary>
    /// 粘贴: 系统剪贴板里是可识别的缓动文本就用它 (与内部复制的一致时用内部那份, 保留完整精度), 否则用内部复制的。
    /// 设为当前曲线并应用到选中的关键帧。
    /// </summary>
    [RelayCommand]
    private async Task Paste()
    {
        var text = await _clipboard.GetTextAsync();
        Easing? easing = _copied;
        if (EasingText.TryParse(text, out var parsed) && (_copied is null || EasingText.Format(_copied) != text!.Trim()))
            easing = parsed;
        if (easing is null)
        {
            Message = "剪贴板里没有可识别的缓动";
            return;
        }
        Message = "";
        if (_editing) return;
        SetCurveCore(easing);
        ApplyCore(easing, "粘贴缓动", null);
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

    // ================= 收藏 =================
    // 用户自己的曲线集合 (可修改的自定义预设): 任何类型的缓动都能收藏, 可改名、删除、调整顺序。
    // 文件里的顺序即显示顺序。

    public ObservableCollection<EasingFavorite> Favorites { get; }

    public string FavoritesPath => _store.FilePath;

    /// <summary>选中的收藏: 选中时载入它的曲线, 并把名字放进名称框 (便于重命名)。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RenameFavoriteCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteFavoriteCommand))]
    [NotifyCanExecuteChangedFor(nameof(MoveFavoriteUpCommand))]
    [NotifyCanExecuteChangedFor(nameof(MoveFavoriteDownCommand))]
    private EasingFavorite? _selectedFavorite;

    /// <summary>名称框: 收藏或重命名时用的名字。</summary>
    [ObservableProperty] private string _favoriteName = "";

    partial void OnSelectedFavoriteChanged(EasingFavorite? value)
    {
        if (value is null || _loadingFavorite) return;
        FavoriteName = value.Name;
        UseCurve(value.Easing);
    }

    private bool HasSelectedFavorite() => SelectedFavorite is not null;

    /// <summary>使用收藏 (再次点击已选中的收藏时也重新载入, 选择没变不会触发 <see cref="SelectedFavorite"/>)。</summary>
    public void UseFavorite(EasingFavorite favorite)
    {
        if (!Favorites.Contains(favorite)) return;
        FavoriteName = favorite.Name;
        UseCurve(favorite.Easing);
    }

    /// <summary>把当前曲线存为收藏 (名称框为空时自动命名)。</summary>
    [RelayCommand]
    private void AddFavorite() => AddFavorite(FavoriteName);

    public EasingFavorite AddFavorite(string? name)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name) || Favorites.Any(f => f.Name == name)) name = UniqueName(string.IsNullOrEmpty(name) ? "收藏" : name);
        var f = new EasingFavorite(name, _curve);
        Favorites.Add(f);
        SaveFavorites();
        _loadingFavorite = true;
        try { SelectedFavorite = f; }
        finally { _loadingFavorite = false; }
        FavoriteName = f.Name;
        return f;
    }

    private string UniqueName(string stem)
    {
        for (int i = 1; ; i++)
        {
            var n = $"{stem} {i}";
            if (Favorites.All(f => f.Name != n)) return n;
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelectedFavorite))]
    private void RenameFavorite()
    {
        if (SelectedFavorite is { } f) RenameFavorite(f, FavoriteName);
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

    [RelayCommand(CanExecute = nameof(HasSelectedFavorite))]
    private void DeleteFavorite()
    {
        if (SelectedFavorite is { } f) DeleteFavorite(f);
    }

    public void DeleteFavorite(EasingFavorite favorite)
    {
        if (!Favorites.Remove(favorite)) return;
        if (ReferenceEquals(SelectedFavorite, favorite)) SelectedFavorite = null;
        SaveFavorites();
    }

    [RelayCommand(CanExecute = nameof(CanMoveFavoriteUp))]
    private void MoveFavoriteUp()
    {
        if (SelectedFavorite is { } f) MoveFavorite(f, -1);
    }

    [RelayCommand(CanExecute = nameof(CanMoveFavoriteDown))]
    private void MoveFavoriteDown()
    {
        if (SelectedFavorite is { } f) MoveFavorite(f, +1);
    }

    private bool CanMoveFavoriteUp() => SelectedFavorite is { } f && Favorites.IndexOf(f) > 0;

    private bool CanMoveFavoriteDown() => SelectedFavorite is { } f && Favorites.IndexOf(f) is var i && i >= 0 && i < Favorites.Count - 1;

    /// <summary>把收藏移动 <paramref name="delta"/> 位 (负数向上), 超出范围时停在两端。返回是否移动了。</summary>
    public bool MoveFavorite(EasingFavorite favorite, int delta)
    {
        int from = Favorites.IndexOf(favorite);
        if (from < 0) return false;
        int to = Math.Clamp(from + delta, 0, Favorites.Count - 1);
        if (to == from) return false;
        var selected = SelectedFavorite;
        // 列表控件可能把 Move 当作删除 + 插入而清掉选择: 移动期间不载入曲线, 移完恢复选择
        _loadingFavorite = true;
        try
        {
            Favorites.Move(from, to);
            SelectedFavorite = selected;
        }
        finally { _loadingFavorite = false; }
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
/// X 限制在 [0,1]; 当前曲线不是贝塞尔时显示 "—", 修改时先转为贝塞尔。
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

    public string DisplayText => Value is { } v ? TimeFormat.Number(v) : "—";

    public string EditText => TimeFormat.Number(Value ?? Base);

    public double ScrubStep => 0.005;

    private double Base => _index switch
    {
        0 => _owner.BaseBezier().X1,
        1 => _owner.BaseBezier().Y1,
        2 => _owner.BaseBezier().X2,
        _ => _owner.BaseBezier().Y2,
    };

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
