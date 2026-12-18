using System.Numerics;
using Axphi.Core.Mathematics;
using Axphi.Core.Scene;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Editing;
using Axphi.Presentation.Timeline;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.Preview;

/// <summary>
/// 预览区 (与 UI 框架无关): 当前帧 (经帧缓存)、视图 (缩放、平移)、背景设置、缓存命令, 以及选中与拖动 (见 Interaction 部分)。
/// 视图只负责把 <see cref="Frame"/> 按 <see cref="WorldToScreen"/> 画出来, 并把指针事件转交过来。
/// </summary>
public sealed partial class PreviewViewModel : ObservableObject
{
    public const double MinZoom = 0.1;
    public const double MaxZoom = 8;

    public PreviewViewModel(DocumentSession session, Playhead playhead, FrameCache cache, SelectionService selection, TimelineViewModel timeline,
        NoteSelection notes)
    {
        Session = session;
        Playhead = playhead;
        Cache = cache;
        Selection = selection;
        Timeline = timeline;
        Notes = notes;
        selection.Changed += (_, _) => OnSelectionChanged();
        notes.Changed += (_, _) => OnSelectionChanged();
        session.ModelChanged += (_, _) =>
        {
            _selectionVersion++;
            _lineNames = null;
        };
        playhead.PropertyChanged += (_, _) => Invalidate();
        // 停下时从播放用的缓存帧换成游标准确时刻的场景
        timeline.Playback.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Audio.PlaybackController.IsPlaying)) Invalidate();
        };
        session.ChartChanged += (_, _) => Invalidate();
        session.DocumentReplaced += (_, _) =>
        {
            _lineNames = null;
            OnPropertyChanged(nameof(BackgroundDim));
            OnPropertyChanged(nameof(ShowAuxiliaryUi));
            OnPropertyChanged(nameof(ShowLineNames));
            OnPropertyChanged(nameof(ShowNoteAnchors));
            OnPropertyChanged(nameof(ShowGameHud));
        };
        cache.Changed += (_, _) => OnPropertyChanged(nameof(CacheInfo));
        // note 剔除范围 (显示面板里的设置, 存在本机): 改了以后缓存作废, 重画
        cache.CullScale = timeline.Preferences.NoteCullScale;
        timeline.Preferences.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(Services.UserPreferences.NoteCullScale)) return;
            cache.CullScale = timeline.Preferences.NoteCullScale;
            Invalidate();
        };
    }

    public DocumentSession Session { get; }
    public Playhead Playhead { get; }
    public FrameCache Cache { get; }

    /// <summary>图层选择 (与时间线共用; 点击、拖动的就是选中的判定线)。</summary>
    public SelectionService Selection { get; }

    /// <summary>属性修改经由时间线 (与时间线上的操作完全一致); 本机设置。</summary>
    public TimelineViewModel Timeline { get; }

    public NoteSelection Notes { get; }

    /// <summary>需要重绘。</summary>
    public event EventHandler? Invalidated;

    public void Invalidate() => Invalidated?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// 预览显示的场景: 停着时是游标准确时刻的场景, 播放时是游标之后最近的缓存帧 (见 <see cref="FrameCache"/>)。
    /// </summary>
    public SceneFrame Frame => Timeline.Playback.IsPlaying ? Cache.GetPlayback(Playhead.Ms) : Cache.GetExact(Playhead.Ms);

    public byte[]? Illustration => Session.Project.Illustration?.Data;

    /// <summary>背景变暗程度 (工程设置, 不进撤销栈)。</summary>
    public double BackgroundDim
    {
        get => Session.Metadata.BackgroundDim;
        set
        {
            value = Math.Clamp(value, 0, 1);
            if (value == Session.Metadata.BackgroundDim) return;
            Session.Metadata.BackgroundDim = value;
            Session.NotifyViewStateChanged();
            OnPropertyChanged();
        }
    }

    // ================= 显示选项 (工程设置, 不进撤销栈) =================

    private string[]? _lineNames;

    /// <summary>辅助 UI: 判定线锚点, 选中判定线的坐标轴。</summary>
    public bool ShowAuxiliaryUi
    {
        get => Session.Metadata.ShowAuxiliaryUi;
        set => SetDisplayOption(Session.Metadata.ShowAuxiliaryUi, value, v => Session.Metadata.ShowAuxiliaryUi = v);
    }

    /// <summary>在锚点旁显示判定线名称。</summary>
    public bool ShowLineNames
    {
        get => Session.Metadata.ShowLineNames;
        set => SetDisplayOption(Session.Metadata.ShowLineNames, value, v => Session.Metadata.ShowLineNames = v);
    }

    /// <summary>显示每个 note 的锚点位置 (按锚点模式), 一条淡线连到 note 中心。</summary>
    public bool ShowNoteAnchors
    {
        get => Session.Metadata.ShowNoteAnchors;
        set => SetDisplayOption(Session.Metadata.ShowNoteAnchors, value, v => Session.Metadata.ShowNoteAnchors = v);
    }

    /// <summary>叠加游戏界面: 进度条、暂停按钮、分数、连击、曲名、难度 (像游戏里那样)。</summary>
    public bool ShowGameHud
    {
        get => Session.Metadata.ShowGameHud;
        set => SetDisplayOption(Session.Metadata.ShowGameHud, value, v => Session.Metadata.ShowGameHud = v);
    }

    [RelayCommand]
    private void ToggleAuxiliaryUi() => ShowAuxiliaryUi = !ShowAuxiliaryUi;

    [RelayCommand]
    private void ToggleGameHud() => ShowGameHud = !ShowGameHud;

    [RelayCommand]
    private void ToggleLineNames() => ShowLineNames = !ShowLineNames;

    [RelayCommand]
    private void ToggleNoteAnchors() => ShowNoteAnchors = !ShowNoteAnchors;

    private void SetDisplayOption(bool current, bool value, Action<bool> set, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (current == value) return;
        set(value);
        Session.NotifyViewStateChanged();
        OnPropertyChanged(name);
    }

    private (string? Label, double Level, string Text) _levelText;

    /// <summary>
    /// 某一帧的游戏界面内容 (关闭时为 null): 进度 = 帧时间 / 合成总长度; 分数与连击按"已判定的 note 全部 Perfect"计算。
    /// 曲名、难度与等级取自谱面信息。
    /// </summary>
    public GameHudState? HudFor(SceneFrame frame)
    {
        if (!ShowGameHud) return null;
        var chart = Session.Chart;
        var info = chart.Info;
        string label = info.DifficultyLabel;
        if (_levelText.Text is null || _levelText.Label != label || !_levelText.Level.Equals(info.Level))
            _levelText = (label, info.Level, GameHud.LevelText(label, info.Level));
        double durationMs = chart.Time.ToMs(chart.Duration);
        int judged = frame.JudgedNotes;
        return new GameHudState(
            GameHud.Progress(frame.TimeMs, durationMs),
            GameHud.AllPerfectScore(judged, frame.TotalNotes),
            judged,
            info.SongName ?? string.Empty,
            _levelText.Text);
    }

    /// <summary>判定线名称 (下标 = 判定线下标), 谱面修改后重建。</summary>
    public IReadOnlyList<string> LineNames => _lineNames ??= Session.Chart.Lines.Select(l => l.Name).ToArray();

    public string CacheInfo => $"已缓存 {Cache.Count} 帧 · {Cache.UsedBytes / (1024.0 * 1024):0.#} MB";

    [RelayCommand]
    private void ClearCache() => Cache.Clear();

    // ================= 视图 =================

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ZoomText))]
    private double _zoom = 1;

    /// <summary>视图中心对应的世界坐标。</summary>
    [ObservableProperty] private Vec2 _pan;

    public string ZoomText => $"{Zoom * 100:0}%";

    public double ViewportWidth { get; private set; } = 800;
    public double ViewportHeight { get; private set; } = 450;

    public void SetViewport(double width, double height)
    {
        ViewportWidth = Math.Max(1, width);
        ViewportHeight = Math.Max(1, height);
        Invalidate();
    }

    /// <summary>每个世界单位多少像素: 缩放 100% 时 16:9 的画面正好放进视口 (留一点边)。</summary>
    public double PixelsPerUnit =>
        Math.Min(ViewportWidth / SceneMetrics.Width, ViewportHeight / SceneMetrics.Height) * 0.96 * Zoom;

    public Affine2 WorldToScreenAffine =>
        Affine2.Translation(-Pan) * Affine2.Scale(PixelsPerUnit, -PixelsPerUnit) * Affine2.Translation(ViewportWidth / 2, ViewportHeight / 2);

    public Matrix3x2 WorldToScreen
    {
        get
        {
            var m = WorldToScreenAffine;
            return new((float)m.M11, (float)m.M12, (float)m.M21, (float)m.M22, (float)m.M31, (float)m.M32);
        }
    }

    public Vec2 ScreenToWorld(double x, double y) =>
        new(Pan.X + (x - ViewportWidth / 2) / PixelsPerUnit, Pan.Y - (y - ViewportHeight / 2) / PixelsPerUnit);

    /// <summary>以屏幕点为中心缩放。</summary>
    public void ZoomAt(double factor, double x, double y)
    {
        var anchor = ScreenToWorld(x, y);
        Zoom = Math.Clamp(Zoom * factor, MinZoom, MaxZoom);
        var after = ScreenToWorld(x, y);
        Pan += anchor - after;
        Invalidate();
    }

    /// <summary>触摸板模式下双指滑动每单位滚动量平移的像素。</summary>
    public const double TrackpadPanPx = 40;

    /// <summary>
    /// 滚轮 / 双指滑动: 默认以指针为中心缩放; 触摸板模式 (<see cref="Services.UserPreferences.TrackpadMode"/>) 下平移,
    /// 按住 Ctrl (macOS 上 ⌘) 时缩放。
    /// </summary>
    public void Wheel(double deltaX, double deltaY, bool ctrl, double x, double y)
    {
        if (Timeline.Preferences.TrackpadMode && !ctrl)
            PanByPixels(deltaX * TrackpadPanPx, deltaY * TrackpadPanPx);
        else
            ZoomAt(Math.Pow(1.15, deltaY != 0 ? deltaY : deltaX), x, y);
    }

    public void PanByPixels(double dx, double dy)
    {
        Pan += new Vec2(-dx / PixelsPerUnit, dy / PixelsPerUnit);
        Invalidate();
    }

    [RelayCommand]
    private void ResetView()
    {
        Zoom = 1;
        Pan = Vec2.Zero;
        Invalidate();
    }
}
