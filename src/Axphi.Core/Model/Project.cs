using Axphi.Core.Timing;

namespace Axphi.Core.Model;

/// <summary>工程里嵌入的文件 (音频、曲绘)。</summary>
public sealed record ProjectAsset(string FileName, byte[] Data);

/// <summary>
/// 工程元数据: 编辑器状态, 不属于谱面本身, 也不进撤销栈。
/// </summary>
public sealed class ProjectMetadata
{
    /// <summary>音频偏移 (毫秒, 正数表示音频推后)。</summary>
    public double AudioOffsetMs { get; set; }
    public double AudioVolume { get; set; } = 1;
    /// <summary>音频行展开 (显示音量、BPM、拍号), 随工程保存。新建、导入的工程展开; 打开保存过的工程按保存时的状态。</summary>
    public bool AudioTrackExpanded { get; set; } = true;
    public bool AudioTrackLocked { get; set; }

    public double PlayheadMs { get; set; }
    /// <summary>时间线左边缘的时间 (毫秒)。</summary>
    public double TimelineScrollOffset { get; set; }

    /// <summary>时间线缩放: 每毫秒多少像素。</summary>
    public double TimelineZoom { get; set; } = 0.1;

    /// <summary>工作区起点; null 表示合成开头。</summary>
    public TimeRef? WorkAreaStart { get; set; }

    /// <summary>工作区终点; null 表示合成结尾。</summary>
    public TimeRef? WorkAreaEnd { get; set; }

    /// <summary>播放时在工作区内循环。</summary>
    public bool LoopWorkArea { get; set; } = true;

    public double PlaybackSpeed { get; set; } = 1;
    public bool PreservePitch { get; set; } = true;

    /// <summary>播放时是否有打击音。</summary>
    public bool HitsoundsEnabled { get; set; } = true;
    public double HitsoundVolume { get; set; } = 0.8;

    /// <summary>播放时是否有节拍器 (每拍一声, 小节第一拍重音)。</summary>
    public bool MetronomeEnabled { get; set; }

    /// <summary>节拍器音量 (0 ~ 2, 1 即 100%), 与打击音音量分开。</summary>
    public double MetronomeVolume { get; set; } = 1;

    /// <summary>预览显示辅助 UI (判定线锚点, 选中判定线的坐标轴)。</summary>
    public bool ShowAuxiliaryUi { get; set; } = true;

    /// <summary>预览在锚点旁显示判定线名称。</summary>
    public bool ShowLineNames { get; set; }

    /// <summary>
    /// 预览显示每个 note 的锚点位置 (按锚点模式), 用一条淡线连到 note 中心。
    /// 文件里仍叫 showNoteCenters (以前这个选项画的是 note 中心), 旧工程打开后照旧。
    /// </summary>
    [System.Text.Json.Serialization.JsonPropertyName("showNoteCenters")]
    public bool ShowNoteAnchors { get; set; }

    /// <summary>预览叠加游戏界面 (进度条、暂停按钮、分数、连击、曲名、难度)。</summary>
    public bool ShowGameHud { get; set; } = true;

    /// <summary>背景 (曲绘) 变暗程度, 0~1。</summary>
    public double BackgroundDim { get; set; } = 0.6;

    /// <summary>判定线编辑区显示音频波形。</summary>
    public bool LineEditorWaveform { get; set; }

    /// <summary>判定线编辑区波形中轴的横向位置 (note 的 X 单位, 与编辑区的缩放、平移一起移动)。</summary>
    public double LineEditorWaveformX { get; set; }

    /// <summary>判定线编辑区波形满幅时中轴到边缘的距离 (note 的 X 单位)。</summary>
    public double LineEditorWaveformHalfWidth { get; set; } = 4;

    /// <summary>
    /// 时间线上各判定线 note 行的高度 (像素), 按判定线 Id; 没有记录的线用默认高度。null 表示都是默认 (不写出)。
    /// 可选字段: 旧文件没有它, 旧版程序读到也会忽略。
    /// </summary>
    public Dictionary<string, double>? NoteRowHeights { get; set; }

    /// <summary>时间线的尺子道 (时间尺下面列出连音尺等派生尺子的那一条) 展开。默认展开; 可选字段, 旧文件没有它时展开。</summary>
    public bool RulerLaneExpanded { get; set; } = true;

    /// <summary>
    /// 用户在尺子道里指定的显示尺 (尺子 Id, 可以有多把, "B0" 是母尺; 见 <see cref="Timing.DisplayRulerMap"/>)。
    /// null 或空表示都用默认的显示尺。只是视图状态 (不进撤销栈); 可选字段, 旧文件没有它。
    /// </summary>
    public List<string>? DisplayRulers { get; set; }
}

public sealed class Project
{
    public Chart Chart { get; init; } = new();
    public ProjectMetadata Metadata { get; init; } = new();
    public ProjectAsset? Audio { get; set; }
    public ProjectAsset? Illustration { get; set; }
}
