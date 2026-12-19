using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Audio;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Editing;
using Axphi.Presentation.Input;
using Axphi.Presentation.Preview;
using Axphi.Presentation.Services;
using Axphi.Presentation.Timeline.Gestures;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.Timeline;

/// <summary>
/// 时间线上的一条网格线或刻度。拍网格的 Level: 0 更细, 1 吸附细分, 2 拍, 3 小节 (按拍号); 时间刻度: 0 次, 1 主。
/// <see cref="Covered"/>: 这条母尺的线在别的显示尺 (连音尺等) 的范围里, 被它的刻度代替: 不画线, 不能落上去 (小节线只写小节号)。
/// </summary>
public readonly record struct GridLine(double X, int Level, string? Label, bool Covered = false);

/// <summary>
/// 时间线 (与 UI 框架无关): 行的展开与布局、坐标换算、滚动缩放、命令, 以及指针交互 (见 Interaction 部分)。
/// 选中了什么在 <see cref="SelectionService"/> (和预览、判定线编辑区等共用), 时间线的手势修改它。
/// 视图只负责绘制 <see cref="Rows"/> 等数据, 并把指针事件转交过来; <see cref="Invalidated"/> 时重绘。
/// </summary>
public sealed partial class TimelineViewModel : ObservableObject
{
    public const double RowHeight = 22;
    /// <summary>音频展开后音量行 (波形) 的高度。</summary>
    public const double AudioVolumeRowHeight = 50;
    public const double IndentWidth = 14;

    /// <summary>BPM 图层的属性 Id。</summary>
    public const string BpmRowId = "bpm";
    public const double MinPxPerMs = 0.002;
    public const double MaxPxPerMs = 2;

    private readonly HashSet<string> _expandedLines = [];
    private readonly Dictionary<JudgeLine, (long Version, double[] Times)> _noteTimes = new(ReferenceEqualityComparer.Instance);
    private List<TimelineRow> _rows = [];
    private bool _rowsDirty = true;
    private bool _noteRowsExpanded = true;

    /// <summary>
    /// 属性显示在时间线上的 note: 最近一次恰好选中的那一个。取消选中 (例如在它的属性行空白处单击) 后仍然显示,
    /// 直到明确收起: 点 note 行的小三角折叠、折叠所在的判定线 (这两种在它没被选中时), 选中别的 note (一个或多个), 或者它被删除。
    /// </summary>
    private Note? _propertiesNote;

    public TimelineViewModel(DocumentSession session, Playhead playhead, TimeGrid grid, SelectionService selection, RulerService rulers,
        AudioTrack audio, PlaybackController playback, FrameCache cache, UserPreferences? preferences = null)
    {
        _gestures = new(Invalidate);
        Preferences = preferences ?? new UserPreferences();
        // 坐标写法改了: 轨道头上的数值立刻按新写法显示
        Preferences.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(UserPreferences.Coordinates)) Invalidate();
            if (e.PropertyName == nameof(UserPreferences.ShiftStepTicks))
            {
                OnPropertyChanged(nameof(ShiftStepTicks));
                OnPropertyChanged(nameof(JumpBackTicksHeader));
                OnPropertyChanged(nameof(JumpForwardTicksHeader));
            }
        };
        Cache = cache;
        cache.Changed += (_, _) => Invalidate();
        Grid = grid;
        grid.DisplayRulersChanged += (_, _) => Invalidate();
        // ← / →、判定线编辑区的滚轮等按刻度移动游标后: 游标保持可见
        grid.PlayheadStepped += (_, _) => EnsurePlayheadVisible();
        Session = session;
        Playhead = playhead;
        Audio = audio;
        Playback = playback;
        Selection = selection;
        RulerService = rulers;
        rulers.CreatingChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(IsCreatingRuler));
            OnPropertyChanged(nameof(CreateRulerButtonText));
            Invalidate();
        };
        rulers.DraftChanged += (_, _) => Invalidate();
        // 创建 / 删除尺子等的简短提示: 和设置父级的警告走同一个通道
        rulers.NoticeRaised += (_, message) => Host?.ShowNotice(new TimelineNotice(message, NoticeLevel.Hint));
        // 删除尺子等着确认: 一直显示的提示 (null: 收起), 尺子道里标出要删的尺子
        rulers.ConfirmationChanged += (_, message) =>
        {
            if (message is null) Host?.HideNotice();
            else Host?.ShowNotice(new TimelineNotice(message, NoticeLevel.Confirm));
            Invalidate();
        };
        // 拖动把手的时候确定 / 取消了创建尺子: 结束拖动
        rulers.HandleDragInterrupted += (_, _) => CancelInteraction();
        selection.Changed += (_, _) => OnSelectionChanged();
        selection.RulerChanged += (_, _) =>
        {
            DeleteSelectedRulerCommand.NotifyCanExecuteChanged();
            Invalidate();
        };
        var notes = Notes = selection.Notes;
        // 只选中一个 note 时, 它的属性显示在所属判定线下 (取消选中后保留, 见 _propertiesNote)
        notes.Changed += (_, _) =>
        {
            _rowsDirty = true;
            // 单独选中一个 note: 显示它的属性; 选中多个: 不显示某一个的 (同以前); 取消选中 (没有选中的): 保留
            if (SingleSelectedNote() is { } single) _propertiesNote = single.Note;
            else if (notes.Count > 1) _propertiesNote = null;
            Invalidate();
        };
        session.ChartChanged += (_, _) =>
        {
            _rowsDirty = true;
            // 撤销 / 重做后选中的关键帧换成了对应的关键帧 (见 SelectionService): 能不能转双向等跟着变
            NotifySelectionCommands();
            OnPropertyChanged(nameof(PlayheadBeat)); // 拍号、BPM 改了
            Invalidate();
        };
        // 别处改了时间线显示的界面状态 (例如音频行的锁定、音量)
        session.ViewStateChanged += (_, _) =>
        {
            _rowsDirty = true;
            Invalidate();
        };
        // note 时间改了 (拖动、撤销) 时版本号不变, 按谱面修改清掉缓存
        session.ModelChanged += (_, _) => { _curves.Clear(); _noteTimes.Clear(); _noteSpans.Clear(); _snapCache = null; };
        session.DocumentReplaced += (_, _) =>
        {
            AbandonInteraction();
            ShowCurves = false;
            ResetForNewDocument();
        };
        playhead.PropertyChanged += (_, _) =>
        {
            Session.Metadata.PlayheadMs = playhead.Ms;
            OnPropertyChanged(nameof(PlayheadClock));
            OnPropertyChanged(nameof(PlayheadBeat));
            if (Playback.IsPlaying) FollowPlayhead();
            else _lastFollowMs = playhead.Ms;
            Invalidate();
        };
        audio.PropertyChanged += (_, _) => Invalidate();
        ResetForNewDocument();
    }

    public DocumentSession Session { get; }
    public Playhead Playhead { get; }
    public AudioTrack Audio { get; }
    public PlaybackController Playback { get; }

    /// <summary>选择 (关键帧、图层、属性、拍号点、尺子; 预览、判定线编辑区等共用, 见 <see cref="SelectionService"/>)。</summary>
    public SelectionService Selection { get; }

    /// <summary>尺子服务: 编辑尺子、创建尺子、尺子道的排法 (时间线只管画和指针手势)。</summary>
    public RulerService RulerService { get; }

    /// <summary>选中的 note (预览、判定线编辑区共用; 同 <see cref="SelectionService.Notes"/>)。</summary>
    public NoteSelection Notes { get; }

    /// <summary>帧缓存: 时间尺底部的绿条显示已缓存的区间。</summary>
    public FrameCache Cache { get; }

    /// <summary>时间网格 (吸附、显示尺、游标的落点; 判定线编辑区、属性面板等共用)。</summary>
    public TimeGrid Grid { get; }

    /// <summary>吸附器 (工具条上的吸附开关和细分, 见 <see cref="TimeGrid.Snapper"/>)。</summary>
    public Snapper Snapper => Grid.Snapper;

    /// <summary>本机的使用习惯设置 (坐标写法等; 判定线编辑区、属性面板共用这一份)。</summary>
    public UserPreferences Preferences { get; }

    /// <summary>界面上坐标的写法 (只影响显示和输入的数值)。</summary>
    public CoordinateDisplay Coordinates => Preferences.Coordinates;

    public Chart Chart => Session.Chart;
    /// <summary>
    /// 时间线换算时间、画网格和所有东西用的尺子 (<see cref="TimeGrid.Rulers"/>)。平时就是谱面的尺子; 拖动 BPM 关键帧时是拖动开始时的副本
    /// (见 <see cref="TimeGrid.UseSnapshot"/>), 网格和画出来的东西都不动, 被拖的关键帧沿着这个网格移动、吸附。
    /// </summary>
    public RulerGraph Rulers => Grid.Rulers;

    /// <summary>需要重绘。</summary>
    public event EventHandler? Invalidated;

    /// <summary>
    /// 视图: 显示输入框、编辑框、菜单、提示 (见 <see cref="ITimelineHost"/>)。视图绑定时设置, 解除绑定时清掉; 没有时这些请求被忽略。
    /// </summary>
    public ITimelineHost? Host { get; set; }

    public void Invalidate() => Invalidated?.Invoke(this, EventArgs.Empty);

    /// <summary>选择变了: 依赖选择的命令刷新能否执行, 重画。</summary>
    private void OnSelectionChanged()
    {
        NotifySelectionCommands();
        Invalidate();
    }

    private void NotifySelectionCommands()
    {
        DeleteSelectionCommand.NotifyCanExecuteChanged();
        SplitKeyframesCommand.NotifyCanExecuteChanged();
        UnsplitKeyframesCommand.NotifyCanExecuteChanged();
    }

    // ================= 视口与坐标 =================

    [ObservableProperty] private double _pxPerMs = 0.1;

    // 游标处取时刻时的容差按时间线的缩放算 (见 TimeGrid.PxPerMs)
    partial void OnPxPerMsChanged(double value) => Grid.PxPerMs = value;
    [ObservableProperty] private double _scrollMs;
    [ObservableProperty] private double _scrollY;

    public double ViewportWidth { get; private set; } = 1000;
    public double ViewportHeight { get; private set; } = 300;

    /// <summary>轨道头宽度 (由视图设置), 用于计算轨道头里各列的位置。</summary>
    public double HeaderWidth { get; set; } = 330;

    public double DurationMs => Grid.DurationMs;

    public double ContentHeight => Rows.Count == 0 ? 0 : Rows[^1].Bottom;

    public double MinScrollMs => -2000;

    /// <summary>
    /// 横向能滚到的最右处: 合成结尾到达可见区域左边缘 (留 <see cref="EndScrollMarginPx"/> 像素, 结尾线还看得见)。
    /// 这样能把东西拖过合成结尾, 再滚过去在可见区域中间编辑它。滚轮、滚动条、拖动中的自动滚动、缩放都按这个范围。
    /// </summary>
    public double MaxScrollMs => Math.Max(ScrollExtentMs - EndScrollMarginPx / PxPerMs, MinScrollMs);

    /// <summary>滚到最右时合成结尾离可见区域左边缘的距离 (像素)。</summary>
    public const double EndScrollMarginPx = 40;

    /// <summary>缩到最小时, 可见区域最多比整个可滚动范围 (开头前的空白到合成结尾) 宽这么多倍。</summary>
    public const double ZoomOutSlack = 1.25;

    /// <summary>
    /// 当前能缩到的最小比例: 整个合成 (连同开头前的空白) 只占可见区域的 1 / <see cref="ZoomOutSlack"/>, 再缩小只会多出空白。
    /// 不小于 <see cref="MinPxPerMs"/>。
    /// </summary>
    public double MinZoomPxPerMs =>
        Math.Clamp(ViewportWidth / (Math.Max(1000, ScrollExtentMs - MinScrollMs) * ZoomOutSlack), MinPxPerMs, MaxPxPerMs);

    /// <summary>
    /// 横向可滚动范围的右端 (毫秒): 合成结尾。拖动合成结尾时保持拖动前 (及拖动中到过) 的最大值,
    /// 否则时长变短 → 滚动上限变小 → 视图被迫左移 → 指针下的时间变小 → 时长更短, 结尾线一路飞到开头。
    /// </summary>
    private double ScrollExtentMs => double.IsNaN(_scrollExtentHoldMs) ? DurationMs : Math.Max(DurationMs, _scrollExtentHoldMs);

    /// <summary>拖动合成结尾期间保持的滚动范围右端 (NaN 表示不保持)。</summary>
    private double _scrollExtentHoldMs = double.NaN;

    /// <summary>拖动合成结尾期间保持的滚动范围右端 (NaN 表示不保持; 设回 NaN 时滚动范围恢复为新的时长)。</summary>
    internal double ScrollExtentHoldMs
    {
        get => _scrollExtentHoldMs;
        set
        {
            bool released = !double.IsNaN(_scrollExtentHoldMs) && double.IsNaN(value);
            _scrollExtentHoldMs = value;
            if (released) ClampScroll();
        }
    }

    /// <summary>竖直滚动上限: 内容下面留一行空白; 浮动编辑框伸出内容底部时也要能滚到它的底边。</summary>
    public double MaxScrollY => Math.Max(0, Math.Max(ContentHeight + RowHeight, OverlayBottom + OverlayMargin) - ViewportHeight);

    public string PlayheadClock => TimeFormat.Clock(Playhead.Ms);
    /// <summary>游标在第几小节第几拍 (按拍号) 和 B0 的拍。</summary>
    public string PlayheadBeat
    {
        get
        {
            double beat = Rulers.ToLocal(RulerId.Beat, Playhead.Ms);
            if (!double.IsFinite(beat)) return "拍 " + TimeFormat.Beat(beat);
            var bar = Meters.BarAt(beat);
            long pulse = (long)Math.Floor((beat - bar.Start) / bar.Signature.PulseBeats + 1e-9) + 1;
            return $"小节 {bar.Index + 1}.{pulse} · 拍 {TimeFormat.Beat(beat)}";
        }
    }

    public void SetViewport(double width, double height)
    {
        ViewportWidth = Math.Max(1, width);
        ViewportHeight = Math.Max(1, height);
        ClampScroll();
        Invalidate();
    }

    public double MsToX(double ms) => (ms - ScrollMs) * PxPerMs;
    public double XToMs(double x) => ScrollMs + x / PxPerMs;

    /// <summary>视图 y (已减滚动) 处的行。</summary>
    public TimelineRow? RowAtY(double y)
    {
        double cy = y + ScrollY;
        var rows = Rows;
        int lo = 0, hi = rows.Count - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            if (cy < rows[mid].Top) hi = mid - 1;
            else if (cy >= rows[mid].Bottom) lo = mid + 1;
            else return rows[mid];
        }
        return null;
    }

    public void ScrollBy(double dxPx, double dyPx)
    {
        ScrollMs += dxPx / PxPerMs;
        ScrollY += dyPx;
        ClampScroll();
        Invalidate();
    }

    public void ScrollTo(double? ms = null, double? y = null)
    {
        if (ms is { } m) ScrollMs = m;
        if (y is { } yy) ScrollY = yy;
        ClampScroll();
        Invalidate();
    }

    /// <summary>以视图 x 处为中心缩放。</summary>
    public void ZoomAt(double factor, double anchorX)
    {
        double anchorMs = XToMs(anchorX);
        // 缩小不超过 MinZoomPxPerMs (已经比它小时, 例如窗口变宽了, 缩小不动; 但不会反过来放大)
        double min = Math.Min(PxPerMs, MinZoomPxPerMs);
        PxPerMs = Math.Clamp(PxPerMs * factor, Math.Min(min, MaxPxPerMs), MaxPxPerMs);
        ScrollMs = anchorMs - anchorX / PxPerMs;
        Session.Metadata.TimelineZoom = PxPerMs;
        ClampScroll();
        Invalidate();
    }

    private double ZoomAnchorX()
    {
        double x = MsToX(Playhead.Ms);
        return x >= 0 && x <= ViewportWidth ? x : ViewportWidth / 2;
    }

    [RelayCommand] private void ZoomIn() => ZoomAt(1.5, ZoomAnchorX());
    [RelayCommand] private void ZoomOut() => ZoomAt(1 / 1.5, ZoomAnchorX());

    [RelayCommand]
    private void ZoomToFit()
    {
        double span = Math.Max(DurationMs, 1000);
        PxPerMs = Math.Clamp(ViewportWidth * 0.96 / span, MinPxPerMs, MaxPxPerMs);
        ScrollMs = -span * 0.02;
        Session.Metadata.TimelineZoom = PxPerMs;
        ClampScroll();
        Invalidate();
    }

    /// <summary>让游标保持可见 (播放时用)。</summary>
    public void EnsurePlayheadVisible()
    {
        double x = MsToX(Playhead.Ms);
        if (x < 0 || x > ViewportWidth) ScrollTo(ms: Playhead.Ms - ViewportWidth * 0.1 / PxPerMs);
    }

    private double _lastFollowMs;

    private bool IsVisibleX(double x) => x >= 0 && x <= ViewportWidth - 4;

    /// <summary>横向滚动 <paramref name="deltaMs"/> 毫秒 (不重画)。</summary>
    internal void ScrollByMs(double deltaMs)
    {
        ScrollMs += deltaMs;
        ClampScroll();
    }

    /// <summary>时间线用的网格换了 (拖动 BPM 关键帧解冻): 游标的拍、整个画面要更新。</summary>
    internal void OnTempoGridChanged()
    {
        OnPropertyChanged(nameof(PlayheadBeat));
        Invalidate();
    }

    private void ClampScroll()
    {
        ScrollMs = Math.Clamp(ScrollMs, MinScrollMs, Math.Max(MinScrollMs, MaxScrollMs));
        ScrollY = Math.Clamp(ScrollY, 0, MaxScrollY);
        Session.Metadata.TimelineScrollOffset = ScrollMs;
    }

    private void ResetForNewDocument()
    {
        ResetBpmRampState();
        _expandedLines.Clear();
        _revealFilters.Clear();
        _propertiesNote = null;
        _noteTimes.Clear();
        _noteSpans.Clear();
        _snapCache = null;
        _rowsDirty = true;
        var meta = Session.Metadata;
        // 音频行的展开 / 折叠按工程里记的 (新建、导入的工程是展开的, 见 DocumentSession.OpenImported; 打开保存过的工程保持保存时的样子)
        PxPerMs = Math.Clamp(meta.TimelineZoom > 0 ? meta.TimelineZoom : 0.1, MinPxPerMs, MaxPxPerMs);
        ScrollMs = meta.TimelineScrollOffset;
        ScrollY = 0;
        Playhead.Ms = meta.PlayheadMs;
        ClampScroll();
        Invalidate();
    }

    // ================= 行 =================

    public IReadOnlyList<TimelineRow> Rows
    {
        get
        {
            if (_rowsDirty) RebuildRows();
            return _rows;
        }
    }

    private void RebuildRows()
    {
        // 音频; 展开后下面是音量 (波形)、BPM、拍号 (谱面级的节奏都放在音频里)
        bool audioExpanded = IsAudioExpanded;
        var rows = new List<TimelineRow> { new AudioRow(audioExpanded) };
        if (audioExpanded)
        {
            rows.Add(new AudioVolumeRow { Depth = 1, Height = AudioVolumeRowHeight });
            rows.Add(new PropertyRow(BpmRowId, "BPM", Chart.TempoProperty) { Depth = 1 });
            rows.Add(new MeterRow { Depth = 1 });
        }
        var labelIndex = new Dictionary<string, int>();
        for (int i = 0; i < Chart.Lines.Count; i++) labelIndex[Chart.Lines[i].Id] = i;
        var props = PropertyCatalog.Visible(PropertyCatalog.Line, Chart.IsIllegalMode).ToList();
        var noteProps = PropertyCatalog.Visible(PropertyCatalog.Note, Chart.IsIllegalMode).ToList();
        var shownNote = PropertiesNote();
        var selectedLines = Notes.WithLines().Select(x => x.Line).ToHashSet<JudgeLine>(ReferenceEqualityComparer.Instance);

        void Walk(LineGroup group, int depth)
        {
            foreach (var node in group.Children)
            {
                if (node is LineGroup g)
                {
                    rows.Add(new GroupRow(g) { Depth = depth });
                    if (g.IsExpanded) Walk(g, depth + 1);
                }
                else if (node is LineTrack t && Chart.FindLine(t.LineId) is { } line)
                {
                    bool expanded = _expandedLines.Contains(line.Id);
                    rows.Add(new LineRow(line, t, labelIndex[line.Id], expanded) { Depth = depth });
                    if (expanded)
                        foreach (var p in props)
                            if (IsPropertyShown(line, p.Id)) AddProperty(new PropertyRow(line, p) { Depth = depth + 1 });

                    // note 行 (所有 note): 判定线展开 (按 U / A P S R T 筛选属性时要筛选出了 note 行, 见 N 键),
                    // 线上有选中的 note, 或者线上的 note 正在显示属性时显示 (选中 note 就是想看它)
                    var sel = shownNote is { } sn && ReferenceEquals(sn.Line, line) ? sn.Note : null;
                    if (expanded && IsPropertyShown(line, NotesRevealId) || sel is not null || selectedLines.Contains(line))
                    {
                        rows.Add(new NoteRow(line, sel, _noteRowsExpanded) { Depth = depth + 1, Height = NoteRowHeightOf(line) });
                        // 显示属性的那个 note (见 PropertiesNote) 在这条线上时, 下面是它的属性
                        if (sel is not null && _noteRowsExpanded)
                            foreach (var p in noteProps) AddProperty(new PropertyRow(line, sel, p) { Depth = depth + 2 });
                    }
                }
            }
        }
        Walk(Chart.Layout, 0);

        // 属性行; 有表达式时紧跟一行表达式
        void AddProperty(PropertyRow row)
        {
            rows.Add(row);
            if (CreateExpressionRow(row) is { } e) rows.Add(e);
        }

        double y = 0;
        foreach (var r in rows) { r.Top = y; y += r.Height; }
        _rows = rows;
        _rowsDirty = false;
        ClampScroll();
    }

    public void ToggleExpand(TimelineRow row)
    {
        switch (row)
        {
            case AudioRow:
                Session.Metadata.AudioTrackExpanded = !Session.Metadata.AudioTrackExpanded;
                break;
            case GroupRow g:
                g.Group.IsExpanded = !g.Group.IsExpanded;
                break;
            case LineRow l:
                // 点小三角清除 U 的筛选 (同 AE): 筛选中 (展开着) 时折叠, 再点展开全部属性
                _revealFilters.Remove(l.Line.Id);
                if (!_expandedLines.Remove(l.Line.Id)) _expandedLines.Add(l.Line.Id);
                // 折叠判定线也收起它下面没选中的 note 的属性 (选中的 note 仍然显示)
                else if (PropertiesNote() is { } pn && ReferenceEquals(pn.Line, l.Line)) UnpinPropertiesNoteIfUnselected();
                break;
            case NoteRow { CanExpand: true }:
                _noteRowsExpanded = !_noteRowsExpanded;
                if (!_noteRowsExpanded) UnpinPropertiesNoteIfUnselected();
                break;
            default:
                return;
        }
        _rowsDirty = true;
        Invalidate();
    }

    /// <summary>
    /// 属性显示在时间线上的 note 和它所在的判定线 (最近一次恰好选中的那一个, 取消选中后仍然保留, 见 <see cref="_propertiesNote"/>);
    /// 没有或它已经不在谱面里时为 null。
    /// </summary>
    public (JudgeLine Line, Note Note)? PropertiesNote() =>
        _propertiesNote is { } n && Notes.Locate(n) is { } loc ? (loc.Line, n) : null;

    /// <summary>明确收起 note 属性时: 它没被选中就不再显示 (选中的 note 仍然显示, 见 <see cref="RebuildRows"/>)。</summary>
    private void UnpinPropertiesNoteIfUnselected()
    {
        if (_propertiesNote is { } n && !Notes.Contains(n)) _propertiesNote = null;
    }

    /// <summary>恰好选中一个 note 时返回它和所在的判定线。</summary>
    public (JudgeLine Line, Note Note)? SingleSelectedNote()
    {
        if (Notes.Count != 1) return null;
        var note = Notes.Items.First();
        return Notes.Locate(note) is { } loc ? (loc.Line, note) : null;
    }

    public bool IsLineExpanded(JudgeLine line) => _expandedLines.Contains(line.Id);

    /// <summary>音频行展开 (显示音量、BPM、拍号)。存在工程的元数据里, 同旧版。</summary>
    public bool IsAudioExpanded => Session.Metadata.AudioTrackExpanded;

    /// <summary>展开音频行 (例如要在拍号行上输入拍号时)。</summary>
    public void ExpandAudio()
    {
        if (IsAudioExpanded) return;
        Session.Metadata.AudioTrackExpanded = true;
        _rowsDirty = true;
        Invalidate();
    }

    /// <summary>
    /// 展开某判定线的属性 (例如粘贴关键帧之后)。按 U 筛选过属性的线: 给出 <paramref name="propertyId"/> 时把它加进筛选
    /// (让粘贴的关键帧看得见), 否则清除筛选显示全部属性。
    /// </summary>
    public void ExpandLine(JudgeLine line, string? propertyId = null)
    {
        bool changed = _expandedLines.Add(line.Id);
        if (_revealFilters.TryGetValue(line.Id, out var ids))
        {
            if (propertyId is null) changed |= _revealFilters.Remove(line.Id);
            else changed |= ids.Add(propertyId);
        }
        if (changed)
        {
            _rowsDirty = true;
            Invalidate();
        }
    }

    // ================= 绘制数据 =================

    public (IReadOnlyList<IKeyframe> Keyframes, IReadOnlyList<double> Times) KeyframesOf(PropertyRow row) =>
        row.Property.ResolveSorted(Rulers);

    /// <summary>判定线上所有 note 的打击时间 (已排序, 按时间系统版本缓存)。</summary>
    public double[] NoteTimesOf(JudgeLine line)
    {
        long v = Rulers.Version;
        if (_noteTimes.TryGetValue(line, out var c) && c.Version == v && c.Times.Length == line.Notes.Count) return c.Times;
        var times = line.Notes.Select(n => Rulers.ToMs(n.HitTime)).Order().ToArray();
        _noteTimes[line] = (v, times);
        return times;
    }

    /// <summary>属性在游标处的值 (合法模式下判定线缩放按正负号取 ±1, 即实际生效的翻转)。</summary>
    public object CurrentValue(PropertyRow row) =>
        row.Property is TempoProperty && KeyframeAtPlayhead(row) is TempoKeyframe k ? k.Bpm :
        PropertyRules.Effective(row.Property, Chart.IsIllegalMode, row.Property.EvaluateBoxed(Playhead.Ms, Rulers));

    /// <summary>
    /// 属性行的数值在界面上的显示方式: 单位 (百分比、角度) 加上坐标写法的换算。判定线位置看所属判定线有没有父线
    /// (有父线时在父线的局部坐标里, 只翻转 Y、换单位, 不换原点)。
    /// </summary>
    public ValueDisplay DisplayOf(PropertyRow row) =>
        Coordinates.DisplayOf(row.Property, row.NoteOwner is null && CoordinateDisplay.IsParented(Chart, row.Owner));

    /// <summary>属性行的坐标类别 (决定拖动步长)。</summary>
    public CoordinateKind CoordinateKindOf(PropertyRow row) =>
        CoordinateDisplay.KindOf(row.Property.Role, row.NoteOwner is null && CoordinateDisplay.IsParented(Chart, row.Owner));

    /// <summary>合法模式下的判定线缩放 (只能 100% / -100%, 单击翻转, 拖动按方向取正负)。</summary>
    public bool IsSignScale(PropertyRow row) => PropertyRules.IsSignScale(row.Property, Chart.IsIllegalMode);

    public IKeyframe? KeyframeAtPlayhead(PropertyRow row) => KeyframeAt(row.Property, Playhead.Ms);

    /// <summary>某属性在 <paramref name="ms"/> 处 (容差为时间线上 1 像素) 的关键帧。</summary>
    public IKeyframe? KeyframeAt(IAnimatedProperty prop, double ms)
    {
        var (kfs, times) = prop.ResolveSorted(Rulers);
        double tol = Math.Max(0.5, 1 / PxPerMs);
        IKeyframe? nearest = null;
        for (int i = 0; i < times.Count; i++)
        {
            double d = Math.Abs(times[i] - ms);
            if (d > tol) continue;
            nearest = kfs[i];
            tol = d;
            if (d == 0) break;
        }
        return nearest;
    }

    /// <summary>网格线最小间距 (像素): 再密就换粗一级 (同旧版)。</summary>
    public const double MinGridPx = 8;

    /// <summary>标签 (小节号、"小节.拍") 的最小间距 (像素)。</summary>
    public const double MinLabelPx = 40;

    /// <summary>时间的最小单位: 每拍分几份 (固定 32, 即 128 分音符; 4/4 拍一小节 128 份, 同旧版的 tick)。</summary>
    public int UnitsPerBeat => Snapper.UnitsPerBeat;

    /// <summary>
    /// 网格线 (按拍号分组, 见 <see cref="MeterGrid"/>; 算法见 <see cref="TimeGrid.BeatLines"/>)。放大时动态加细, 最细到 <see cref="UnitsPerBeat"/> 的一份 (1/32 拍);
    /// 间距小于 <see cref="MinGridPx"/> 的层级不画。
    /// <see cref="GridLine.Level"/>: 3 小节, 2 拍 (拍号的分母音符), 1 吸附细分, 0 更细。
    /// <para>BPM 为 0 的冻结里拍子不走, 没有网格线; 冻结结束 (拍子接着走) 的地方再画一条冻结那一拍的线 (不写标签; 那一拍不在线上时按吸附细分画),
    /// 那里是冻结 (只有毫秒) 和拍子的交界, 也是吸附目标 (见 <see cref="TimePlacement"/>)。最后是无限冻结时, 网格画到冻结的那一拍为止。</para>
    /// </summary>
    public IReadOnlyList<GridLine> BeatGrid()
    {
        var result = new List<GridLine>();
        var style = new BeatGridStyle(null, MinGridPx, MinLabelPx, Pad: true, FreezeEnds: true);
        foreach (var l in Grid.BeatLines(Rulers, Meters, XToMs(0), XToMs(ViewportWidth), MsToX, style))
        {
            double x = MsToX(l.Ms);
            if (x >= -1 && x <= ViewportWidth + 1) result.Add(new GridLine(x, l.Level, l.Label, l.Covered));
        }
        return result;
    }

    /// <summary>
    /// BPM 为 0 的冻结在视图里的横向范围 (只取可见的, 无限冻结画到视图右边): 时间线在这些地方画一层淡色, 表示拍子不走。
    /// </summary>
    public IReadOnlyList<(double X0, double X1)> FrozenSpans()
    {
        var result = new List<(double, double)>();
        foreach (var f in Rulers.Tempo.Freezes)
        {
            double x0 = MsToX(f.StartMs), x1 = f.IsEndless ? ViewportWidth + 2 : MsToX(f.EndMs);
            if (x1 < -2 || x0 > ViewportWidth + 2) continue;
            result.Add((Math.Max(-2, x0), Math.Min(ViewportWidth + 2, x1)));
        }
        return result;
    }

    /// <summary>时间刻度 (秒)。</summary>
    public IReadOnlyList<GridLine> TimeTicks()
    {
        var result = new List<GridLine>();
        double[] steps = [10, 50, 100, 250, 500, 1000, 2000, 5000, 10000, 15000, 30000, 60000, 120000, 300000];
        // 毫秒尺比拍尺稀: 主刻度至少相隔 120 像素, 只分两份
        double step = steps.FirstOrDefault(s => s * PxPerMs >= 120, steps[^1]);
        double minor = step / 2;
        double left = XToMs(0), right = XToMs(ViewportWidth);
        for (double t = Math.Floor(left / minor) * minor; t <= right; t += minor)
        {
            bool major = Math.Abs(t / step - Math.Round(t / step)) < 1e-9;
            result.Add(new GridLine(MsToX(t), major ? 1 : 0, major ? FormatTick(t, step) : null));
        }
        return result;
    }

    private static string FormatTick(double ms, double step)
    {
        if (step >= 1000) return TimeFormat.Clock(ms)[..5];
        return TimeFormat.Clock(ms)[3..];
    }

    // ================= 选择 =================

    /// <summary>行的选中状态 (轨道头、图层条的高亮): 图层 / 线组、属性。</summary>
    public bool IsSelected(TimelineRow row) => row switch
    {
        LineRow l => Selection.IsSelected(l.Track),
        GroupRow g => Selection.IsSelected(g.Group),
        PropertyRow p => Selection.IsSelected(p.Property),
        _ => false,
    };

    private static TrackNode? NodeOf(TimelineRow row) => row switch
    {
        LineRow l => l.Track,
        GroupRow g => g.Group,
        _ => null,
    };

    public void SelectRow(TimelineRow row, bool toggle, bool range)
    {
        var node = NodeOf(row);
        if (node is null) return;
        var nodes = Selection.NodeSet;
        if (range && Selection.RangeAnchor is { } anchor)
        {
            var structural = Rows.Select(NodeOf).Where(n => n is not null).ToList();
            int a = structural.IndexOf(anchor), b = structural.IndexOf(node);
            if (a >= 0 && b >= 0)
            {
                if (!toggle)
                {
                    nodes.Clear();
                    Selection.PropertySet.Clear();
                }
                for (int i = Math.Min(a, b); i <= Math.Max(a, b); i++) nodes.Add(structural[i]!);
            }
        }
        else if (toggle)
        {
            if (!nodes.Remove(node)) nodes.Add(node);
            Selection.RangeAnchor = node;
        }
        else
        {
            nodes.Clear();
            nodes.Add(node);
            Selection.PropertySet.Clear();
            Selection.RangeAnchor = node;
        }
        Selection.NotifyChanged();
    }

    /// <summary>
    /// 单击属性名 (同 AE): 选中这个属性和它的全部关键帧, 连同所在的图层。<paramref name="toggle"/> (Ctrl/Shift) 时加选或取消
    /// (见 <see cref="SelectionService.SelectProperty"/>)。
    /// </summary>
    public void SelectProperty(PropertyRow row, bool toggle) => Selection.SelectProperty(row.Property, row.Owner, toggle);

    /// <summary>
    /// 删除选中的关键帧 (连同拍号点) 和 note (<see cref="SelectionService.ItemNotes"/>), 两者都有时一步撤销。
    /// 都没选中时返回 false (这时 Delete 删的是选中的图层)。主窗口的 Delete 和判定线编辑区里的 Delete 都走这里。
    /// </summary>
    public bool DeleteSelectedItems()
    {
        var notes = Selection.ItemNotes();
        bool keyframes = Selection.Keyframes.Count > 0 || Selection.MeterPoints.Count > 0;
        if (notes.Count == 0)
        {
            if (!keyframes) return false;
            DeleteSelection(); // 选中了关键帧 / 拍号点时只删它们, 不删图层
            return true;
        }
        if (!keyframes)
        {
            Session.Execute(new RemoveNotesCommand(notes));
            return true;
        }
        using var tx = Session.BeginTransaction("删除关键帧和 note");
        DeleteSelection();
        Session.Execute(new RemoveNotesCommand(notes));
        tx.Commit();
        return true;
    }

    [RelayCommand]
    private void SelectAllLayers()
    {
        Selection.NodeSet.Clear();
        foreach (var r in Rows)
            if (NodeOf(r) is { } n) Selection.NodeSet.Add(n);
        Selection.NotifyChanged();
    }

    // ================= 编辑命令 =================

    /// <summary>新节点的插入位置: 选中项之后, 否则根末尾。</summary>
    internal (LineGroup Parent, int Index) InsertionPoint()
    {
        var last = Rows.Select(NodeOf).LastOrDefault(n => n is not null && Selection.IsSelected(n));
        if (last?.Parent is { } p) return (p, p.IndexOf(last) + 1);
        return (Chart.Layout, Chart.Layout.Children.Count);
    }

    /// <summary>新判定线的名字: 现有纯数字名字的最大值 + 1; 没有纯数字名字时为线数 + 1。</summary>
    internal int NextLineNumber()
    {
        int max = 0;
        foreach (var l in Chart.Lines)
            if (int.TryParse(l.Name, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n) && n > max)
                max = n;
        return max > 0 ? max + 1 : Chart.Lines.Count + 1;
    }

    [RelayCommand]
    private void NewLine()
    {
        var (parent, index) = InsertionPoint();
        var line = new JudgeLine { Name = NextLineNumber().ToString(System.Globalization.CultureInfo.InvariantCulture) };
        Session.Execute(new AddLineCommand(Chart, line, parent, index));
        Selection.NodeSet.Clear();
        if (Chart.Layout.FindTrack(line.Id) is { } t) Selection.NodeSet.Add(t);
        Selection.NotifyChanged();
    }

    [RelayCommand]
    private void NewGroup()
    {
        var (parent, index) = InsertionPoint();
        var group = new LineGroup { Name = $"线组 {Chart.Layout.Descendants().OfType<LineGroup>().Count() + 1}" };
        Session.Execute(new AddGroupCommand(parent, group, index));
        Selection.NodeSet.Clear();
        Selection.NodeSet.Add(group);
        Selection.NotifyChanged();
    }

    /// <summary>把选中的图层/线组放进一个新线组 (位置在第一个选中项处)。</summary>
    [RelayCommand]
    private void GroupSelection()
    {
        var nodes = Selection.TopLevelNodes();
        if (nodes.Count == 0) return;
        var first = nodes[0];
        var parent = first.Parent ?? Chart.Layout;
        var group = new LineGroup { Name = $"线组 {Chart.Layout.Descendants().OfType<LineGroup>().Count() + 1}" };
        using var tx = Session.BeginTransaction("编组");
        Session.Execute(new AddGroupCommand(parent, group, parent.IndexOf(first)));
        for (int i = 0; i < nodes.Count; i++) Session.Execute(new MoveTrackNodeCommand(nodes[i], group, i));
        tx.Commit();
        Selection.NodeSet.Clear();
        Selection.NodeSet.Add(group);
        Selection.NotifyChanged();
    }

    /// <summary>解散选中的线组: 内容移到线组原来的位置。</summary>
    [RelayCommand]
    private void Ungroup()
    {
        var groups = Selection.TopLevelNodes().OfType<LineGroup>().ToList();
        if (groups.Count == 0) return;
        using var tx = Session.BeginTransaction("解散线组");
        foreach (var g in groups)
        {
            var parent = g.Parent!;
            int index = parent.IndexOf(g);
            foreach (var child in g.Children.ToList())
                Session.Execute(new MoveTrackNodeCommand(child, parent, index++));
            Session.Execute(new RemoveEmptyGroupCommand(g));
        }
        tx.Commit();
    }

    /// <summary>
    /// Delete: 选中了关键帧或拍号点就只删它们 (一步撤销), 否则删选中的图层/线组 (线组连同里面的判定线)。
    /// 第 0 拍的拍号点是全曲的基础拍号, 不会被删除; 只选中了它时什么都不删 (不会转而删掉同时选中的图层)。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanDeleteSelection))]
    private void DeleteSelection()
    {
        var meters = DeletableSelectedMeters();
        var keyframes = Selection.KeyframeSet;
        if (keyframes.Count > 0 || Selection.MeterPoints.Count > 0)
        {
            if (keyframes.Count == 0 && meters.Count == 0) return;
            using var del = Session.BeginTransaction(keyframes.Count > 0 ? "删除关键帧" : "删除拍号点");
            if (keyframes.Count > 0)
                Session.Execute(new KeyframesCommand("删除关键帧",
                    keyframes.Select(k => new KeyframeChange(k.Property, k.Keyframe, null)).ToList()));
            if (meters.Count > 0)
                Session.Execute(new SetMetersCommand(Meters, Meters.Without(meters), "删除拍号点"));
            del.Commit();
            keyframes.Clear();
            Selection.MeterSet.Clear();
            Selection.NotifyChanged();
            return;
        }

        var nodes = Selection.TopLevelNodes();
        if (nodes.Count == 0) return;
        var deleting = nodes.SelectMany(n => n is LineGroup g ? g.Descendants().Prepend(g) : [n]).OfType<LineTrack>()
            .Select(t => t.LineId).ToHashSet();
        var warnings = new List<string>();
        using var tx = Session.BeginTransaction("删除图层");
        foreach (var n in nodes) DeleteNode(n, deleting, warnings);
        tx.Commit();
        Selection.NodeSet.Clear();
        Selection.NotifyChanged();
        if (warnings.Count > 0)
        {
            LastParentWarning = "删除父级时无法完全保持子线的位置:\n" + string.Join("\n", warnings);
            RaiseParentWarning(LastParentWarning);
        }
    }

    /// <summary>能否删除: 有选中的关键帧; 或选中了拍号点且其中有能删的 (不是第 0 拍的); 都没选中时看有没有选中的图层。</summary>
    private bool CanDeleteSelection() =>
        Selection.Keyframes.Count > 0
        || (Selection.MeterPoints.Count > 0 ? DeletableSelectedMeters().Count > 0 : Selection.Nodes.Count > 0);

    /// <summary>
    /// 删除一个图层 / 线组。删除的线有子线 (不在 <paramref name="deleting"/> 里的) 时, 子线改以被删的线的父级 (没有则无父级) 为父级:
    /// 设置是"保持位置不动"时按游标时刻换算, 子线在画面上不动 (同 SetParent 改为"无"); 设置是"保留数值"时同以前,
    /// 子线变成无父级、数值不变 (线会跳)。无法完全保持位置的提示加进 <paramref name="warnings"/>。
    /// </summary>
    private void DeleteNode(TrackNode node, IReadOnlySet<string> deleting, List<string> warnings)
    {
        switch (node)
        {
            case LineTrack t when Chart.FindLine(t.LineId) is { } line:
                if (Preferences.ParentingBehavior == ParentingBehavior.KeepPlacement) ReparentChildrenKeepingPlacement(line, deleting, warnings);
                Session.Execute(new RemoveLineCommand(Chart, line)); // 剩下的子线 (保留数值时) 变成无父级, 撤销时恢复
                break;
            case LineGroup g:
                foreach (var c in g.Children.ToList()) DeleteNode(c, deleting, warnings);
                Session.Execute(new RemoveEmptyGroupCommand(g));
                break;
        }
    }

    /// <summary>要删除的线的子线 (同一次删除的除外) 换到它的父级下, 按游标时刻换算保持画面不动。</summary>
    private void ReparentChildrenKeepingPlacement(JudgeLine line, IReadOnlySet<string> deleting, List<string> warnings)
    {
        string? grandparent = line.ParentId is { } gp && Chart.FindLine(gp) is not null ? gp : null;
        foreach (var child in Chart.Lines.Where(l => l.ParentId == line.Id && !deleting.Contains(l.Id)).ToList())
        {
            var plan = ParentConversion.Plan(Chart, child, grandparent, Playhead.Ms);
            Session.Execute(new SetParentCommand(child, grandparent, plan.Old, plan.New, "删除图层")); // 选中的关键帧跟着换 (见 SelectionService)
            string name = string.IsNullOrEmpty(child.Name) ? "判定线" : child.Name;
            warnings.AddRange(plan.Warnings.Select(w => $"{name}: {w}"));
        }
    }

    [RelayCommand]
    private void RenameSelection()
    {
        var row = Rows.FirstOrDefault(r => IsSelected(r));
        if (row is not null) Host?.EditName(row);
    }

    public void Rename(TimelineRow row, string name)
    {
        name = name.Trim();
        switch (row)
        {
            case LineRow l when l.Line.Name != name:
                Session.Execute(new SetValueCommand<string>("重命名", l.Line, "name", v => l.Line.Name = v, l.Line.Name, name));
                break;
            case GroupRow g when g.Group.Name != name:
                Session.Execute(new SetValueCommand<string>("重命名", g.Group, "name", v => g.Group.Name = v, g.Group.Name, name));
                break;
            case NoteRow { Note: { } note } when note.Name != name:
                Session.Execute(new SetValueCommand<string>("重命名", note, "name", v => note.Name = v, note.Name, name));
                break;
        }
    }

    /// <summary>普通动画无法区分冻结内部的多个时刻。游标、BPM 和工作区仍可使用毫秒。</summary>
    internal bool CanPlaceAnimation(TimeRef at, TimeRef? end = null, bool notify = true)
    {
        if (Chart.Tempo.Freezes.Count == 0) return true;
        bool Inside(TimeRef time) => Chart.Tempo.FreezeAt(Chart.Time.ToMs(time)) != null;
        if (!Inside(at) && (end == null || !Inside(end.Value))) return true;
        if (notify) Host?.ShowNotice(new TimelineNotice("节拍冻结中，不能在这里放置 Note 或普通关键帧", NoticeLevel.Hint));
        return false;
    }

    // ---------------- 属性值 ----------------

    /// <summary>
    /// 设置属性在游标处的值: 没有关键帧时改初始值; 有关键帧时改 (或新建) 游标处的关键帧 (同 AE)。
    /// <paramref name="mergeKey"/> 非空时可在事务中链式合并 (拖动数值)。note 的种类按 <see cref="SetNoteKindAtPlayhead"/> 的规则改。
    /// </summary>
    public void SetValue(PropertyRow row, object value, string? mergeKey = null)
    {
        if (row.NoteOwner is { } note && ReferenceEquals(row.Property, note.Properties.Kind) && value is NoteKind kind)
            SetNoteKindAtPlayhead([note], kind, row.Name);
        else SetValueAtPlayhead(row.Property, row.Name, value, mergeKey);
    }

    /// <summary>
    /// 在游标处把这些 note 的种类改成 <paramref name="kind"/> (同 <see cref="SetValueAtPlayhead"/>, 一步撤销)。
    /// 改成 Hold 而还没有结束时间的 note 补一个 (打击时间后 1 拍)。时间线、属性面板都走这里。
    /// </summary>
    public void SetNoteKindAtPlayhead(IReadOnlyList<Note> notes, NoteKind kind, string name = "种类")
    {
        if (notes.Count == 0) return;
        using var tx = Session.BeginTransaction("修改" + name);
        foreach (var n in notes) SetValueAtPlayhead(n.Properties.Kind, name, kind);
        if (kind == NoteKind.Hold)
        {
            var ends = notes.Where(n => n.HoldEnd is null)
                .Select(n => (n, n.HitTime, (TimeRef?)TimeRef.Beat(TimePlacement.Normalize(Rulers.ToBeat(n.HitTime) + 1))))
                .ToList();
            if (ends.Count > 0) Session.Execute(new SetNoteTimesCommand(ends, "修改" + name));
        }
        tx.Commit();
    }

    /// <summary>
    /// 在游标处把属性设为 <paramref name="value"/>: 没有关键帧时改初始值; 有关键帧时改游标处的关键帧, 没有就新建一个。
    /// 时间线、预览、判定线编辑区都走这里。值先经过 <see cref="PropertyRules.Constrain"/> (不透明度 0~1, 合法模式下判定线缩放 ±1),
    /// 新关键帧的缓动经过 <see cref="PropertyRules.KeyframeEasing"/> (合法模式下的判定线缩放为定格)。
    /// </summary>
    public void SetValueAtPlayhead(IAnimatedProperty prop, string name, object value, string? mergeKey = null)
    {
        string desc = "修改" + name;
        bool illegal = Chart.IsIllegalMode;
        value = PropertyRules.Constrain(prop, illegal, value);
        if (!prop.IsAnimated)
        {
            if (Equals(prop.BoxedInitialValue, value)) return;
            Session.Execute(new SetValueCommand<object>(desc, prop, "init", v => prop.BoxedInitialValue = v, prop.BoxedInitialValue, value));
            return;
        }
        if (KeyframeAt(prop, Playhead.Ms) is { } existing)
        {
            if (Equals(existing.BoxedValue, value)) return;
            var replaced = existing.WithValue(value); // 双向关键帧改的是离开值 (游标处显示的就是它), 进入值保留
            Session.Execute(new KeyframesCommand(desc, [new KeyframeChange(prop, existing, replaced)], mergeKey));
            FollowTempoEdit(replaced);
        }
        else
        {
            var target = Grid.PlayheadTimeRef();
            if (prop is not TempoProperty && !CanPlaceAnimation(target)) return;
            var k = PropertyRules.CreateKeyframe(prop, illegal, target, value, Easing.Linear);
            Session.Execute(new KeyframesCommand(desc, [new KeyframeChange(prop, null, k)], mergeKey));
            FollowTempoEdit(k);
        }

        void FollowTempoEdit(IKeyframe key)
        {
            if (key is not TempoKeyframe) return;
            // 前一段缓动的用时可能随终点 BPM 改变，连续拖动仍编辑同一个点。
            double ms = Chart.Time.ToMs(key.Time);
            if (double.IsFinite(ms)) Playhead.Ms = ms;
        }
    }

    public bool TrySetValueFromText(PropertyRow row, string text, int component = -1)
    {
        var current = EditBaseValue(row); // 关键帧表达式: 输入的是存的常量
        if (!ValueFormat.TryParseField(text, current, DisplayOf(row), component, out var value)) return false;
        SetValue(row, value);
        return true;
    }

    /// <summary>游标处有关键帧则删除, 否则以当前值新建 (AE 的"在当前时间添加或移除关键帧")。</summary>
    public void ToggleKeyframeAtPlayhead(PropertyRow row)
    {
        var prop = row.Property;
        if (KeyframeAtPlayhead(row) is { } k)
        {
            Session.Execute(new KeyframesCommand("删除关键帧", [new KeyframeChange(prop, k, null)]));
            return;
        }
        var target = Grid.PlayheadTimeRef();
        if (prop is not TempoProperty && !CanPlaceAnimation(target)) return;
        var nk = PropertyRules.CreateKeyframe(prop, Chart.IsIllegalMode, target, CurrentValue(row), Easing.Linear);
        Session.Execute(new KeyframesCommand("添加关键帧", [new KeyframeChange(prop, null, nk)]));
        Selection.KeyframeSet.Clear();
        Selection.KeyframeSet.Add(new KeyframeRef(prop, nk));
        Selection.NotifyChanged();
    }

    // ---------------- 游标导航 ----------------

    [RelayCommand] private void GoToStart() => Playhead.Ms = 0;
    [RelayCommand] private void GoToEnd() => Playhead.Ms = DurationMs;

    /// <summary>移到上/下一个网格刻度 (细分; PageUp / PageDown、← / →, 同 AE 的上/下一帧; 见 <see cref="TimeGrid.StepTick"/>)。</summary>
    [RelayCommand] private void PreviousTick() => Grid.StepTick(-1);
    [RelayCommand] private void NextTick() => Grid.StepTick(1);

    /// <summary>
    /// 往前/往后移多个刻度 (Shift+PageUp / PageDown、Shift+← / →, 对应 AE 的 10 帧)。
    /// 个数是本机设置 <see cref="UserPreferences.ShiftStepTicks"/> (默认 16)。
    /// </summary>
    [RelayCommand] private void JumpBackTicks() => Grid.StepTick(-ShiftStepTicks);
    [RelayCommand] private void JumpForwardTicks() => Grid.StepTick(ShiftStepTicks);

    /// <summary>Shift+方向键一次移动的刻度数 (设置 → 编辑器)。</summary>
    public int ShiftStepTicks => Preferences.ShiftStepTicks;

    /// <summary>菜单上的文字 (随设置变化), 如 "往前 16 个刻度"。</summary>
    public string JumpBackTicksHeader => $"往前 {ShiftStepTicks} 个刻度";

    public string JumpForwardTicksHeader => $"往后 {ShiftStepTicks} 个刻度";

    /// <summary>跳到上/下一个可见关键帧 (所有展开的属性行)。</summary>
    [RelayCommand] private void PreviousKeyframe() => JumpKeyframe(-1);
    [RelayCommand] private void NextKeyframe() => JumpKeyframe(1);

    private void JumpKeyframe(int dir)
    {
        double cur = Playhead.Ms;
        double best = dir > 0 ? double.PositiveInfinity : double.NegativeInfinity;
        foreach (var row in Rows.OfType<PropertyRow>())
            foreach (var t in KeyframesOf(row).Times)
            {
                if (dir > 0 && t > cur + 0.5 && t < best) best = t;
                if (dir < 0 && t < cur - 0.5 && t > best) best = t;
            }
        if (double.IsFinite(best))
        {
            Playhead.Ms = best;
            EnsurePlayheadVisible();
        }
    }

    /// <summary>某属性行上的上/下一个关键帧 (轨道头的 ◀ ▶ 按钮)。</summary>
    public void JumpKeyframe(PropertyRow row, int dir)
    {
        var times = KeyframesOf(row).Times;
        double cur = Playhead.Ms;
        double? target = dir > 0
            ? times.Where(t => t > cur + 0.5).Cast<double?>().FirstOrDefault()
            : times.Where(t => t < cur - 0.5).Cast<double?>().LastOrDefault();
        if (target is { } t2)
        {
            Playhead.Ms = t2;
            EnsurePlayheadVisible();
        }
    }
}
