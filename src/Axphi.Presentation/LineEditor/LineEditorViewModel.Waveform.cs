using Axphi.Core.Model;
using Axphi.Presentation.Audio;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.LineEditor;

/// <summary>编辑区波形上的手柄 (悬停 / 拖动)。</summary>
public enum WaveformHandle
{
    None,
    /// <summary>中轴: 左右拖动移动波形。</summary>
    Axis,
    /// <summary>满幅边缘: 左右拖动调节宽度。</summary>
    Edge,
}

/// <summary>
/// 编辑区里要画的波形行: 第 i 行占屏幕 y ∈ [BottomY − (i+1)·RowPx, BottomY − i·RowPx),
/// 对应音频时间 [StartMs + i·MsPerRow, StartMs + (i+1)·MsPerRow) (直接交给 <see cref="WaveformPeaks.Sample"/>)。
/// </summary>
public readonly record struct WaveformRows(double BottomY, double RowPx, int Rows, double StartMs, double MsPerRow);

/// <summary>
/// 编辑区的音频波形: 沿时间轴竖着画, 以中轴左右对称的振幅包络 (与时间线音频轨用同一份峰值, 同样按音频偏移对齐)。
/// <para>位置 (中轴的 X) 与宽度 (满幅时中轴到边缘的距离) 用 note 的 X 单位保存在工程里, 随编辑区的缩放、平移一起变,
/// 叠加 / 并排、改变面板大小后与 note 的相对位置不变。</para>
/// <para>没有按钮: 悬停在中轴附近显示移动光标和淡淡的中轴线, 左右拖动移动; 满幅边缘平时画成淡淡的虚线,
/// 悬停在它附近显示左右箭头 (和提示), 左右拖动调节宽度。
/// 手柄很窄, 而且 note 优先; 在手柄上单击、上下拖动仍是放置 / 框选 (只有横向拖动才交给波形), 不影响正常编辑。</para>
/// </summary>
public sealed partial class LineEditorViewModel
{
    /// <summary>手柄的半宽 (像素)。</summary>
    public const double WaveformGrabPx = 4;

    public const double DefaultWaveformHalfWidth = 4;
    public const double MinWaveformHalfWidth = 0.25;
    public const double MaxWaveformHalfWidth = 16;

    /// <summary>中轴最远可以放到 ±8 之外多少单位 (留出放在两侧的余地)。</summary>
    public const double WaveformXMargin = 4;

    /// <summary>每行波形的高度 (像素): 每个像素一行峰值, 缩放到哪一级都只合并一两个格子。</summary>
    public const double WaveformRowPx = 1;

    /// <summary>一次最多画多少行 (超高的视口也不会失控)。</summary>
    private const int MaxWaveformRows = 8192;

    private ProjectMetadata Meta => Session.Metadata;

    /// <summary>显示波形 (工程里的编辑器状态, 不进撤销栈)。</summary>
    public bool WaveformVisible
    {
        get => Meta.LineEditorWaveform;
        set
        {
            if (Meta.LineEditorWaveform == value) return;
            Meta.LineEditorWaveform = value;
            if (!value) SetWaveformHover(WaveformHandle.None);
            OnPropertyChanged();
            Invalidate();
        }
    }

    [RelayCommand]
    private void ToggleWaveform() => WaveformVisible = !WaveformVisible;

    /// <summary>中轴的横向位置 (note 的 X 单位)。</summary>
    public double WaveformX
    {
        get => Meta.LineEditorWaveformX;
        set
        {
            value = Math.Clamp(Math.Round(value, 4), -HalfRange - WaveformXMargin, HalfRange + WaveformXMargin);
            if (!double.IsFinite(value) || value == Meta.LineEditorWaveformX) return;
            Meta.LineEditorWaveformX = value;
            OnPropertyChanged();
            Invalidate();
        }
    }

    /// <summary>满幅时中轴到边缘的距离 (note 的 X 单位)。</summary>
    public double WaveformHalfWidth
    {
        get => Meta.LineEditorWaveformHalfWidth;
        set
        {
            value = Math.Clamp(Math.Round(value, 4), MinWaveformHalfWidth, MaxWaveformHalfWidth);
            if (!double.IsFinite(value) || value == Meta.LineEditorWaveformHalfWidth) return;
            Meta.LineEditorWaveformHalfWidth = value;
            OnPropertyChanged();
            Invalidate();
        }
    }

    /// <summary>波形数据 (时间线音频轨的峰值); 没有音频或还在解码时为 null。</summary>
    public WaveformPeaks? WaveformPeaks => Timeline.Audio.Peaks;

    /// <summary>现在是否画波形 (打开了、有音频、有正在编辑的线)。</summary>
    public bool IsWaveformShown => WaveformVisible && WaveformPeaks is not null && ActiveLine is not null;

    /// <summary>中轴在屏幕上的 x。</summary>
    public double WaveformAxisScreenX => XToScreen(WaveformX);

    /// <summary>满幅时中轴到边缘的像素数。</summary>
    public double WaveformHalfWidthPx => WaveformHalfWidth * PxPerUnit;

    /// <summary>一行的振幅 (0~1): 正负峰值取大的, 左右对称画。</summary>
    public static double Amplitude(float min, float max) => Math.Clamp(Math.Max(max, -min), 0, 1);

    /// <summary>
    /// 音频在屏幕上占的 y 范围 (下 = 音频开头, 上 = 结尾; 谱面时间 = 音频时间 + 偏移), 与视口相交; 不显示或不在视口内时为 null。
    /// </summary>
    public (double Top, double Bottom)? WaveformSpan()
    {
        if (!IsWaveformShown) return null;
        var peaks = WaveformPeaks!;
        double offset = Timeline.Audio.OffsetMs;
        double bottom = Math.Min(ViewportHeight, MsToY(offset)), top = Math.Max(0, MsToY(offset + peaks.DurationMs));
        return bottom > top ? (top, bottom) : null;
    }

    /// <summary>
    /// 要画的波形行。行按音频时间对齐到 <see cref="WaveformRowPx"/> 对应的时长 (滚动时同一段音频总落在同一组格子里, 波形不闪)。
    /// </summary>
    public WaveformRows? WaveformSampling()
    {
        if (WaveformSpan() is not var (top, bottom)) return null;
        double offset = Timeline.Audio.OffsetMs, duration = WaveformPeaks!.DurationMs;
        double msPerRow = WaveformRowPx / PxPerMs;
        // 下边缘 (较早) 与上边缘 (较晚) 的音频时间, 向外取整到整行
        double k0 = Math.Max(0, Math.Floor((YToMs(bottom) - offset) / msPerRow));
        double k1 = Math.Min(Math.Ceiling(duration / msPerRow), Math.Ceiling((YToMs(top) - offset) / msPerRow));
        int rows = (int)Math.Min(MaxWaveformRows, k1 - k0);
        if (rows <= 0) return null;
        double startMs = k0 * msPerRow;
        return new WaveformRows(MsToY(startMs + offset), WaveformRowPx, rows, startMs, msPerRow);
    }

    /// <summary>
    /// 波形手柄的命中测试 (不管 note; 调用方先测 note): 中轴两侧 <see cref="WaveformGrabPx"/> 像素内是中轴,
    /// 满幅边缘两侧同样宽度内是边缘; 只在有音频的那段时间 (屏幕上画了波形的地方) 有效。
    /// </summary>
    public WaveformHandle WaveformHitTest(double x, double y)
    {
        if (WaveformSpan() is not var (top, bottom) || y < top || y > bottom) return WaveformHandle.None;
        double d = Math.Abs(x - WaveformAxisScreenX);
        if (d <= WaveformGrabPx) return WaveformHandle.Axis;
        if (Math.Abs(d - WaveformHalfWidthPx) <= WaveformGrabPx) return WaveformHandle.Edge;
        return WaveformHandle.None;
    }

    /// <summary>悬停的手柄 (画中轴线 / 边缘线, 换光标); 拖动波形时是正在拖的手柄。</summary>
    public WaveformHandle ActiveWaveformHandle => _drag switch
    {
        DragKind.WaveformMove => WaveformHandle.Axis,
        DragKind.WaveformResize => WaveformHandle.Edge,
        _ => _waveformHover,
    };

    private WaveformHandle _waveformHover;

    private void SetWaveformHover(WaveformHandle handle)
    {
        if (_waveformHover == handle) return;
        _waveformHover = handle;
        OnPropertyChanged(nameof(ActiveWaveformHandle));
        OnPropertyChanged(nameof(PlacementHint));
    }

    // 拖动波形: 按下时的手柄、按下时的位置与宽度、拖的是哪一侧的边缘
    private WaveformHandle _waveformPress;
    private double _waveformStartX, _waveformStartHalfWidth, _waveformEdgeSign;

    /// <summary>空白处按下时记下是否在手柄上 (横向拖动才交给波形)。</summary>
    private void PrepareWaveformPress(double x, double y)
    {
        _waveformPress = WaveformHitTest(x, y);
        _waveformStartX = WaveformX;
        _waveformStartHalfWidth = WaveformHalfWidth;
        _waveformEdgeSign = x >= WaveformAxisScreenX ? 1 : -1;
    }

    /// <summary>从手柄上横向拖出: 开始移动 / 调节宽度。返回是否开始了。</summary>
    private bool TryStartWaveformDrag(double x, double y)
    {
        if (_waveformPress == WaveformHandle.None || Math.Abs(x - _pressX) <= Math.Abs(y - _pressY)) return false;
        _drag = _waveformPress == WaveformHandle.Axis ? DragKind.WaveformMove : DragKind.WaveformResize;
        Ghost = null;
        GhostLabel = null;
        OnPropertyChanged(nameof(ActiveWaveformHandle));
        return true;
    }

    /// <summary>拖动中: 内容跟着指针走 (1 像素对 1 像素)。</summary>
    private void DragWaveform(double x)
    {
        double du = (x - _pressX) / PxPerUnit;
        if (_drag == DragKind.WaveformMove) WaveformX = _waveformStartX + du;
        else WaveformHalfWidth = _waveformStartHalfWidth + _waveformEdgeSign * du;
    }

    /// <summary>取消拖动波形 (Esc、丢失捕获): 回到按下时的位置与宽度。</summary>
    private void RestoreWaveformDrag()
    {
        WaveformX = _waveformStartX;
        WaveformHalfWidth = _waveformStartHalfWidth;
    }

    /// <summary>换工程后刷新波形设置。</summary>
    private void OnWaveformSettingsReplaced()
    {
        SetWaveformHover(WaveformHandle.None);
        OnPropertyChanged(nameof(WaveformVisible));
        OnPropertyChanged(nameof(WaveformX));
        OnPropertyChanged(nameof(WaveformHalfWidth));
        Invalidate();
    }

    /// <summary>音频解码完成或移除。</summary>
    private void OnWaveformDataChanged()
    {
        if (WaveformPeaks is null) SetWaveformHover(WaveformHandle.None);
        if (WaveformVisible) Invalidate();
    }
}
