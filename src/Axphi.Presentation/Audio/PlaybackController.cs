using Axphi.Core.Model;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Timeline;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.Audio;

/// <summary>
/// 播放: 有输出设备时以设备的播放位置为时钟 (画面跟着声音走, 没有导入音频也一样, 这样打击音才对得上),
/// 没有输出设备时用系统时钟。
/// 视图在播放期间每帧调用 <see cref="Tick"/>, 由它推进游标。
/// 播放中游标被别处移动 (拖动时间尺、跳转) 或偏移、速度改变时, 从新位置继续播放。
/// </summary>
public sealed partial class PlaybackController : ObservableObject
{
    public static IReadOnlyList<double> SpeedPresets { get; } = [0.25, 0.5, 0.75, 1];

    private readonly DocumentSession _session;
    private readonly AudioTrack _audio;
    private readonly IAudioEngine _engine;
    private readonly TimeProvider _time;

    private bool _usingAudio;
    private double _startChartMs;
    private long _startTimestamp;
    private double _offset;
    private double _speed = 1;
    private bool _movingPlayhead;
    private bool _hitsoundsDirty = true;
    private double _hitsoundOffset = double.NaN;

    public PlaybackController(DocumentSession session, Playhead playhead, AudioTrack audio, IAudioEngine engine, TimeProvider? time = null)
    {
        _session = session;
        Playhead = playhead;
        _audio = audio;
        _engine = engine;
        _time = time ?? TimeProvider.System;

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
        session.DocumentReplaced += (_, _) =>
        {
            Stop();
            OnPropertyChanged(nameof(Speed));
            OnPropertyChanged(nameof(SpeedHeader));
            OnPropertyChanged(nameof(PreservePitch));
            OnPropertyChanged(nameof(HitsoundsEnabled));
            OnPropertyChanged(nameof(LoopWorkArea));
            _engine.HitsoundVolume = (float)_session.Metadata.HitsoundVolume;
        };
        _engine.HitsoundVolume = (float)_session.Metadata.HitsoundVolume;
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
        IsPlaying = true;
        if (start != Playhead.Ms) MovePlayhead(start);
        StartAt(start);
    }

    /// <summary>暂停, 游标停在当前播放到的位置。</summary>
    public void Pause()
    {
        if (!IsPlaying) return;
        double pos = CurrentMs();
        Stop();
        MovePlayhead(Math.Min(pos, DurationMs));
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
            Stop();
            MovePlayhead(end);
            return;
        }
        MovePlayhead(pos);
    }

    /// <summary>当前播放到的谱面时间 (毫秒)。</summary>
    public double CurrentMs()
    {
        if (!IsPlaying) return Playhead.Ms;
        if (_usingAudio) return _engine.PositionMs + _offset;
        double elapsedMs = (_time.GetTimestamp() - _startTimestamp) * 1000.0 / _time.TimestampFrequency;
        return _startChartMs + elapsedMs * _speed;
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
        _engine.SetHitsounds(HitsoundsEnabled ? BuildHitsounds(_session.Chart, _offset) : []);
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

    private void Stop()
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
