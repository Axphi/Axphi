using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Editing;
using Axphi.Presentation.Preview;
using Axphi.Presentation.Services;
using Axphi.Presentation.Timeline;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.LineEditor;

/// <summary>
/// 判定线编辑区里一个 note 的显示数据 (按打击时间排序)。<see cref="X"/> 是打击时刻的横向位置 (头画在这里);
/// <see cref="XMoves"/>: Hold 的横向位置在按住期间会变 (身体沿 X(t) 画, 见 <see cref="LineEditorViewModel.HoldPathOf"/>)。
/// </summary>
public readonly record struct EditorNote(
    Note Note, double HitMs, double EndMs, double X, NoteKind Kind, bool IsHold, bool IsFake, bool IsMultiHit, bool XMoves = false);

/// <summary>
/// 编辑区里的一条网格线。Level: 0 细分, 1 拍, 2 小节。<see cref="Covered"/>: 母尺的线在别的显示尺 (连音尺等) 的范围里, 不画线 (小节线只写小节号)。
/// </summary>
public readonly record struct EditorGridLine(double Y, int Level, string? Label, bool Covered = false);

/// <summary>中间区域的布局。</summary>
public enum CenterLayout
{
    /// <summary>只有预览。</summary>
    Preview,
    /// <summary>判定线编辑区叠在预览上。</summary>
    Overlay,
    /// <summary>预览与编辑区左右并排。</summary>
    Split,
}

/// <summary>
/// 判定线编辑区 (放 note 的地方, 与 UI 框架无关): 把一条判定线"摊平"显示,
/// 横向是 note 的位置 X (±8 是画面宽度; 两侧画面外也可以放, 见 <see cref="EditableHalfRange"/>; 按横向分割吸附), 纵向是时间 (线性, 向上为未来; 游标时刻落在判定线上)。
/// 编辑的是时间线上选中的那条判定线。指针交互见 Interaction 部分。
/// <para>并排模式下横向撑满面板; 叠加模式下横向与预览的缩放、平移一致 (note 宽度和预览里画出来的一样)。</para>
/// </summary>
public sealed partial class LineEditorViewModel : ObservableObject
{
    /// <summary>鼠标是否在编辑区里 (由界面在进入 / 离开时设置)。决定 R 是放 Flick 还是显示旋转。</summary>
    public bool IsPointerInside { get; set; }

    /// <summary>画面宽度的一半 (note 的 X 单位; 判定线在画面中心、不旋转时, ±8 就是画面左右边缘)。</summary>
    public const double HalfRange = 8;

    /// <summary>可编辑范围在最远的 note 外再留多少 (单位): 放在边上的 note 让范围继续往外扩。</summary>
    public const double EditableMargin = HalfRange;
    public const double MinPxPerMs = 0.02;
    public const double MaxPxPerMs = 2;
    public const int MinDivisions = 1;
    public const int MaxDivisions = 64;

    private List<EditorNote>? _notes;

    public LineEditorViewModel(DocumentSession session, Playhead playhead, TimeGrid grid, SelectionService layers, TimelineViewModel timeline,
        NoteSelection selection, PreviewViewModel? preview = null, UserPreferences? preferences = null)
    {
        Session = session;
        Preferences = preferences ?? timeline.Preferences;
        Playhead = playhead;
        Grid = grid;
        Timeline = timeline;
        Selection = selection;
        Preview = preview;
        playhead.PropertyChanged += (_, _) => Invalidate();
        selection.Changed += (_, _) =>
        {
            Invalidate();
            RefreshAnchorMode();
        };
        session.ModelChanged += (_, _) =>
        {
            _notes = null;
            RefreshAnchorMode();
            if (ActiveLine is { } l && session.Chart.FindLine(l.Id) is null) ActiveLine = null;
            Invalidate();
        };
        layers.Changed += (_, _) =>
        {
            // 时间线 (或预览) 上正好选了一条判定线时, 编辑它
            var lines = layers.Lines.Take(2).ToList();
            if (lines.Count == 1) ActiveLine = lines[0];
        };
        timeline.EditLineRequested += (_, line) => OpenFor(line);
        timeline.StopEditLineRequested += (_, _) => Layout = CenterLayout.Preview;
        // 坐标写法改了: 放置预览旁的 x 按新写法显示
        Preferences.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(UserPreferences.Coordinates)) RefreshGhost();
        };
        grid.Snapper.EnabledChanged += (_, _) => OnPropertyChanged(nameof(PlacementHint));
        ActiveLine = session.Chart.Lines.FirstOrDefault();
        session.DocumentReplaced += (_, _) =>
        {
            ActiveLine = session.Chart.Lines.FirstOrDefault();
            OnWaveformSettingsReplaced();
        };
        timeline.Audio.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Audio.AudioTrack.Peaks)) OnWaveformDataChanged();
        };
    }

    public DocumentSession Session { get; }
    public Playhead Playhead { get; }

    /// <summary>时间网格 (吸附、显示尺、游标的落点; 和时间线共用)。</summary>
    public TimeGrid Grid { get; }
    public TimelineViewModel Timeline { get; }
    public NoteSelection Selection { get; }

    /// <summary>预览 (叠加模式下共用它的横向缩放与平移); 可以为 null。</summary>
    public PreviewViewModel? Preview { get; }

    /// <summary>本机的使用习惯设置 (滚轮方向等)。</summary>
    public UserPreferences Preferences { get; }

    public RulerGraph Rulers => Session.Chart.Rulers;

    public event EventHandler? Invalidated;

    public void Invalidate() => Invalidated?.Invoke(this, EventArgs.Empty);

    /// <summary>正在编辑的判定线。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    private JudgeLine? _activeLine;

    partial void OnActiveLineChanged(JudgeLine? value)
    {
        CancelPendingHold();
        _notes = null;
        SyncTimelineEditingLine();
        Invalidate();
    }

    /// <summary>告诉时间线正在编辑哪条线 (轨道头上高亮它的编辑按钮)。</summary>
    private void SyncTimelineEditingLine() => Timeline.EditingLine = IsVisible ? ActiveLine : null;

    public string Title => ActiveLine is { } l ? $"编辑: {l.Name}" : "在时间线上选择一条判定线";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    private CenterLayout _layout = CenterLayout.Preview;

    public bool IsVisible => Layout != CenterLayout.Preview;

    partial void OnLayoutChanged(CenterLayout value)
    {
        OnPropertyChanged(nameof(IsVisible));
        SyncTimelineEditingLine();
        CancelPendingHold();
        Ghost = null;
        GhostLabel = null;
        Invalidate();
    }

    [RelayCommand]
    private void SetLayout(CenterLayout layout) => Layout = layout;

    /// <summary>切换: 预览 ↔ 叠加编辑。</summary>
    [RelayCommand]
    private void ToggleOverlay() => Layout = Layout == CenterLayout.Overlay ? CenterLayout.Preview : CenterLayout.Overlay;

    [RelayCommand]
    private void ToggleSplit() => Layout = Layout == CenterLayout.Split ? CenterLayout.Preview : CenterLayout.Split;

    /// <summary>
    /// 编辑这条判定线: 设为当前编辑的线, 编辑区没打开时以叠加模式打开 (已经并排时保持并排)。
    /// 时间线轨道头的编辑按钮和右键菜单走这里。
    /// </summary>
    public void OpenFor(JudgeLine line)
    {
        if (Session.Chart.FindLine(line.Id) is null) return;
        ActiveLine = line;
        if (Layout == CenterLayout.Preview) Layout = CenterLayout.Overlay;
        OpenRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>请求视图把焦点交给编辑区 (这样 Esc、Delete 直接作用于它)。</summary>
    public event EventHandler? OpenRequested;

    // ================= 放置设置 =================

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlacementName))]
    private NoteKind _placementKind = NoteKind.Tap;

    public string PlacementName => ValueFormat.KindName(PlacementKind);

    [RelayCommand]
    private void SetPlacementKind(NoteKind kind)
    {
        if (PlacementKind == kind) OnPropertyChanged(nameof(PlacementKind)); // 让工具条按钮的选中状态复位
        else PlacementKind = kind;
        CancelPendingHold();
        OnPropertyChanged(nameof(PlacementHint));
        Invalidate();
    }

    /// <summary>横向分割数 (把 16 个单位等分, 1~64), 放置和拖动时按它吸附。</summary>
    public int XDivisions
    {
        get => _xDivisions;
        set
        {
            int clamped = Math.Clamp(value, MinDivisions, MaxDivisions);
            if (SetProperty(ref _xDivisions, clamped)) Invalidate();
            else if (clamped != value) OnPropertyChanged(); // 超出范围被夹住时, 让输入框显示夹住后的值
        }
    }

    private int _xDivisions = 16;

    /// <summary>时间吸附用时间网格的吸附器 (节拍细分与开关和时间线一致)。</summary>
    public Snapper Snapper => Grid.Snapper;

    // ================= 视口与坐标 =================

    public double ViewportWidth { get; private set; } = 600;
    public double ViewportHeight { get; private set; } = 400;

    [ObservableProperty] private double _pxPerMs = DefaultPxPerMs;

    partial void OnPxPerMsChanged(double value)
    {
        OnPropertyChanged(nameof(ViewZoomText));
        Invalidate();
    }

    public void SetViewport(double w, double h)
    {
        ViewportWidth = Math.Max(1, w);
        ViewportHeight = Math.Max(1, h);
        Invalidate();
    }

    /// <summary>判定线 (游标时刻) 在视图中的 y: 默认在下方 82% 处, 加上纵向平移 (中键拖动 / 缩放锚点, 同旧版)。</summary>
    public double JudgeY => ViewportHeight * 0.82 + _panY;

    /// <summary>纵向平移 (像素): 只移动视图 (判定线与 note 一起上下移动), 不改变游标时刻。</summary>
    private double _panY;

    /// <summary>
    /// 横向每单位多少像素: ±8 撑满面板 (两边各留半个单位) 再乘以编辑区自己的缩放。
    /// <para>叠加模式也用编辑区自己的视图: 编辑区里的缩放、平移只作用于编辑区, 不带动后面的预览。</para>
    /// </summary>
    public double PxPerUnit => ViewportWidth / (HalfRange * 2 + 1) * _viewZoom;

    /// <summary>x = 0 在屏幕上的位置 (随编辑区自己的横向平移)。</summary>
    private double OriginX => ViewportWidth / 2 - _viewPanX * PxPerUnit;

    public const double DefaultPxPerMs = 0.25;
    /// <summary>横向缩放的范围: 最小时 (并排、默认面板宽) 大约看得到 ±34 单位, 方便在画面外两侧摆 note。</summary>
    public const double MinViewZoom = 0.25, MaxViewZoom = 4;

    // 编辑区自己的横向视图 (叠加、并排模式共用; 与预览无关)
    private double _viewZoom = 1, _viewPanX;

    /// <summary>视图缩放 (相对默认时间密度), 显示在工具条上。</summary>
    public string ViewZoomText => $"{PxPerMs / DefaultPxPerMs * 100:0}%";

    /// <summary>鼠标滚轮每格拖动时间的刻度数 (设置里可改, 默认 2; 刻度同时间线 ← / → 一次移动的量)。</summary>
    public int WheelTicks => Preferences.LineEditorWheelTicks;

    /// <summary>
    /// 平滑滚动 (触摸板双指滑动等, 滚动量不是整格) 拖动时间时每单位滚动量移动的像素, 以及 Shift + 滚轮 / 横向滚动平移时每格的像素
    /// (同旧版的默认值: WPF 的一格 120 × 0.2)。
    /// </summary>
    public const double SmoothScrollPx = 24;

    /// <summary>Ctrl / Alt + 滚轮每格的缩放倍数 (设置里可改, 默认 1.1, 同旧版)。</summary>
    public double WheelZoomStep => Preferences.LineEditorZoomStep;

    /// <summary>
    /// 整体缩放 (同旧版): 以指针 (<paramref name="anchorX"/>, <paramref name="anchorY"/>) 为中心, 横向与时间一起缩放,
    /// 指针下的位置和时刻不动 (判定线随之上下移动); 不给 <paramref name="anchorY"/> 时以判定线为中心。
    /// </summary>
    public void ZoomView(double factor, double anchorX, double? anchorY = null)
    {
        // 两个方向用同一个倍数, 先按两边的上下限一起夹住: 任何一边到头就整体停下
        // (以前各自夹住: 横向到头后时间还在缩放, 看起来像变成了 Alt+滚轮)
        if (!(factor > 0) || !double.IsFinite(factor)) return;
        double lo = Math.Max(MinPxPerMs / PxPerMs, MinViewZoom / _viewZoom);
        double hi = Math.Min(MaxPxPerMs / PxPerMs, MaxViewZoom / _viewZoom);
        factor = Math.Clamp(factor, Math.Min(lo, 1), Math.Max(hi, 1));
        if (Math.Abs(factor - 1) < 1e-12) return;
        double wx = ScreenToX(anchorX);
        PxPerMs = Math.Clamp(PxPerMs * factor, MinPxPerMs, MaxPxPerMs);
        ZoomPanY(factor, anchorY);
        _viewZoom = Math.Clamp(_viewZoom * factor, MinViewZoom, MaxViewZoom);
        _viewPanX = wx - (anchorX - ViewportWidth / 2) / PxPerUnit;
        RefreshGhost();
        Invalidate();
    }

    /// <summary>时间密度变为 <paramref name="factor"/> 倍后, 让 <paramref name="anchorY"/> 处的时刻留在原地 (挪动判定线)。</summary>
    private void ZoomPanY(double factor, double? anchorY)
    {
        if (anchorY is not { } ay) return;
        _panY -= (ay - JudgeY) * (factor - 1);
    }

    /// <summary>横向平移 (像素, 内容跟着指针走)。</summary>
    private void PanX(double dx)
    {
        if (dx == 0) return;
        _viewPanX -= dx / PxPerUnit;
        Invalidate();
    }

    /// <summary>视图恢复默认 (时间密度、横向缩放与平移、纵向平移)。</summary>
    [RelayCommand]
    private void ResetView()
    {
        PxPerMs = DefaultPxPerMs;
        _viewZoom = 1;
        _viewPanX = 0;
        _panY = 0;
        Invalidate();
    }

    public double XToScreen(double x) => OriginX + x * PxPerUnit;
    public double ScreenToX(double sx) => (sx - OriginX) / PxPerUnit;
    public double MsToY(double ms) => JudgeY - (ms - Playhead.Ms) * PxPerMs;
    public double YToMs(double y) => Playhead.Ms + (JudgeY - y) / PxPerMs;

    public double NoteScreenWidth => Core.Scene.SceneMetrics.NoteWidth * PxPerUnit;

    /// <summary>
    /// 可编辑的横向范围 (±, note 的 X 单位): 至少是画面宽度的两倍 (±16), 并且自动扩到这条线上最远的 note 外再留
    /// <see cref="EditableMargin"/>; 放置、拖动 note 时横向夹在这个范围里。
    /// <para>画面外的 note 是合法的 (做特效用); 在范围边上放一个 note, 范围就跟着往外扩, 可以一直往外放。</para>
    /// </summary>
    public double EditableHalfRange
    {
        get
        {
            double far = 0;
            foreach (var n in Notes)
                if (double.IsFinite(n.X)) far = Math.Max(far, Math.Abs(n.X));
            return Math.Max(HalfRange * 2, far + EditableMargin);
        }
    }

    /// <summary>
    /// 横向吸附: 夹到可编辑范围 (<see cref="EditableHalfRange"/>) 里; 吸附时落到横向分割线上
    /// (分割线从 -8 开始每 16/分割数 一条, 画面外接着往两边延伸, 和画出来的网格一致)。
    /// </summary>
    public double SnapX(double x, bool snap)
    {
        double range = EditableHalfRange;
        x = Math.Clamp(x, -range, range);
        if (!snap) return Math.Round(x, 3);
        double step = HalfRange * 2 / Math.Max(1, XDivisions);
        double snapped = -HalfRange + Math.Round((x + HalfRange) / step) * step;
        if (Math.Abs(snapped) > range) snapped -= Math.Sign(snapped) * step; // 范围边上不在分割线上时取里面那条
        return Math.Round(snapped, 6);
    }

    /// <summary>
    /// 时间吸附到编辑区网格上的线: 显示尺的刻度 (母尺是节拍细分; 连音尺等的范围里是它们的刻度, 见 <see cref="DisplayRulerMap"/>), 取最近的;
    /// 不吸附时落到显示尺最近的刻度上 (母尺是最小单位)。
    /// </summary>
    public TimeRef SnapTime(double ms, bool snap) =>
        snap ? Snapper.Snap(ms, Rulers, 1, thresholdPx: double.PositiveInfinity) : Snapper.Place(ms, Rulers);

    /// <summary>可见范围内派生尺子 (连音) 是显示尺的那几段里的刻度 y (含两端); 刻度间距小于 6 像素的尺子不画。</summary>
    public List<double> DerivedRulerGrid()
    {
        var result = new List<double>();
        double msBottom = YToMs(ViewportHeight + 10), msTop = YToMs(-10);
        double lo = Math.Min(msBottom, msTop), hi = Math.Max(msBottom, msTop);
        var display = Snapper.DisplayMap(Rulers);
        foreach (var span in display.Spans)
        {
            if (span.Ruler.IsRoot || span.EndMs < lo || span.StartMs > hi || Rulers.Find(span.Ruler) is not { } r) continue;
            double s = Rulers.ToMs(r.Start), e = Rulers.ToMs(r.End);
            if (!double.IsFinite(s) || !double.IsFinite(e) || Math.Abs(MsToY(e) - MsToY(s)) / Math.Max(1, r.Segments) < 6) continue;
            if (display.TicksIn(span, lo, hi, 1) is { } ticks) result.AddRange(ticks.Select(t => MsToY(t.Ms)));
        }
        return result;
    }

    /// <summary>
    /// 滚轮 (缩放每格 <see cref="WheelZoomStep"/> 倍, 在设置里): Ctrl 以指针为中心整体缩放 (横向与时间一起),
    /// Alt 以指针为中心只缩放时间密度, Shift 横向平移 (每格 <see cref="SmoothScrollPx"/> 像素), 否则拖动时间 (移动游标, 向上滚 = 往后;
    /// 设置里打开 <see cref="UserPreferences.ReverseLineEditorWheel"/> 后反过来):
    /// 鼠标滚轮 (滚动量是整格) 每格移动 <see cref="WheelTicks"/> 个刻度; 触摸板等平滑滚动 (不是整格) 按像素连续移动,
    /// 每单位滚动量 <see cref="SmoothScrollPx"/> 像素 (同以前)。
    /// </summary>
    public void Wheel(double deltaY, bool ctrl, bool shift = false, bool alt = false, double? anchorX = null, double? anchorY = null)
    {
        if (ctrl)
        {
            ZoomView(Math.Pow(WheelZoomStep, deltaY), anchorX ?? ViewportWidth / 2, anchorY);
            return;
        }
        if (alt)
        {
            double before = PxPerMs;
            PxPerMs = Math.Clamp(PxPerMs * Math.Pow(WheelZoomStep, deltaY), MinPxPerMs, MaxPxPerMs);
            ZoomPanY(PxPerMs / before, anchorY);
            RefreshGhost();
            Invalidate();
            return;
        }
        if (shift)
        {
            PanX(deltaY * SmoothScrollPx);
            return;
        }
        int sign = Preferences.ReverseLineEditorWheel ? -1 : 1;
        if (WholeNotches(deltaY) is { } notches) StepTicks(sign * notches * WheelTicks);
        else ScrollTime(sign * deltaY * SmoothScrollPx);
    }

    /// <summary>
    /// 滚动量是整格 (鼠标滚轮: 一格 = 1, 快速滚动时一次可能是几格) 时返回格数, 否则 (触摸板等平滑滚动的小数) 返回 null。
    /// </summary>
    internal static int? WholeNotches(double delta)
    {
        double r = Math.Round(delta);
        return r != 0 && Math.Abs(delta - r) < 1e-6 && Math.Abs(r) <= 1000 ? (int)r : null;
    }

    /// <summary>
    /// 时间移动 <paramref name="ticks"/> 个刻度 (正数 = 往后; 刻度同时间线 ← / →, 不在刻度上时第一步先落到刻度上)。播放中先暂停。
    /// </summary>
    private void StepTicks(int ticks)
    {
        if (ticks == 0) return;
        if (Timeline.Playback.IsPlaying) Timeline.Playback.Pause();
        Grid.StepTick(ticks);
        RefreshGhost();
    }

    /// <summary>↑: 时间移动一个刻度, 方向同滚轮向上一格 (默认往后; 打开"反转滚轮方向"后往前)。只在判定线编辑模式里 (快捷键)。</summary>
    [RelayCommand]
    private void TickUp() => StepTicks(Preferences.ReverseLineEditorWheel ? -1 : 1);

    /// <summary>↓: 同 <see cref="TickUpCommand"/> 反方向 (同滚轮向下一格)。</summary>
    [RelayCommand]
    private void TickDown() => StepTicks(Preferences.ReverseLineEditorWheel ? 1 : -1);

    /// <summary>
    /// 中键拖动 (同旧版): 平移视图, 内容跟着指针走, 与缩放无关 (1 像素对 1 像素)。
    /// 横向平移 note 位置 (只动编辑区, 不带动预览), 纵向把判定线连同 note 一起上下移动; 不改变游标时刻。
    /// </summary>
    public void PanByPixels(double dx, double dy)
    {
        PanX(dx);
        if (dy == 0) return;
        _panY += dy;
        Invalidate();
    }

    /// <summary>游标移动 <paramref name="px"/> 像素对应的时间 (正数 = 往后)。播放中先暂停。</summary>
    /// <summary>横向滚动 (触摸板双指左右滑、鼠标的横向滚轮): 横向平移视图, 方向同时间轴。</summary>
    public void HorizontalWheel(double deltaX) => PanX(deltaX * SmoothScrollPx);

    /// <summary>触摸板双指捏合: 以指针为中心缩放 (同 Ctrl+滚轮)。</summary>
    public void Magnify(double factor, double anchorX, double anchorY) => ZoomView(factor, anchorX, anchorY);

    private void ScrollTime(double px)
    {
        if (Timeline.Playback.IsPlaying) Timeline.Playback.Pause();
        // 游标是离散的 (最小单位): 连续的小步滚动先累积在未取整的时刻上, 否则每步都被取整回原处
        double basis = !double.IsNaN(_scrollRawMs) && Playhead.Ms == _scrollQuantizedMs ? _scrollRawMs : Playhead.Ms;
        _scrollRawMs = Grid.ClampTime(basis + px / PxPerMs);
        Playhead.Ms = _scrollQuantizedMs = Grid.ClampTime(Grid.QuantizeTime(_scrollRawMs));
        RefreshGhost();
    }

    private double _scrollRawMs = double.NaN, _scrollQuantizedMs;

    // ================= 绘制数据 =================

    /// <summary>当前判定线的 note (按打击时间排序, 谱面修改后重建)。</summary>
    public IReadOnlyList<EditorNote> Notes => _notes ??= BuildNotes();

    private List<EditorNote> BuildNotes()
    {
        if (ActiveLine is not { } line) return [];
        var chart = Session.Chart;
        var time = chart.Rulers;
        var counts = new Dictionary<long, int>();
        foreach (var l in chart.Lines)
            foreach (var n in l.Notes)
            {
                double hit = time.ToMs(n.HitTime);
                if (n.Properties.IsFake.Evaluate(hit, time)) continue;
                long key = (long)Math.Round(hit * 2);
                counts[key] = counts.GetValueOrDefault(key) + 1;
            }

        var list = new List<EditorNote>(line.Notes.Count);
        foreach (var n in line.Notes)
        {
            double hit = time.ToMs(n.HitTime);
            var kind = n.JudgedKind(time);
            bool hold = kind == NoteKind.Hold && n.HoldEnd is not null;
            double end = hold ? Math.Max(hit, time.ToMs(n.HoldEnd!.Value)) : hit;
            bool fake = n.Properties.IsFake.Evaluate(hit, time);
            double x = n.Properties.Position.Evaluate(hit, time).X;
            list.Add(new EditorNote(n, hit, end, x, kind, hold, fake,
                !fake && counts.GetValueOrDefault((long)Math.Round(hit * 2)) > 1, hold && XVaries(n, hit, end, x)));
        }
        list.Sort((a, b) => a.HitMs.CompareTo(b.HitMs));
        return list;
    }

    // ================= 横向移动的 Hold =================

    /// <summary>判断 Hold 的横向位置在 [打击, 结束] 里是否会变时, 除了关键帧再均匀取这么多个点 (表达式等)。</summary>
    private const int VaryProbeCount = 32;

    /// <summary>画横向移动的 Hold 身体时, 可见范围里每隔这么多像素采样一次。</summary>
    public const double HoldPathStepPx = 3;

    /// <summary>位置有动画 (关键帧或表达式) 且在 [打击, 结束] 里横向位置真的变了。</summary>
    private bool XVaries(Note note, double hit, double end, double x0)
    {
        var pos = note.Properties.Position;
        if (!pos.IsAnimated && !pos.HasActiveExpression) return false;
        foreach (double t in HoldPath.SampleTimes(hit, end, hit, end, (end - hit) / VaryProbeCount, KeyframeTimes(note)))
            if (Math.Abs(pos.Evaluate(t, Rulers).X - x0) > 1e-9) return true;
        return false;
    }

    private IReadOnlyList<double> KeyframeTimes(Note note) => note.Properties.Position.IsAnimated ? note.Properties.Position.Resolve(Rulers).Times : [];

    /// <summary>note 在 <paramref name="ms"/> 时的横向位置 (夹在打击 ~ 结束里; 横向不动的 note 就是 <see cref="EditorNote.X"/>)。</summary>
    public double XAt(EditorNote n, double ms) =>
        n.XMoves ? n.Note.Properties.Position.Evaluate(Math.Clamp(ms, n.HitMs, n.EndMs), Rulers).X : n.X;

    /// <summary>
    /// 横向移动的 Hold 的身体: (横向位置, 时刻) 从打击到结束, 在可见的时间范围里每 <see cref="HoldPathStepPx"/> 像素一个点
    /// (另有两端和关键帧, 见 <see cref="HoldPath.SampleTimes"/>)。横向不动的 note 返回 null (画成竖直的)。
    /// </summary>
    public List<(double X, double Ms)>? HoldPathOf(EditorNote n)
    {
        if (!n.XMoves) return null;
        double a = YToMs(ViewportHeight), b = YToMs(0);
        var times = HoldPath.SampleTimes(n.HitMs, n.EndMs, Math.Min(a, b), Math.Max(a, b), HoldPathStepPx / PxPerMs, KeyframeTimes(n.Note));
        var pos = n.Note.Properties.Position;
        var path = new List<(double X, double Ms)>(times.Count);
        foreach (double t in times) path.Add((t == n.HitMs ? n.X : pos.Evaluate(t, Rulers).X, t));
        return path;
    }

    /// <summary>
    /// 横向分割线 (屏幕 x, 是否为主线, X 值): 从 -8 起每 16/分割数 一条, 在可编辑范围内往两边延伸, 只返回视口里的。
    /// </summary>
    public IEnumerable<(double X, bool Major, double Value)> VerticalGrid()
    {
        int div = Math.Max(1, XDivisions);
        int majorEvery = Math.Max(1, div / 4);
        double step = HalfRange * 2 / div, range = EditableHalfRange;
        double lo = Math.Max(-range, ScreenToX(-1)), hi = Math.Min(range, ScreenToX(ViewportWidth + 1));
        long i0 = (long)Math.Ceiling((lo + HalfRange) / step - 1e-9), i1 = (long)Math.Floor((hi + HalfRange) / step + 1e-9);
        if (i1 - i0 > 4096) yield break; // 缩得太小时不画 (不会发生: 横向缩放有下限)
        for (long i = i0; i <= i1; i++)
        {
            double v = Math.Round(-HalfRange + i * step, 9);
            yield return (XToScreen(v), ((i % majorEvery) + majorEvery) % majorEvery == 0, v);
        }
    }

    /// <summary>画面左右边缘 (X = ±8) 与可编辑范围边缘 (±<see cref="EditableHalfRange"/>) 在屏幕上的 x。</summary>
    public (double ScreenLeft, double ScreenRight, double EditableLeft, double EditableRight) HorizontalBounds()
    {
        double range = EditableHalfRange;
        return (XToScreen(-HalfRange), XToScreen(HalfRange), XToScreen(-range), XToScreen(range));
    }

    /// <summary>
    /// 可见时间范围内的节拍线 (按拍号分组: 小节线 2 级, 拍线 1 级, 细分 0 级; 细分最细到吸附器的节拍细分)。
    /// 标签: 小节线是小节号, 拍线是 "小节.拍"。
    /// </summary>
    public List<EditorGridLine> BeatGrid()
    {
        // 最细到吸附细分; 最后是无限冻结时网格画到冻结的那一拍为止 (见 TimeGrid.BeatLines)
        var style = new BeatGridStyle(Math.Max(1, Snapper.BeatDivision), MinPx: 6, LabelPx: 16, Pad: false, FreezeEnds: false);
        return Grid.BeatLines(Rulers, Session.Chart.Meters, YToMs(ViewportHeight + 10), YToMs(-10), MsToY, style)
            .Select(l => new EditorGridLine(MsToY(l.Ms), l.Level switch { 3 => 2, 2 => 1, _ => 0 }, l.Label, l.Covered)).ToList();
    }
}
