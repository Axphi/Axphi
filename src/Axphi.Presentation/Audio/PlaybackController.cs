using Axphi.Core.Audio;
using Axphi.Core.Model;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Services;
using Axphi.Presentation.Timeline;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.Audio;

/// <summary>
/// 播放: 有输出设备时以设备的播放位置为时钟 (画面跟着声音走, 没有导入音频也一样, 这样打击音才对得上),
/// 没有输出设备时用系统时钟。
/// 视图在播放期间每帧调用 <see cref="Tick"/>, 由它推进游标。
/// 播放中游标被别处移动 (拖动时间尺、跳转) 或偏移、速度改变时, 从新位置继续播放。
/// <para>暂停: 游标停在播放到的地方; 停止 (像 AE 那样): 游标回到开始播放的位置。
/// 用户开始拖动修改谱面时 (<see cref="DocumentSession.InteractiveEditStarted"/>) 自动暂停。</para>
/// <para>打击音与节拍器都走引擎的打击音表 (精确到采样)。</para>
/// </summary>
public sealed partial class PlaybackController : ObservableObject
{
    public static IReadOnlyList<double> SpeedPresets { get; } = [0.1, 0.25, 0.5, 0.75, 1, 1.5, 2];

    private readonly DocumentSession _session;
    private readonly AudioTrack _audio;
    private readonly IAudioEngine _engine;
    private readonly TimeProvider _time;
    private readonly UserPreferences? _preferences;

    private bool _usingAudio;
    private double _startChartMs;
    private long _startTimestamp;
    private double _offset;
    private double _speed = 1;
    private bool _movingPlayhead;
    private bool _hitsoundsDirty = true;
    private double _hitsoundOffset = double.NaN;
    private double _playOriginMs;

    public PlaybackController(DocumentSession session, Playhead playhead, AudioTrack audio, IAudioEngine engine, TimeProvider? time = null,
        UserPreferences? preferences = null)
    {
        _session = session;
        Playhead = playhead;
        _audio = audio;
        _engine = engine;
        _time = time ?? TimeProvider.System;
        _preferences = preferences;

        playhead.PropertyChanged += (_, _) =>
        {
            if (IsPlaying && !_movingPlayhead) StartAt(Playhead.Ms);
        };
        session.ModelChanged += (_, _) =>
        {
            _hitsoundsDirty = true;
            if (IsPlaying) PushHitsounds();
        };
        session.ChartChanged += (_, _) =>
        {
            if (IsPlaying && _session.Metadata.AudioOffsetMs != _offset) Restart();
        };
        // 用户开始拖动修改 (关键帧、数值、预览里的判定线等) 时暂停, 免得改动落到不断走动的游标处
        session.InteractiveEditStarted += (_, _) => Pause();
        session.DocumentReplaced += (_, _) =>
        {
            Halt();
            OnPropertyChanged(nameof(Speed));
            OnPropertyChanged(nameof(SpeedHeader));
            OnPropertyChanged(nameof(PreservePitch));
            OnPropertyChanged(nameof(HitsoundsEnabled));
            OnPropertyChanged(nameof(MetronomeEnabled));
            OnPropertyChanged(nameof(LoopWorkArea));
            OnPropertyChanged(nameof(MetronomeVolume));
            _engine.HitsoundVolume = (float)_session.Metadata.HitsoundVolume;
            _engine.MetronomeVolume = (float)_session.Metadata.MetronomeVolume;
        };
        _engine.HitsoundVolume = (float)_session.Metadata.HitsoundVolume;
        _engine.MetronomeVolume = (float)_session.Metadata.MetronomeVolume;
        audio.PropertyChanged += (_, e) =>
        {
            // 音频在播放途中加载完成或被移除: 换时钟
            if (e.PropertyName == nameof(AudioTrack.Clip) && IsPlaying) Restart();
        };
    }

    public Playhead Playhead { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayPauseHeader))]
    private bool _isPlaying;

    public string PlayPauseHeader => IsPlaying ? "暂停" : "播放";

    /// <summary>播放速度 (工程设置)。</summary>
    public double Speed => Math.Clamp(_session.Metadata.PlaybackSpeed, 0.1, 4);

    public string SpeedHeader => $"播放速度 ({Speed:0.##}x)";

    /// <summary>变速时保持音高 (工程设置)。</summary>
    public bool PreservePitch
    {
        get => _session.Metadata.PreservePitch;
        set
        {
            if (value == PreservePitch) return;
            _session.Metadata.PreservePitch = value;
            OnPropertyChanged();
            if (IsPlaying) Restart();
        }
    }

    /// <summary>播放时是否有打击音 (工程设置)。</summary>
    public bool HitsoundsEnabled
    {
        get => _session.Metadata.HitsoundsEnabled;
        set
        {
            if (value == HitsoundsEnabled) return;
            _session.Metadata.HitsoundsEnabled = value;
            _hitsoundsDirty = true;
            OnPropertyChanged();
            if (IsPlaying) PushHitsounds();
        }
    }

    [RelayCommand]
    private void ToggleHitsounds() => HitsoundsEnabled = !HitsoundsEnabled;

    /// <summary>播放时是否有节拍器 (工程设置)。</summary>
    public bool MetronomeEnabled
    {
        get => _session.Metadata.MetronomeEnabled;
        set
        {
            if (value == MetronomeEnabled) return;
            _session.Metadata.MetronomeEnabled = value;
            _hitsoundsDirty = true;
            OnPropertyChanged();
            if (IsPlaying) PushHitsounds();
        }
    }

    [RelayCommand]
    private void ToggleMetronome() => MetronomeEnabled = !MetronomeEnabled;

    /// <summary>节拍器音量 (工程设置, 0 ~ 2, 1 即 100%), 立即生效。</summary>
    public double MetronomeVolume
    {
        get => _session.Metadata.MetronomeVolume;
        set
        {
            value = double.IsFinite(value) ? Math.Clamp(value, 0, 2) : 1;
            if (value == MetronomeVolume) return;
            _session.Metadata.MetronomeVolume = value;
            _engine.MetronomeVolume = (float)value;
            OnPropertyChanged();
        }
    }

    /// <summary>在工作区内循环播放 (工程设置): 播过工作区终点 (或合成结尾) 时跳回工作区起点。</summary>
    public bool LoopWorkArea
    {
        get => _session.Metadata.LoopWorkArea;
        set
        {
            if (value == LoopWorkArea) return;
            _session.Metadata.LoopWorkArea = value;
            OnPropertyChanged();
        }
    }

    [RelayCommand]
    private void ToggleLoopWorkArea() => LoopWorkArea = !LoopWorkArea;

    private double DurationMs => _session.Chart.Rulers.ToMs(_session.Chart.Duration);

    [RelayCommand]
    private void TogglePlay()
    {
        if (IsPlaying) Pause();
        else Play();
    }

    [RelayCommand]
    private void SetSpeed(double speed)
    {
        if (!double.IsFinite(speed) || speed <= 0) return;
        double pos = IsPlaying ? CurrentMs() : 0;
        _session.Metadata.PlaybackSpeed = Math.Clamp(speed, 0.1, 4);
        OnPropertyChanged(nameof(Speed));
        OnPropertyChanged(nameof(SpeedHeader));
        if (IsPlaying) StartAt(pos);
    }

    [RelayCommand]
    private void TogglePreservePitch() => PreservePitch = !PreservePitch;

    /// <summary>
    /// 从游标处开始播放; 游标在结尾 (或之后) 时从头开始。
    /// 循环工作区时, 游标在工作区终点 (或之后) 则从工作区起点开始。
    /// </summary>
    public void Play()
    {
        if (IsPlaying) return;
        double start = Playhead.Ms;
        var (ws, we) = WorkArea.Resolve(_session.Project);
        if (LoopWorkArea && we > ws && start >= we - 1) start = ws;
        else if (start >= DurationMs - 1) start = 0;
        _playOriginMs = start;
        IsPlaying = true;
        if (start != Playhead.Ms) MovePlayhead(start);
        StartAt(start);
    }

    /// <summary>暂停, 游标停在当前播放到的位置。</summary>
    public void Pause()
    {
        if (!IsPlaying) return;
        double pos = CurrentMs();
        Halt();
        pos = Math.Min(pos, DurationMs);
        MovePlayhead(QuantizeOnPause?.Invoke(pos) ?? pos);
    }

    /// <summary>暂停时游标落到哪里 (时间线据此落到拍尺的最小单位上; 播放时游标连续走)。</summary>
    public Func<double, double>? QuantizeOnPause { get; set; }

    /// <summary>停止: 暂停, 游标回到这次开始播放的位置 (没在播放时什么也不做)。</summary>
    [RelayCommand]
    public void Stop()
    {
        if (!IsPlaying) return;
        Halt();
        MovePlayhead(_playOriginMs);
    }

    /// <summary>
    /// 每帧调用: 把游标推进到当前播放位置; 播到结尾时停止。
    /// 循环工作区时, 从工作区内越过终点、或播到合成结尾, 都跳回工作区起点继续播放。
    /// </summary>
    public void Tick()
    {
        if (!IsPlaying) return;
        double prev = Playhead.Ms;
        double pos = CurrentMs();
        double end = DurationMs;
        if (LoopWorkArea)
        {
            var (ws, we) = WorkArea.Resolve(_session.Project);
            if (we > ws && ((prev < we && pos >= we) || pos >= end))
            {
                MovePlayhead(ws);
                StartAt(ws);
                return;
            }
        }
        if (pos >= end)
        {
            Halt();
            MovePlayhead(end);
            return;
        }
        MovePlayhead(pos);
    }

    /// <summary>当前播放到的谱面时间 (毫秒)。</summary>
    public double CurrentMs()
    {
        if (!IsPlaying) return Playhead.Ms;
        if (_usingAudio)
        {
            // 设备延迟是实际毫秒，换到谱面时钟要乘播放倍率。刚开始播放时先等声音到达。
            double delay = (_preferences?.LatencyFor(Output?.Id) ?? 0) * _speed;
            return Math.Max(_startChartMs, _engine.PositionMs + _offset - delay);
        }
        double elapsedMs = (_time.GetTimestamp() - _startTimestamp) * 1000.0 / _time.TimestampFrequency;
        return _startChartMs + elapsedMs * _speed;
    }

    public AudioOutput? Output => _engine.Output;

    // 校准期间暂借同一个输出设备，结束后下一次播放重新装入工程的打击音表。
    internal bool StartCalibration(int beats, int periodMs)
    {
        if (!_engine.IsAvailable) return false;
        Pause();
        _hitsoundsDirty = true;
        _engine.Speed = 1;
        _engine.Volume = 0;
        _engine.MetronomeVolume = 0.8f;
        var clicks = Enumerable.Range(1, beats).Select(i => new HitsoundEvent(i * periodMs, HitsoundKind.Metronome));
        _engine.SetHitsounds(clicks.ToArray());
        _engine.Play(0);
        return true;
    }

    internal double? CalibrationMs => _engine.IsAvailable && _engine.IsPlaying ? _engine.PositionMs : null;

    internal void EndCalibration()
    {
        _engine.Pause();
        _engine.Volume = (float)_audio.Volume;
        _engine.MetronomeVolume = (float)MetronomeVolume;
        _engine.Speed = Speed;
    }

    private void Restart() => StartAt(CurrentMs());

    private void StartAt(double chartMs)
    {
        _startChartMs = chartMs;
        _startTimestamp = _time.GetTimestamp();
        _offset = _session.Metadata.AudioOffsetMs;
        _speed = Speed;
        _usingAudio = _engine.IsAvailable;
        if (_usingAudio)
        {
            PushHitsounds();
            _engine.Speed = _speed;
            _engine.PreservePitch = PreservePitch;
            _engine.Play(chartMs - _offset);
        }
        else if (_engine.IsPlaying)
        {
            _engine.Pause();
        }
    }

    /// <summary>把打击音表 (音频时间) 交给引擎。谱面或偏移变了才重建。</summary>
    private void PushHitsounds()
    {
        if (!_engine.IsAvailable) return;
        if (!_hitsoundsDirty && _hitsoundOffset == _offset) return;
        _hitsoundsDirty = false;
        _hitsoundOffset = _offset;
        var chart = _session.Chart;
        var events = HitsoundsEnabled ? BuildHitsounds(chart, _offset) : [];
        if (MetronomeEnabled)
        {
            events.AddRange(BuildMetronome(chart, _offset));
            events.Sort((a, b) => a.ClipMs.CompareTo(b.ClipMs));
        }
        _engine.SetHitsounds(events);
    }

    /// <summary>
    /// 节拍器: 从第 0 拍到谱面结尾, 按拍号每拍 (分母音符) 一声、小节第一拍重音 (音频时间, 升序)。
    /// 被截短的小节 (下一个拍号点落在小节中间) 只响到下一个拍号点为止, 拍号点上是新小节的重音。
    /// 跟随 BPM 变化; 冻结 (BPM 为 0) 期间拍子不走, 正好落在冻结点上的拍取冻结起点; 同一时刻只响一声。
    /// </summary>
    public static List<HitsoundEvent> BuildMetronome(Chart chart, double offsetMs)
    {
        const int MaxClicks = 100_000;
        var tempo = chart.Tempo;
        double endMs = chart.Rulers.ToMs(chart.Duration);
        var list = new List<HitsoundEvent>();
        if (!(endMs >= 0)) return list;
        double lastBeat = tempo.MsToBeat(endMs) + 1e-9;
        double prevMs = double.NegativeInfinity;
        foreach (var bar in chart.Meters.Bars(0, lastBeat))
        {
            var sig = bar.Signature;
            for (int j = 0; j < sig.Numerator; j++)
            {
                double beat = bar.Start + j * sig.PulseBeats;
                if (beat >= bar.End - Core.Timing.MeterMap.Epsilon) break;
                if (beat > lastBeat || list.Count >= MaxClicks) return list;
                double ms = tempo.BeatToMs(beat);
                if (!double.IsFinite(ms) || ms > endMs + 1e-6) return list;
                if (ms - prevMs < 1e-6) continue;
                prevMs = ms;
                list.Add(new HitsoundEvent(ms - offsetMs, j == 0 ? HitsoundKind.MetronomeAccent : HitsoundKind.Metronome));
            }
        }
        return list;
    }

    /// <summary>所有真 note 的打击音 (按打击时刻的种类; Hold 用 Tap 的音效), 按音频时间排序。</summary>
    public static List<HitsoundEvent> BuildHitsounds(Chart chart, double offsetMs)
    {
        var time = chart.Rulers;
        var list = new List<HitsoundEvent>();
        foreach (var line in chart.Lines)
        {
            foreach (var note in line.Notes)
            {
                double hit = time.ToMs(note.HitTime);
                if (!double.IsFinite(hit)) continue; // 在无限冻结之后, 永远到不了
                if (note.Properties.IsFake.Evaluate(hit, time)) continue;
                var kind = note.Properties.Kind.Evaluate(hit, time) switch
                {
                    NoteKind.Drag => HitsoundKind.Drag,
                    NoteKind.Flick => HitsoundKind.Flick,
                    _ => HitsoundKind.Tap,
                };
                list.Add(new HitsoundEvent(hit - offsetMs, kind));
            }
        }
        list.Sort((a, b) => a.ClipMs.CompareTo(b.ClipMs));
        return list;
    }

    private void Halt()
    {
        if (_engine.IsPlaying) _engine.Pause();
        _usingAudio = false;
        IsPlaying = false;
    }

    private void MovePlayhead(double ms)
    {
        _movingPlayhead = true;
        try
        {
            Playhead.Ms = ms;
        }
        finally
        {
            _movingPlayhead = false;
        }
    }
}
