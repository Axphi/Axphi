using Axphi.Presentation.Audio;
using NAudio.Wave;
using SoundTouch;

namespace Axphi.Audio;

/// <summary>
/// 一直在给输出设备供数据的采样源 (暂停时输出静音), 这样跳转只是换一下读取位置, 不用重启设备。
/// <para>跳转请求由 UI 线程提交, 音频线程在下一次 <see cref="Read"/> 开头生效, 并记下生效时已写出的帧数
/// (<see cref="SeekMarkFrames"/>); 设备播到这一帧时, 新位置的声音才真正发出来, 据此算出准确的播放位置。</para>
/// </summary>
internal sealed class PlaybackSource : ISampleProvider
{
    private const int Channels = 2;
    private const int StretchChunkFrames = 2048;

    private readonly object _sync = new();
    private readonly int _rate;

    // UI 线程提交、音频线程取走 (受 _sync 保护)
    private AudioClip? _pendingClip;
    private bool _clipChanged;
    private bool _pending;
    private bool _pendingPlay;
    private double _pendingMs;
    private double _pendingSpeed = 1;
    private bool _pendingPreservePitch = true;

    // 只在音频线程使用
    private AudioClip? _clip;
    private bool _playing;
    private long _readFrame;
    private double _speed = 1;
    private SoundTouchProcessor? _stretch;
    private float[] _stretchInput = new float[StretchChunkFrames * Channels];

    // 播放位置记录 (受 _sync 保护)
    private long _framesWritten;
    private long _seekMark;
    private bool _seekApplied = true;
    private double _seekClipMs;
    private double _activeSpeed = 1;

    private volatile float _volume = 1;

    public PlaybackSource(int sampleRate)
    {
        _rate = sampleRate;
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, Channels);
    }

    public WaveFormat WaveFormat { get; }

    public float Volume
    {
        get => _volume;
        set => _volume = Math.Clamp(value, 0, 1);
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
        if (!_playing || _clip is null) output.Clear();
        else if (_stretch is null) CopyFrom(_clip, _readFrame, output, frames, ref _readFrame);
        else ReadStretched(_clip, output, frames);

        float v = _volume;
        if (v != 1)
            for (int i = 0; i < output.Length; i++) output[i] *= v;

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
        _playing = _pendingPlay;
        if (!_playing) return;

        _readFrame = (long)Math.Round(_pendingMs * _rate / 1000);
        _speed = _pendingSpeed;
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

    /// <summary>从音频第 <paramref name="start"/> 帧起复制 <paramref name="frames"/> 帧, 音频范围以外补静音。</summary>
    private static void CopyFrom(AudioClip clip, long start, Span<float> output, int frames, ref long readFrame)
    {
        output.Clear();
        long total = clip.FrameCount;
        long a = Math.Max(start, 0), b = Math.Min(start + frames, total);
        if (b > a)
            clip.Samples.AsSpan((int)(a * Channels), (int)((b - a) * Channels)).CopyTo(output[(int)((a - start) * Channels)..]);
        readFrame = start + frames;
    }

    private void ReadStretched(AudioClip clip, Span<float> output, int frames)
    {
        int written = 0;
        while (written < frames)
        {
            int got = _stretch!.ReceiveSamples(output[(written * Channels)..], frames - written);
            written += got;
            if (got > 0) continue;
            CopyFrom(clip, _readFrame, _stretchInput, StretchChunkFrames, ref _readFrame);
            _stretch.PutSamples(_stretchInput, StretchChunkFrames);
        }
    }
}
