using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Audio;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Editing;
using Axphi.Presentation.Preview;
using Axphi.Presentation.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.Timeline;

/// <summary>
/// 时间线上的一条网格线或刻度。拍网格的 Level: 0 更细, 1 吸附细分, 2 拍, 3 小节 (按拍号); 时间刻度: 0 次, 1 主。
/// <see cref="Covered"/>: 这条母尺的线在别的显示尺 (连音尺等) 的范围里, 被它的刻度代替: 不画线, 不能落上去 (小节线只写小节号)。
/// </summary>
public readonly record struct GridLine(double X, int Level, string? Label, bool Covered = false);

/// <summary>
/// 时间线 (与 UI 框架无关): 行的展开与布局、坐标换算、滚动缩放、选择、命令, 以及指针交互 (见 Interaction 部分)。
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
    private readonly HashSet<KeyframeRef> _selectedKeyframes = [];
    private readonly HashSet<TrackNode> _selectedNodes = new(ReferenceEqualityComparer.Instance);
    /// <summary>选中的属性 (在轨道头上单击属性名, 同 AE): 粘贴关键帧时优先粘到这里。</summary>
    private readonly HashSet<IAnimatedProperty> _selectedProperties = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<JudgeLine, (long Version, double[] Times)> _noteTimes = new(ReferenceEqualityComparer.Instance);
    private List<TimelineRow> _rows = [];
    private bool _rowsDirty = true;
    private TrackNode? _rangeAnchor;
    private bool _noteRowsExpanded = true;

    /// <summary>
    /// 属性显示在时间线上的 note: 最近一次恰好选中的那一个。取消选中 (例如在它的属性行空白处单击) 后仍然显示,
    /// 直到明确收起: 点 note 行的小三角折叠、折叠所在的判定线 (这两种在它没被选中时), 选中别的 note (一个或多个), 或者它被删除。
    /// </summary>
    private Note? _propertiesNote;

    public TimelineViewModel(DocumentSession session, Playhead playhead, AudioTrack audio, PlaybackController playback, FrameCache cache,
        NoteSelection notes, UserPreferences? preferences = null)
    {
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
        // 尺子道里指定的显示尺 (存在工程里) 决定吸附和落点
        Snapper.DisplayChoice = () => ChosenDisplayRulers;
        Session = session;
        Playhead = playhead;
        Audio = audio;
        Playback = playback;
        Notes = notes;
        // 只选中一个 note 时, 它的属性显示在所属判定线下 (取消选中后保留, 见 _propertiesNote)
        notes.Changed += (_, e) =>
        {
            _rowsDirty = true;
            // 单独选中一个 note: 显示它的属性; 选中多个: 不显示某一个的 (同以前); 取消选中 (没有选中的): 保留
            if (SingleSelectedNote() is { } single) _propertiesNote = single.Note;
            else if (notes.Count > 1) _propertiesNote = null;
            if (notes.Count > 0) SelectRuler(null);
            DropKeyframesForNewNotes(e is NoteSelectionChangedEventArgs { IsAdditive: true });
            Invalidate();
        };
        session.ChartChanged += (_, _) =>
        {
            _rowsDirty = true;
            PruneSelection();
            ValidateRulerDraft();
            if (_selectedRuler is { } sel && !Chart.Rulers.Contains(sel)) SelectRuler(null);
            OnPropertyChanged(nameof(PlayheadBeat)); // 拍号、BPM 改了
            Invalidate();
        };
        // note 时间改了 (拖动、撤销) 时版本号不变, 按谱面修改清掉缓存
        session.ModelChanged += (_, _) => { _noteTimes.Clear(); _noteSpans.Clear(); _snapCache = null; };
        session.DocumentReplaced += (_, _) => ResetForNewDocument();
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
        // 暂停时游标落到最近的最小单位上 (播放时连续走)
        playback.QuantizeOnPause = ms => ClampTime(QuantizeTime(ms));
        ResetForNewDocument();
    }

    public DocumentSession Session { get; }
    public Playhead Playhead { get; }
    public AudioTrack Audio { get; }
    public PlaybackController Playback { get; }

    /// <summary>选中的 note (预览、判定线编辑区共用)。</summary>
    public NoteSelection Notes { get; }

    /// <summary>帧缓存: 时间尺底部的绿条显示已缓存的区间。</summary>
    public FrameCache Cache { get; }
    public Snapper Snapper { get; } = new();

    /// <summary>本机的使用习惯设置 (坐标写法等; 判定线编辑区、属性面板共用这一份)。</summary>
    public UserPreferences Preferences { get; }

    /// <summary>界面上坐标的写法 (只影响显示和输入的数值)。</summary>
    public CoordinateDisplay Coordinates => Preferences.Coordinates;

    public Chart Chart => Session.Chart;
    /// <summary>
    /// 时间线换算时间、画网格和所有东西用的尺子。平时就是谱面的尺子; 拖动 BPM 关键帧时是拖动开始时的副本 (见 <see cref="FreezeTempo"/>),
    /// 网格和画出来的东西都不动, 被拖的关键帧沿着这个网格移动、吸附。
    /// </summary>
    public RulerGraph Rulers => _frozenRulers ?? Chart.Rulers;

    /// <summary>需要重绘。</summary>
    public event EventHandler? Invalidated;

    /// <summary>请求视图在某行上显示改名输入框。</summary>
    public event EventHandler<TimelineRow>? RenameRequested;

    /// <summary>请求视图在某属性行的某个分量上显示数值输入框。</summary>
    public event EventHandler<(PropertyRow Row, int Component)>? ValueEditRequested;

    public void Invalidate() => Invalidated?.Invoke(this, EventArgs.Empty);

    // ================= 视口与坐标 =================

    [ObservableProperty] private double _pxPerMs = 0.1;
    [ObservableProperty] private double _scrollMs;
    [ObservableProperty] private double _scrollY;

    public double ViewportWidth { get; private set; } = 1000;
    public double ViewportHeight { get; private set; } = 300;

    /// <summary>轨道头宽度 (由视图设置), 用于计算轨道头里各列的位置。</summary>
    public double HeaderWidth { get; set; } = 330;

    public double DurationMs => Rulers.ToMs(Chart.Duration);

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

    /// <summary>游标限制在合成范围内。</summary>
    public double ClampTime(double ms) => Math.Clamp(ms, 0, Math.Max(0, DurationMs));

    private bool IsVisibleX(double x) => x >= 0 && x <= ViewportWidth - 4;

    private void ClampScroll()
    {
        ScrollMs = Math.Clamp(ScrollMs, MinScrollMs, Math.Max(MinScrollMs, MaxScrollMs));
        ScrollY = Math.Clamp(ScrollY, 0, MaxScrollY);
        Session.Metadata.TimelineScrollOffset = ScrollMs;
    }

    private void ResetForNewDocument()
    {
        ResetBpmRampState();
        CancelRulerCreation();
        _expandedLines.Clear();
        _revealFilters.Clear();
        _propertiesNote = null;
        _selectedKeyframes.Clear();
        _selectedMeterBeats.Clear();
        _selectedNodes.Clear();
        _selectedProperties.Clear();
        _noteTimes.Clear();
        _noteSpans.Clear();
        _snapCache = null;
        _rowsDirty = true;
        _selectedRuler = null;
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
        Session.NotifyViewStateChanged();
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
        Session.NotifyViewStateChanged();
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

    /// <summary>判定线的存在区间 (毫秒), 无限的一端取 ±∞。</summary>
    public (double Start, double End) SpanOf(JudgeLine line) =>
        (line.Start is { } s ? Rulers.ToMs(s) : double.NegativeInfinity,
         line.End is { } e ? Rulers.ToMs(e) : double.PositiveInfinity);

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
        for (int i = 0; i < times.Count; i++)
            if (Math.Abs(times[i] - ms) <= tol) return kfs[i];
        return null;
    }

    /// <summary>网格线最小间距 (像素): 再密就换粗一级 (同旧版)。</summary>
    public const double MinGridPx = 8;

    /// <summary>标签 (小节号、"小节.拍") 的最小间距 (像素)。</summary>
    public const double MinLabelPx = 40;

    /// <summary>时间的最小单位: 每拍分几份 (固定 32, 即 128 分音符; 4/4 拍一小节 128 份, 同旧版的 tick)。</summary>
    public int UnitsPerBeat => Snapper.UnitsPerBeat;

    /// <summary>
    /// 网格线 (按拍号分组, 见 <see cref="MeterGrid"/>)。放大时动态加细, 最细到 <see cref="UnitsPerBeat"/> 的一份 (1/32 拍);
    /// 间距小于 <see cref="MinGridPx"/> 的层级不画。
    /// <see cref="GridLine.Level"/>: 3 小节, 2 拍 (拍号的分母音符), 1 吸附细分, 0 更细。
    /// <para>BPM 为 0 的冻结里拍子不走, 没有网格线; 冻结结束 (拍子接着走) 的地方再画一条冻结那一拍的线 (不写标签; 那一拍不在线上时按吸附细分画),
    /// 那里是冻结 (只有毫秒) 和拍子的交界, 也是吸附目标 (见 <see cref="Snapper"/>)。最后是无限冻结时, 网格画到冻结的那一拍为止。</para>
    /// </summary>
    public IReadOnlyList<GridLine> BeatGrid()
    {
        var result = new List<GridLine>();
        double leftBeat = Rulers.ToLocal(RulerId.Beat, XToMs(0));
        double rightBeat = Rulers.ToLocal(RulerId.Beat, XToMs(ViewportWidth));
        if (!double.IsFinite(leftBeat) || !double.IsFinite(rightBeat)) return result;
        double b0 = Math.Floor(leftBeat) - 1, b1 = Math.Min(Math.Ceiling(rightBeat) + 1, Rulers.Tempo.MaxReachableBeat);
        if (b1 <= b0) return result;

        double beatPx = (MsToX(Rulers.ToMs(TimeRef.Beat(b1))) - MsToX(Rulers.ToMs(TimeRef.Beat(b0)))) / (b1 - b0);
        if (!double.IsFinite(beatPx) || beatPx <= 0) return result;

        var display = DisplayRulers;
        var lines = MeterGrid.Build(Meters, b0, b1, beatPx, Snapper.BeatDivision, UnitsPerBeat, MinGridPx, MinLabelPx);
        foreach (var g in lines)
        {
            double ms = Rulers.ToMs(TimeRef.Beat(g.Beat));
            double x = MsToX(ms);
            if (!(x >= -1 && x <= ViewportWidth + 1)) continue;
            result.Add(new GridLine(x, g.Level, g.Label, !IsMotherShown(display, ms)));
        }

        // 冻结结束的地方: 冻结那一拍的线再画一次
        bool added = false;
        foreach (var f in Rulers.Tempo.Freezes)
        {
            if (f.IsEndless) continue;
            double x = MsToX(f.EndMs);
            if (!(x >= -1 && x <= ViewportWidth + 1)) continue;
            int level = 1;
            foreach (var g in lines)
                if (Math.Abs(g.Beat - f.Beat) < 1e-9) level = Math.Max(level, g.Level);
            result.Add(new GridLine(x, level, null, !IsMotherShown(display, f.EndMs)));
            added = true;
        }
        if (added) result.Sort((a, b) => a.X.CompareTo(b.X));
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

    /// <summary>母尺在 <paramref name="ms"/> 处是显示尺 (或正好在母尺那一段的边上)。</summary>
    internal static bool IsMotherShown(DisplayRulerMap display, double ms)
    {
        const double eps = 1e-6;
        return display.At(ms + eps) == RulerId.Beat || display.At(ms - eps) == RulerId.Beat;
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

    public IReadOnlyCollection<KeyframeRef> SelectedKeyframes => _selectedKeyframes;
    public IReadOnlyCollection<TrackNode> SelectedNodes => _selectedNodes;

    /// <summary>选中的属性 (轨道头上单击属性名)。</summary>
    public IReadOnlyCollection<IAnimatedProperty> SelectedProperties => _selectedProperties;

    public bool IsSelected(KeyframeRef k) => _selectedKeyframes.Contains(k);

    public bool IsSelected(TimelineRow row) => row switch
    {
        LineRow l => _selectedNodes.Contains(l.Track),
        GroupRow g => _selectedNodes.Contains(g.Group),
        PropertyRow p => _selectedProperties.Contains(p.Property),
        _ => false,
    };

    /// <summary>选择变化 (属性面板等据此刷新)。</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>选中的判定线 (时间线、预览共用的图层选择), 按判定线列表顺序; 包括折叠在线组里的。</summary>
    public IEnumerable<JudgeLine> SelectedLines =>
        Chart.Lines.Where(l => Chart.Layout.FindTrack(l.Id) is { } t && _selectedNodes.Contains(t));

    /// <summary>选中的判定线, 按时间线上的叠放顺序 (从上到下)。粘贴多个图层的关键帧时按这个顺序对应。</summary>
    public IReadOnlyList<JudgeLine> SelectedLinesInStackOrder() =>
        Chart.Layout.Descendants().OfType<LineTrack>().Where(_selectedNodes.Contains)
            .Select(t => Chart.FindLine(t.LineId)).OfType<JudgeLine>().ToList();

    /// <summary>只选中这些判定线 (粘贴关键帧之后: 关键帧所在的图层)。不改关键帧和属性的选择。</summary>
    public void SelectLayersOf(IEnumerable<JudgeLine> lines)
    {
        _selectedNodes.Clear();
        SelectOwnerLayers(lines, []);
        RaiseSelectionChanged();
    }

    public bool IsLineSelected(JudgeLine line) =>
        Chart.Layout.FindTrack(line.Id) is { } t && _selectedNodes.Contains(t);

    /// <summary>选中判定线 (预览里点击)。<paramref name="toggle"/> 为 true 时切换它的选中状态, 否则只选它。</summary>
    public void SelectLine(JudgeLine line, bool toggle)
    {
        if (Chart.Layout.FindTrack(line.Id) is not { } track) return;
        if (toggle)
        {
            if (!_selectedNodes.Remove(track)) _selectedNodes.Add(track);
        }
        else
        {
            if (_selectedNodes.Count == 1 && _selectedNodes.Contains(track) && _selectedProperties.Count == 0) return;
            _selectedNodes.Clear();
            _selectedNodes.Add(track);
            _selectedProperties.Clear();
        }
        _rangeAnchor = track;
        RaiseSelectionChanged();
    }

    public void ClearLayerSelection()
    {
        if (_selectedNodes.Count == 0 && _selectedProperties.Count == 0) return;
        _selectedNodes.Clear();
        _selectedProperties.Clear();
        RaiseSelectionChanged();
    }

    /// <summary>取消选中所有关键帧 (连同拍号点, 它们和关键帧一起选择)。</summary>
    public void ClearKeyframeSelection()
    {
        if (_selectedKeyframes.Count == 0 && _selectedMeterBeats.Count == 0) return;
        _selectedKeyframes.Clear();
        _selectedMeterBeats.Clear();
        RaiseSelectionChanged();
    }

    private void RaiseSelectionChanged()
    {
        // 选了别的东西: 尺子道里选中的尺子取消 (Delete / X 删的是新选中的东西)
        SelectRuler(null);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        DeleteSelectionCommand.NotifyCanExecuteChanged();
        SplitKeyframesCommand.NotifyCanExecuteChanged();
        UnsplitKeyframesCommand.NotifyCanExecuteChanged();
        Invalidate();
    }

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
        if (range && _rangeAnchor is not null)
        {
            var structural = Rows.Select(NodeOf).Where(n => n is not null).ToList();
            int a = structural.IndexOf(_rangeAnchor), b = structural.IndexOf(node);
            if (a >= 0 && b >= 0)
            {
                if (!toggle)
                {
                    _selectedNodes.Clear();
                    _selectedProperties.Clear();
                }
                for (int i = Math.Min(a, b); i <= Math.Max(a, b); i++) _selectedNodes.Add(structural[i]!);
            }
        }
        else if (toggle)
        {
            if (!_selectedNodes.Remove(node)) _selectedNodes.Add(node);
            _rangeAnchor = node;
        }
        else
        {
            _selectedNodes.Clear();
            _selectedNodes.Add(node);
            _selectedProperties.Clear();
            _rangeAnchor = node;
        }
        RaiseSelectionChanged();
    }

    /// <summary>
    /// 单击属性名 (同 AE): 选中这个属性和它的全部关键帧, 连同所在的图层。<paramref name="toggle"/> (Ctrl/Shift) 时加选或取消。
    /// 粘贴关键帧时选中的属性优先作为目标 (见 ClipboardController)。
    /// </summary>
    public void SelectProperty(PropertyRow row, bool toggle)
    {
        var prop = row.Property;
        bool on = !toggle || !_selectedProperties.Contains(prop);
        if (!toggle)
        {
            _selectedProperties.Clear();
            _selectedKeyframes.Clear();
            _selectedMeterBeats.Clear();
        }
        if (on)
        {
            _selectedProperties.Add(prop);
            foreach (var k in prop.KeyframeList) _selectedKeyframes.Add(new KeyframeRef(prop, k));
            if (row.Owner is { } line) SelectOwnerLayers([line], toggle ? _selectedNodes.ToList() : []);
            if (!toggle) DropNotesForNewKeyframes();
        }
        else
        {
            _selectedProperties.Remove(prop);
            _selectedKeyframes.RemoveWhere(k => ReferenceEquals(k.Property, prop));
        }
        RaiseSelectionChanged();
    }

    /// <summary>
    /// 选中关键帧时也选中它们所在的图层 (同 AE): 图层选择 = <paramref name="baseNodes"/> ∪ 这些判定线。
    /// 不触发 <see cref="SelectionChanged"/> (调用方随后统一触发)。
    /// </summary>
    private void SelectOwnerLayers(IEnumerable<JudgeLine> lines, IReadOnlyCollection<TrackNode> baseNodes)
    {
        var tracks = lines.Select(l => Chart.Layout.FindTrack(l.Id)).OfType<TrackNode>().ToList();
        if (tracks.Count == 0) return;
        _selectedNodes.Clear();
        _selectedNodes.UnionWith(baseNodes);
        _selectedNodes.UnionWith(tracks);
        _rangeAnchor = tracks[^1];
    }

    /// <summary>属性还在谱面里 (判定线、note 被删除后它们的属性就不在了)。</summary>
    private bool IsLiveProperty(IAnimatedProperty prop)
    {
        if (ReferenceEquals(prop, Chart.TempoProperty)) return true;
        foreach (var line in Chart.Lines)
        {
            foreach (var d in PropertyCatalog.Line)
                if (ReferenceEquals(d.Get(line), prop)) return true;
            foreach (var n in line.Notes)
                foreach (var d in PropertyCatalog.Note)
                    if (ReferenceEquals(d.Get(n), prop)) return true;
        }
        return false;
    }

    private HashSet<Note> _knownSelectedNotes = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// note 和关键帧是同等的选择对象 (复制、剪切、删除一起处理两者), 和别的软件里选择多个对象一样:
    /// 不按修饰键选中新的 note (单击、框选、放置; 预览、判定线编辑区、时间线的 note 行) 时取消选中关键帧
    /// (选中的 note 自己的属性上的除外); 按着 Ctrl / Shift 加选 (<paramref name="additive"/>) 时关键帧保留。
    /// 时间线上的框选同时框到关键帧和 note 时两者都保留; 只是去掉了 note (撤销、取消选中) 时也不动。
    /// 反过来见 <see cref="DropNotesForNewKeyframes"/>。
    /// </summary>
    private void DropKeyframesForNewNotes(bool additive)
    {
        var now = Notes.Items.ToHashSet<Note>(ReferenceEqualityComparer.Instance);
        bool added = now.Any(n => !_knownSelectedNotes.Contains(n));
        _knownSelectedNotes = now;
        if (!added || additive || _drag == DragKind.Marquee || _selectedKeyframes.Count == 0) return;
        var own = now.SelectMany(n => PropertyCatalog.Note.Select(d => d.Get(n)))
            .ToHashSet<IAnimatedProperty>(ReferenceEqualityComparer.Instance);
        if (_selectedKeyframes.RemoveWhere(k => !own.Contains(k.Property)) > 0) RaiseSelectionChanged();
    }

    /// <summary>
    /// 不按修饰键选中关键帧 (单击关键帧、单击属性名) 时取消选中 note, 同 <see cref="DropKeyframesForNewNotes"/> 反过来。
    /// 选中的关键帧所在属性的 note (只选中一个 note 时它的属性显示在时间线上) 保留, 否则它的属性行会消失。
    /// </summary>
    private void DropNotesForNewKeyframes()
    {
        if (Notes.Count == 0) return;
        var owners = KeyframeOwnerNotes();
        var keep = Notes.Items.Where(owners.Contains).ToList();
        if (keep.Count != Notes.Count) Notes.Set(keep, additive: true);
    }

    /// <summary>选中的关键帧所在属性属于的那些 note (选中的 note 里的)。</summary>
    private HashSet<Note> KeyframeOwnerNotes()
    {
        var owners = new HashSet<Note>(ReferenceEqualityComparer.Instance);
        if (_selectedKeyframes.Count == 0 || Notes.Count == 0) return owners;
        var props = _selectedKeyframes.Select(k => k.Property).ToHashSet(ReferenceEqualityComparer.Instance);
        foreach (var n in Notes.Items)
            if (PropertyCatalog.Note.Any(d => props.Contains(d.Get(n)))) owners.Add(n);
        return owners;
    }

    /// <summary>
    /// 复制、剪切、删除时作为对象处理的 note (连同所在判定线): 选中的 note, 但不包括选中的关键帧所在属性的 note
    /// (那时 note 只是关键帧的主人, 要处理的是它属性上的关键帧, 不是整个 note)。
    /// </summary>
    public List<(JudgeLine Line, Note Note)> SelectedItemNotes()
    {
        var owners = KeyframeOwnerNotes();
        return Notes.WithLines().Where(x => !owners.Contains(x.Note)).ToList();
    }

    /// <summary>
    /// 删除选中的关键帧 (连同拍号点) 和 note (<see cref="SelectedItemNotes"/>), 两者都有时一步撤销。
    /// 都没选中时返回 false (这时 Delete 删的是选中的图层)。主窗口的 Delete 和判定线编辑区里的 Delete 都走这里。
    /// </summary>
    public bool DeleteSelectedItems()
    {
        var notes = SelectedItemNotes();
        bool keyframes = _selectedKeyframes.Count > 0 || _selectedMeterBeats.Count > 0;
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

    /// <summary>删掉指向已不存在对象的选择 (撤销、删除之后)。</summary>
    private void PruneSelection()
    {
        bool changed = _selectedKeyframes.RemoveWhere(k => k.Property.IndexOfKeyframe(k.Keyframe) < 0) > 0;
        changed |= PruneMeterSelection();
        var alive = Chart.Layout.Descendants().ToHashSet(ReferenceEqualityComparer.Instance);
        changed |= _selectedNodes.RemoveWhere(n => !alive.Contains(n)) > 0;
        if (_selectedProperties.Count > 0) changed |= _selectedProperties.RemoveWhere(p => !IsLiveProperty(p)) > 0;
        if (changed) RaiseSelectionChanged();
    }

    /// <summary>只选中这些图层/线组 (粘贴、复制图层之后)。</summary>
    public void SelectNodes(IEnumerable<TrackNode> nodes)
    {
        _selectedNodes.Clear();
        _rangeAnchor = null;
        foreach (var n in nodes)
        {
            _selectedNodes.Add(n);
            _rangeAnchor = n;
        }
        RaiseSelectionChanged();
    }

    /// <summary>只选中这些关键帧 (粘贴关键帧之后)。</summary>
    public void SelectKeyframes(IEnumerable<KeyframeRef> keyframes)
    {
        _selectedKeyframes.Clear();
        _selectedMeterBeats.Clear();
        _selectedKeyframes.UnionWith(keyframes);
        RaiseSelectionChanged();
    }

    [RelayCommand]
    private void SelectAllLayers()
    {
        _selectedNodes.Clear();
        foreach (var r in Rows)
            if (NodeOf(r) is { } n) _selectedNodes.Add(n);
        RaiseSelectionChanged();
    }

    // ================= 编辑命令 =================

    /// <summary>新节点的插入位置: 选中项之后, 否则根末尾。</summary>
    internal (LineGroup Parent, int Index) InsertionPoint()
    {
        var last = Rows.Select(NodeOf).LastOrDefault(n => n is not null && _selectedNodes.Contains(n));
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
        _selectedNodes.Clear();
        if (Chart.Layout.FindTrack(line.Id) is { } t) _selectedNodes.Add(t);
        RaiseSelectionChanged();
    }

    [RelayCommand]
    private void NewGroup()
    {
        var (parent, index) = InsertionPoint();
        var group = new LineGroup { Name = $"线组 {Chart.Layout.Descendants().OfType<LineGroup>().Count() + 1}" };
        Session.Execute(new AddGroupCommand(parent, group, index));
        _selectedNodes.Clear();
        _selectedNodes.Add(group);
        RaiseSelectionChanged();
    }

    /// <summary>把选中的图层/线组放进一个新线组 (位置在第一个选中项处)。</summary>
    [RelayCommand]
    private void GroupSelection()
    {
        var nodes = TopLevelSelected();
        if (nodes.Count == 0) return;
        var first = nodes[0];
        var parent = first.Parent ?? Chart.Layout;
        var group = new LineGroup { Name = $"线组 {Chart.Layout.Descendants().OfType<LineGroup>().Count() + 1}" };
        using var tx = Session.BeginTransaction("编组");
        Session.Execute(new AddGroupCommand(parent, group, parent.IndexOf(first)));
        for (int i = 0; i < nodes.Count; i++) Session.Execute(new MoveTrackNodeCommand(nodes[i], group, i));
        tx.Commit();
        _selectedNodes.Clear();
        _selectedNodes.Add(group);
        RaiseSelectionChanged();
    }

    /// <summary>解散选中的线组: 内容移到线组原来的位置。</summary>
    [RelayCommand]
    private void Ungroup()
    {
        var groups = TopLevelSelected().OfType<LineGroup>().ToList();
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
        if (_selectedKeyframes.Count > 0 || _selectedMeterBeats.Count > 0)
        {
            if (_selectedKeyframes.Count == 0 && meters.Count == 0) return;
            using var del = Session.BeginTransaction(_selectedKeyframes.Count > 0 ? "删除关键帧" : "删除拍号点");
            if (_selectedKeyframes.Count > 0)
                Session.Execute(new KeyframesCommand("删除关键帧",
                    _selectedKeyframes.Select(k => new KeyframeChange(k.Property, k.Keyframe, null))));
            if (meters.Count > 0)
                Session.Execute(new SetMetersCommand(Meters, Meters.Without(meters), "删除拍号点"));
            del.Commit();
            _selectedKeyframes.Clear();
            _selectedMeterBeats.Clear();
            RaiseSelectionChanged();
            return;
        }

        var nodes = TopLevelSelected();
        if (nodes.Count == 0) return;
        var deleting = nodes.SelectMany(n => n is LineGroup g ? g.Descendants().Prepend(g) : [n]).OfType<LineTrack>()
            .Select(t => t.LineId).ToHashSet();
        var warnings = new List<string>();
        using var tx = Session.BeginTransaction("删除图层");
        foreach (var n in nodes) DeleteNode(n, deleting, warnings);
        tx.Commit();
        _selectedNodes.Clear();
        RaiseSelectionChanged();
        if (warnings.Count > 0)
        {
            LastParentWarning = "删除父级时无法完全保持子线的位置:\n" + string.Join("\n", warnings);
            RaiseParentWarning(LastParentWarning);
        }
    }

    /// <summary>能否删除: 有选中的关键帧; 或选中了拍号点且其中有能删的 (不是第 0 拍的); 都没选中时看有没有选中的图层。</summary>
    private bool CanDeleteSelection() =>
        _selectedKeyframes.Count > 0
        || (_selectedMeterBeats.Count > 0 ? DeletableSelectedMeters().Count > 0 : _selectedNodes.Count > 0);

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
            var reselect = plan.New is { } n
                ? LineTransformState.KeyframePairs(child, plan.Old, n).Where(x => IsSelected(new KeyframeRef(x.Property, x.From))).ToList()
                : [];
            Session.Execute(new SetParentCommand(child, grandparent, plan.Old, plan.New, "删除图层"));
            foreach (var (prop, _, to) in reselect) _selectedKeyframes.Add(new KeyframeRef(prop, to));
            string name = string.IsNullOrEmpty(child.Name) ? "判定线" : child.Name;
            warnings.AddRange(plan.Warnings.Select(w => $"{name}: {w}"));
        }
    }

    /// <summary>选中的节点里, 祖先没被选中的那些 (按显示顺序)。</summary>
    internal List<TrackNode> TopLevelSelected()
    {
        var ordered = Chart.Layout.Descendants().Where(_selectedNodes.Contains).ToList();
        return ordered.Where(n => !Ancestors(n).Any(_selectedNodes.Contains)).ToList();
    }

    private static IEnumerable<TrackNode> Ancestors(TrackNode n)
    {
        for (var p = n.Parent; p is not null; p = p.Parent) yield return p;
    }

    [RelayCommand]
    private void RenameSelection()
    {
        var row = Rows.FirstOrDefault(r => IsSelected(r));
        if (row is not null) RenameRequested?.Invoke(this, row);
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

    // ---------------- 属性值 ----------------

    /// <summary>
    /// 设置属性在游标处的值: 没有关键帧时改初始值; 有关键帧时改 (或新建) 游标处的关键帧 (同 AE)。
    /// <paramref name="mergeKey"/> 非空时可在事务中链式合并 (拖动数值)。
    /// </summary>
    public void SetValue(PropertyRow row, object value, string? mergeKey = null) =>
        SetValueAtPlayhead(row.Property, row.Name, value, mergeKey);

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
            ReplaceSelected(prop, existing, replaced); // 先改选择: 执行后会清理失效的选择
            Session.Execute(new KeyframesCommand(desc, [new KeyframeChange(prop, existing, replaced)], mergeKey));
        }
        else
        {
            var k = PropertyRules.CreateKeyframe(prop, illegal, PlayheadTimeRef(), value, Easing.Linear);
            Session.Execute(new KeyframesCommand(desc, [new KeyframeChange(prop, null, k)], mergeKey));
        }
    }

    public bool TrySetValueFromText(PropertyRow row, string text, int component = -1)
    {
        var type = row.Property.ValueType;
        var current = EditBaseValue(row); // 关键帧表达式: 输入的是存的常量
        var display = DisplayOf(row);
        object value;
        if (component >= 0 && ValueFormat.ScrubComponents(type) == 2)
        {
            string composed = component == 0 ? text : ", " + text;
            if (!ValueFormat.TryParse(type, composed, current, display, out value)) return false;
        }
        else if (!ValueFormat.TryParse(type, text, current, display, out value)) return false;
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
        var nk = PropertyRules.CreateKeyframe(prop, Chart.IsIllegalMode, PlayheadTimeRef(), CurrentValue(row), Easing.Linear);
        Session.Execute(new KeyframesCommand("添加关键帧", [new KeyframeChange(prop, null, nk)]));
        _selectedKeyframes.Clear();
        _selectedKeyframes.Add(new KeyframeRef(prop, nk));
        RaiseSelectionChanged();
    }

    /// <summary>游标落在网格上时用网格时间, 否则自由时间。</summary>

    private void ReplaceSelected(IAnimatedProperty prop, IKeyframe oldK, IKeyframe newK)
    {
        if (_selectedKeyframes.Remove(new KeyframeRef(prop, oldK)))
            _selectedKeyframes.Add(new KeyframeRef(prop, newK));
    }

    // ---------------- 游标导航 ----------------

    [RelayCommand] private void GoToStart() => Playhead.Ms = 0;
    [RelayCommand] private void GoToEnd() => Playhead.Ms = DurationMs;

    /// <summary>移到上/下一个网格刻度 (细分; PageUp / PageDown、← / →, 同 AE 的上/下一帧)。</summary>
    [RelayCommand] private void PreviousTick() => StepTick(-1);
    [RelayCommand] private void NextTick() => StepTick(1);

    /// <summary>
    /// 往前/往后移多个刻度 (Shift+PageUp / PageDown、Shift+← / →, 对应 AE 的 10 帧)。
    /// 个数是本机设置 <see cref="UserPreferences.ShiftStepTicks"/> (默认 16)。
    /// </summary>
    [RelayCommand] private void JumpBackTicks() => StepTick(-ShiftStepTicks);
    [RelayCommand] private void JumpForwardTicks() => StepTick(ShiftStepTicks);

    /// <summary>Shift+方向键一次移动的刻度数 (设置 → 编辑器)。</summary>
    public int ShiftStepTicks => Preferences.ShiftStepTicks;

    /// <summary>菜单上的文字 (随设置变化), 如 "往前 16 个刻度"。</summary>
    public string JumpBackTicksHeader => $"往前 {ShiftStepTicks} 个刻度";

    public string JumpForwardTicksHeader => $"往后 {ShiftStepTicks} 个刻度";

    /// <summary>
    /// 游标移动 <paramref name="steps"/> 个网格刻度: 不在刻度上时第一步先落到前/后一个刻度上。不超出合成 (0 ~ 合成结尾)。
    /// 刻度是显示尺的刻度 (母尺是吸附的节拍细分, 连音尺等的范围里是它们的刻度, 见 <see cref="DisplayRulerMap"/>; ← / → 一次移动一个);
    /// 判定线编辑区的滚轮和 ↑ / ↓ 也按它移动。
    /// </summary>
    public void StepTick(int steps)
    {
        if (steps == 0) return;
        int div = Math.Max(1, Snapper.BeatDivision), dir = Math.Sign(steps);
        var display = DisplayRulers;
        double ms = Playhead.Ms;
        for (int i = 0; i < Math.Abs(steps); i++)
        {
            const double eps = 1e-3;
            double next = double.NaN;
            foreach (var t in display.TicksAround(ms + dir * eps, div))
                if (dir > 0 ? t.Ms > ms + eps && !(t.Ms >= next) : t.Ms < ms - eps && !(t.Ms <= next)) next = t.Ms;
            if (!double.IsFinite(next)) break;
            ms = next;
        }
        if (double.IsFinite(ms)) Playhead.Ms = ClampTime(ms);
        EnsurePlayheadVisible();
    }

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
