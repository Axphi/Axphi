using Axphi.Core.Audio;
using NAudio.Wave;
using SoundTouch;

namespace Axphi.Audio;

/// <summary>
/// 一直在给输出设备供数据的采样源 (暂停时输出静音), 这样跳转只是换一下读取位置, 不用重启设备。
/// <para>跳转请求由 UI 线程提交, 音频线程在下一次 <see cref="Read"/> 开头生效, 并记下生效时已写出的帧数;
/// 设备播到这一帧时, 新位置的声音才真正发出来, 据此算出准确的播放位置 (<see cref="PositionAt"/>)。</para>
/// <para>打击音按音频时间排好, 输出经过它们时在对应的采样处混入。</para>
/// </summary>
internal sealed class PlaybackSource : ISampleProvider
{
    private const int Channels = 2;
    private const int StretchChunkFrames = 2048;
    private const int MaxVoices = 64;

    private readonly object _sync = new();
    private readonly int _rate;
    private readonly float[]?[] _hitsoundSamples;

    // UI 线程提交、音频线程取走 (受 _sync 保护)
    private AudioClip? _pendingClip;
    private bool _clipChanged;
    private bool _pending;
    private bool _pendingPlay;
    private double _pendingMs;
    private double _pendingSpeed = 1;
    private bool _pendingPreservePitch = true;
    private HitsoundEvent[]? _pendingHitsounds;

    // 只在音频线程使用
    private AudioClip? _clip;
    private bool _playing;
    private long _readFrame;           // 不变速时: 下一个要读的音频帧; 变速时: 下一个要送进 SoundTouch 的帧
    private double _outClipFrame;      // 下一个输出帧对应的音频帧 (变速时按速度推算, 与报告的播放位置一致)
    private double _speed = 1;
    private SoundTouchProcessor? _stretch;
    private readonly float[] _stretchInput = new float[StretchChunkFrames * Channels];
    private HitsoundEvent[] _hitsounds = [];
    private int _nextHitsound;
    private readonly List<Voice> _voices = [];

    // 播放位置记录 (受 _sync 保护)
    private long _framesWritten;
    private long _seekMark;
    private bool _seekApplied = true;
    private double _seekClipMs;
    private double _activeSpeed = 1;

    private volatile float _volume = 1;
    private volatile float _hitsoundVolume = 0.8f;
    private volatile float _metronomeVolume = 1f;

    public PlaybackSource(int sampleRate, float[]?[] hitsoundSamples)
    {
        _rate = sampleRate;
        _hitsoundSamples = hitsoundSamples;
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, Channels);
    }

    public WaveFormat WaveFormat { get; }

    public float Volume
    {
        get => _volume;
        set => _volume = Math.Clamp(value, 0, 1);
    }

    public float HitsoundVolume
    {
        get => _hitsoundVolume;
        set => _hitsoundVolume = Math.Clamp(value, 0, 1);
    }

    public float MetronomeVolume
    {
        get => _metronomeVolume;
        set => _metronomeVolume = Math.Clamp(value, 0, 2);
    }

    public void SetClip(AudioClip? clip)
    {
        if (clip is not null && (clip.Channels != Channels || clip.SampleRate != _rate))
            throw new ArgumentException($"音频必须是 {_rate} Hz 立体声 (用引擎的 Decode 解码)。", nameof(clip));
        lock (_sync)
        {
            _pendingClip = clip;
            _clipChanged = true;
            _pending = true;
            _pendingPlay = false;
            _seekApplied = true;
        }
    }

    public void SetHitsounds(IReadOnlyList<HitsoundEvent> events)
    {
        var copy = events.ToArray();
        lock (_sync)
        {
            _pendingHitsounds = copy;
            _pending = true;
            _pendingPlay = _pendingPlay || _playing;
        }
    }

    public void Play(double clipMs, double speed, bool preservePitch)
    {
        lock (_sync)
        {
            _pending = true;
            _pendingPlay = true;
            _pendingMs = clipMs;
            _pendingSpeed = speed;
            _pendingPreservePitch = preservePitch;
            _seekApplied = false;
            _seekClipMs = clipMs;
            _activeSpeed = speed;
        }
    }

    public void Pause()
    {
        lock (_sync)
        {
            _pending = true;
            _pendingPlay = false;
            _seekApplied = true;
        }
    }

    /// <summary>设备换了 (重新开始计数): 已写出帧数归零。</summary>
    public void ResetCounters()
    {
        lock (_sync)
        {
            _framesWritten = 0;
            _seekMark = 0;
        }
    }

    /// <summary>
    /// 设备已经播出 <paramref name="playedMs"/> 毫秒 (从设备启动算起) 时, 正在发声的音频时间。
    /// 跳转还没被音频线程取走、或新位置的声音还没播到时, 停在跳转的目标位置。
    /// </summary>
    public double PositionAt(double playedMs)
    {
        lock (_sync)
        {
            if (!_seekApplied) return _seekClipMs;
            double markMs = _seekMark * 1000.0 / _rate;
            return _seekClipMs + Math.Max(0, playedMs - markMs) * _activeSpeed;
        }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        count -= count % Channels;
        int frames = count / Channels;
        lock (_sync)
        {
            if (_pending) ApplyPending();
        }

        var output = buffer.AsSpan(offset, count);
        if (!_playing)
        {
            output.Clear();
        }
        else
        {
            if (_stretch is null) CopyFrom(_clip, _readFrame, output, frames, ref _readFrame);
            else ReadStretched(output, frames);

            float v = _volume;
            if (v != 1)
                for (int i = 0; i < output.Length; i++) output[i] *= v;

            StartHitsounds(frames);
            _outClipFrame += frames * _speed;
        }
        MixVoices(output, frames);

        lock (_sync)
        {
            _framesWritten += frames;
        }
        return count;
    }

    private void ApplyPending()
    {
        _pending = false;
        if (_clipChanged)
        {
            _clip = _pendingClip;
            _pendingClip = null;
            _clipChanged = false;
        }
        bool reposition = _pendingHitsounds is not null;
        if (_pendingHitsounds is { } h)
        {
            _hitsounds = h;
            _pendingHitsounds = null;
        }

        bool wasPlaying = _playing;
        _playing = _pendingPlay;
        if (!_playing)
        {
            _voices.Clear();
            return;
        }
        if (_seekApplied && wasPlaying)
        {
            // 只换了打击音表, 位置不变
            if (reposition) _nextHitsound = FirstHitsoundAtOrAfter(_outClipFrame);
            return;
        }

        _readFrame = (long)Math.Round(_pendingMs * _rate / 1000);
        _outClipFrame = _readFrame;
        _speed = _pendingSpeed;
        _nextHitsound = FirstHitsoundAtOrAfter(_outClipFrame);
        _voices.Clear();
        if (Math.Abs(_speed - 1) < 1e-9)
        {
            _stretch = null;
        }
        else
        {
            _stretch ??= new SoundTouchProcessor { SampleRate = _rate, Channels = Channels };
            _stretch.Clear();
            if (_pendingPreservePitch)
            {
                _stretch.Rate = 1;
                _stretch.Tempo = _speed;
            }
            else
            {
                _stretch.Tempo = 1;
                _stretch.Rate = _speed;
            }
        }
        _seekMark = _framesWritten;
        _seekApplied = true;
    }

    private int FirstHitsoundAtOrAfter(double clipFrame)
    {
        double ms = clipFrame * 1000 / _rate;
        int lo = 0, hi = _hitsounds.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (_hitsounds[mid].ClipMs < ms) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    /// <summary>把这一块输出 (<paramref name="frames"/> 帧) 期间到点的打击音加入发声列表。</summary>
    private void StartHitsounds(int frames)
    {
        double endMs = (_outClipFrame + frames * _speed) * 1000 / _rate;
        while (_nextHitsound < _hitsounds.Length && _hitsounds[_nextHitsound].ClipMs < endMs)
        {
            var e = _hitsounds[_nextHitsound++];
            if (_hitsoundSamples[(int)e.Kind] is not { } samples || _voices.Count >= MaxVoices) continue;
            double atFrame = e.ClipMs * _rate / 1000;
            int delay = (int)Math.Clamp((atFrame - _outClipFrame) / _speed, 0, frames - 1);
            bool metronome = e.Kind is HitsoundKind.Metronome or HitsoundKind.MetronomeAccent;
            _voices.Add(new Voice(samples, -delay * Channels, metronome));
        }
    }

    private void MixVoices(Span<float> output, int frames)
    {
        if (_voices.Count == 0) return;
        float hit = _hitsoundVolume, metronome = _metronomeVolume;
        for (int k = _voices.Count - 1; k >= 0; k--)
        {
            var voice = _voices[k];
            float v = voice.Metronome ? metronome : hit;
            var s = voice.Samples;
            int pos = voice.Position;
            for (int i = 0; i < frames * Channels; i++, pos++)
            {
                if (pos < 0) continue;
                if (pos >= s.Length) break;
                output[i] += s[pos] * v;
            }
            if (pos >= s.Length) _voices.RemoveAt(k);
            else voice.Position = pos;
        }
    }

    /// <summary>从音频第 <paramref name="start"/> 帧起复制 <paramref name="frames"/> 帧, 音频范围以外 (或没有音频) 补静音。</summary>
    private static void CopyFrom(AudioClip? clip, long start, Span<float> output, int frames, ref long readFrame)
    {
        output.Clear();
        readFrame = start + frames;
        if (clip is null) return;
        long total = clip.FrameCount;
        long a = Math.Max(start, 0), b = Math.Min(start + frames, total);
        if (b > a)
            clip.Samples.AsSpan((int)(a * Channels), (int)((b - a) * Channels)).CopyTo(output[(int)((a - start) * Channels)..]);
    }

    private void ReadStretched(Span<float> output, int frames)
    {
        int written = 0;
        while (written < frames)
        {
            int got = _stretch!.ReceiveSamples(output[(written * Channels)..], frames - written);
            written += got;
            if (got > 0) continue;
            CopyFrom(_clip, _readFrame, _stretchInput, StretchChunkFrames, ref _readFrame);
            _stretch.PutSamples(_stretchInput, StretchChunkFrames);
        }
    }

    private sealed class Voice(float[] samples, int position, bool metronome)
    {
        public float[] Samples { get; } = samples;
        public bool Metronome { get; } = metronome;
        public int Position { get; set; } = position;
    }
}
