using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Editing;
using Axphi.Presentation.Preview;
using Axphi.Presentation.Timeline;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.LineEditor;

/// <summary>判定线编辑区里一个 note 的显示数据 (按打击时间排序)。</summary>
public readonly record struct EditorNote(
    Note Note, double HitMs, double EndMs, double X, NoteKind Kind, bool IsHold, bool IsFake, bool IsMultiHit);

/// <summary>编辑区里的一条网格线。Level: 0 细分, 1 拍, 2 小节。</summary>
public readonly record struct EditorGridLine(double Y, int Level, string? Label);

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
/// 横向是 note 的位置 X (±8, 按横向分割吸附), 纵向是时间 (线性, 向上为未来; 游标时刻落在判定线上)。
/// 编辑的是时间线上选中的那条判定线。指针交互见 Interaction 部分。
/// <para>并排模式下横向撑满面板; 叠加模式下横向与预览的缩放、平移一致 (note 宽度和预览里画出来的一样)。</para>
/// </summary>
public sealed partial class LineEditorViewModel : ObservableObject
{
    public const double HalfRange = 8;
    public const double MinPxPerMs = 0.02;
    public const double MaxPxPerMs = 2;
    public const int MinDivisions = 1;
    public const int MaxDivisions = 64;

    private List<EditorNote>? _notes;

    public LineEditorViewModel(DocumentSession session, Playhead playhead, TimelineViewModel timeline, NoteSelection selection,
        PreviewViewModel? preview = null)
    {
        Session = session;
        Playhead = playhead;
        Timeline = timeline;
        Selection = selection;
        Preview = preview;
        playhead.PropertyChanged += (_, _) => Invalidate();
        if (preview is not null)
            preview.PropertyChanged += (_, e) =>
            {
                // 叠加模式下横向跟着预览的缩放、平移
                if (Layout == CenterLayout.Overlay && e.PropertyName is nameof(PreviewViewModel.Zoom) or nameof(PreviewViewModel.Pan))
                    Invalidate();
            };
        selection.Changed += (_, _) => Invalidate();
        session.ModelChanged += (_, _) =>
        {
            _notes = null;
            if (ActiveLine is { } l && session.Chart.FindLine(l.Id) is null) ActiveLine = null;
            Invalidate();
        };
        timeline.SelectionChanged += (_, _) =>
        {
            // 时间线上正好选了一条判定线时, 编辑它
            var lines = timeline.SelectedLines.Take(2).ToList();
            if (lines.Count == 1) ActiveLine = lines[0];
        };
        timeline.EditLineRequested += (_, line) => OpenFor(line);
        timeline.Snapper.EnabledChanged += (_, _) => OnPropertyChanged(nameof(PlacementHint));
        ActiveLine = session.Chart.Lines.FirstOrDefault();
        session.DocumentReplaced += (_, _) => ActiveLine = session.Chart.Lines.FirstOrDefault();
    }

    public DocumentSession Session { get; }
    public Playhead Playhead { get; }
    public TimelineViewModel Timeline { get; }
    public NoteSelection Selection { get; }

    /// <summary>预览 (叠加模式下共用它的横向缩放与平移); 可以为 null。</summary>
    public PreviewViewModel? Preview { get; }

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

    /// <summary>时间吸附用时间线的吸附器 (节拍细分与开关和时间线一致)。</summary>
    public Snapper Snapper => Timeline.Snapper;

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

    /// <summary>判定线 (游标时刻) 在视图中的 y。</summary>
    public double JudgeY => ViewportHeight * 0.82;

    /// <summary>叠加在预览上 (横向与预览对齐)。</summary>
    private bool FollowsPreview => Layout == CenterLayout.Overlay && Preview is not null;

    /// <summary>
    /// 横向每单位多少像素: 叠加模式下等于预览的比例, 否则 ±8 撑满面板 (两边各留半个单位) 再乘以并排模式自己的缩放。
    /// </summary>
    public double PxPerUnit => FollowsPreview ? Preview!.PixelsPerUnit : ViewportWidth / (HalfRange * 2 + 1) * _splitZoom;

    /// <summary>x = 0 在屏幕上的位置 (叠加模式下随预览平移, 并排模式下随自己的平移)。</summary>
    private double OriginX => FollowsPreview ? ViewportWidth / 2 - Preview!.Pan.X * PxPerUnit : ViewportWidth / 2 - _splitPanX * PxPerUnit;

    public const double DefaultPxPerMs = 0.25;
    public const double MinViewZoom = 0.4, MaxViewZoom = 4;

    // 并排模式的横向视图 (叠加模式下横向跟随预览)
    private double _splitZoom = 1, _splitPanX;

    /// <summary>视图缩放 (相对默认时间密度), 显示在工具条上。</summary>
    public string ViewZoomText => $"{PxPerMs / DefaultPxPerMs * 100:0}%";

    /// <summary>
    /// 整体缩放 (同旧版): 横向以 <paramref name="anchorX"/> 为中心、时间以判定线为中心一起缩放, 视野同时变宽变高。
    /// </summary>
    public void ZoomView(double factor, double anchorX)
    {
        double before = PxPerMs;
        PxPerMs = Math.Clamp(PxPerMs * factor, MinPxPerMs, MaxPxPerMs);
        factor = PxPerMs / before; // 两个方向保持同样的比例
        if (FollowsPreview)
        {
            Preview!.ZoomAt(factor, anchorX, Preview.ViewportHeight / 2);
        }
        else
        {
            double wx = ScreenToX(anchorX);
            _splitZoom = Math.Clamp(_splitZoom * factor, MinViewZoom, MaxViewZoom);
            _splitPanX = wx - (anchorX - ViewportWidth / 2) / PxPerUnit;
        }
        RefreshGhost();
        Invalidate();
    }

    /// <summary>横向平移 (像素, 内容跟着指针走)。</summary>
    private void PanX(double dx)
    {
        if (dx == 0) return;
        if (FollowsPreview) Preview!.PanByPixels(dx, 0);
        else _splitPanX -= dx / PxPerUnit;
        Invalidate();
    }

    /// <summary>视图恢复默认 (时间密度、横向缩放与平移)。</summary>
    [RelayCommand]
    private void ResetView()
    {
        PxPerMs = DefaultPxPerMs;
        _splitZoom = 1;
        _splitPanX = 0;
        if (FollowsPreview) Preview!.ResetViewCommand.Execute(null);
        Invalidate();
    }

    public double XToScreen(double x) => OriginX + x * PxPerUnit;
    public double ScreenToX(double sx) => (sx - OriginX) / PxPerUnit;
    public double MsToY(double ms) => JudgeY - (ms - Playhead.Ms) * PxPerMs;
    public double YToMs(double y) => Playhead.Ms + (JudgeY - y) / PxPerMs;

    public double NoteScreenWidth => Core.Scene.SceneMetrics.NoteWidth * PxPerUnit;

    public double SnapX(double x, bool snap)
    {
        x = Math.Clamp(x, -HalfRange, HalfRange);
        if (!snap) return Math.Round(x, 3);
        double step = HalfRange * 2 / Math.Max(1, XDivisions);
        return Math.Round(Math.Round(x / step) * step, 6);
    }

    /// <summary>时间吸附到节拍细分 (编辑区网格上的线); 不吸附时取自由时间。</summary>
    public TimeRef SnapTime(double ms, bool snap)
    {
        if (!snap) return Snapper.Place(ms, Rulers);
        int div = Math.Max(1, Snapper.BeatDivision);
        double beat = Rulers.ToLocal(RulerId.Beat, ms);
        return TimeRef.Beat(Snapper.Normalize(Math.Round(beat * div) / div));
    }

    /// <summary>
    /// 滚轮: Ctrl 整体缩放 (横向与时间一起, 同旧版), Alt 只缩放时间密度, Shift 横向平移, 否则拖动时间 (移动游标)。
    /// </summary>
    public void Wheel(double deltaY, bool ctrl, bool shift = false, bool alt = false, double? anchorX = null)
    {
        if (ctrl)
        {
            ZoomView(Math.Pow(1.15, deltaY), anchorX ?? ViewportWidth / 2);
            return;
        }
        if (alt)
        {
            PxPerMs = Math.Clamp(PxPerMs * Math.Pow(1.15, deltaY), MinPxPerMs, MaxPxPerMs);
            return;
        }
        if (shift)
        {
            PanX(deltaY * 60);
            return;
        }
        ScrollTime(deltaY * 60);
    }

    /// <summary>
    /// 中键拖动: 内容跟着指针走。纵向拖动时间 (向下拖 = 往后), 横向平移视图 (叠加模式下与预览一起)。
    /// </summary>
    public void PanByPixels(double dx, double dy)
    {
        PanX(dx);
        if (dy != 0) ScrollTime(dy);
    }

    /// <summary>游标移动 <paramref name="px"/> 像素对应的时间 (正数 = 往后)。播放中先暂停。</summary>
    private void ScrollTime(double px)
    {
        if (Timeline.Playback.IsPlaying) Timeline.Playback.Pause();
        // 游标是离散的 (最小单位): 连续的小步滚动先累积在未取整的时刻上, 否则每步都被取整回原处
        double basis = !double.IsNaN(_scrollRawMs) && Playhead.Ms == _scrollQuantizedMs ? _scrollRawMs : Playhead.Ms;
        _scrollRawMs = Timeline.ClampTime(basis + px / PxPerMs);
        Playhead.Ms = _scrollQuantizedMs = Timeline.ClampTime(Timeline.QuantizeTime(_scrollRawMs));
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
            list.Add(new EditorNote(n, hit, end, n.Properties.Position.Evaluate(hit, time).X, kind, hold, fake,
                !fake && counts.GetValueOrDefault((long)Math.Round(hit * 2)) > 1));
        }
        list.Sort((a, b) => a.HitMs.CompareTo(b.HitMs));
        return list;
    }

    /// <summary>横向分割线 (x 坐标, 是否为主线)。</summary>
    public IEnumerable<(double X, bool Major, double Value)> VerticalGrid()
    {
        int div = Math.Max(1, XDivisions);
        int majorEvery = Math.Max(1, div / 4);
        for (int i = 0; i <= div; i++)
        {
            double v = -HalfRange + i * HalfRange * 2 / div;
            yield return (XToScreen(v), i % majorEvery == 0, v);
        }
    }

    /// <summary>可见时间范围内的节拍线 (细分按吸附器的节拍细分)。</summary>
    public List<EditorGridLine> BeatGrid()
    {
        var result = new List<EditorGridLine>();
        double msBottom = YToMs(ViewportHeight + 10), msTop = YToMs(-10);
        double b0 = Math.Floor(Rulers.ToLocal(RulerId.Beat, msBottom)), b1 = Math.Ceiling(Rulers.ToLocal(RulerId.Beat, msTop));
        int div = Math.Max(1, Snapper.BeatDivision);
        double beatPx = (b1 - b0) > 0 ? (MsToY(Rulers.ToMs(TimeRef.Beat(b0))) - MsToY(Rulers.ToMs(TimeRef.Beat(b1)))) / (b1 - b0) : 0;
        if (!(beatPx > 0)) return result;
        while (div > 1 && beatPx / div < 6) div /= 2;
        int guard = 0;
        for (double k = b0 * div; k <= b1 * div && guard++ < 5000; k++)
        {
            double beat = k / div;
            double y = MsToY(Rulers.ToMs(TimeRef.Beat(beat)));
            bool isBeat = k % div == 0;
            bool isBar = isBeat && Math.Abs(beat % 4) < 1e-9;
            result.Add(new EditorGridLine(y, isBar ? 2 : isBeat ? 1 : 0, isBeat ? TimeFormat.Beat(beat) : null));
        }
        return result;
    }
}
