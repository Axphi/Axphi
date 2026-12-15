using Axphi.Presentation.Audio;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;

namespace Axphi.Audio;

/// <summary>
/// WASAPI 共享模式输出。设备一直开着 (暂停时输出静音), 跳转不用重启设备;
/// 播放位置来自设备的音频时钟, 已包含输出延迟。默认输出设备变化 (插拔耳机) 时自动切换。
/// </summary>
public sealed class NAudioEngine : IAudioEngine
{
    private const int LatencyMs = 40;

    private readonly object _deviceLock = new();
    private readonly PlaybackSource _source;
    private readonly MMDeviceEnumerator? _enumerator;
    private readonly DeviceNotifier? _notifier;
    private WasapiOut? _out;
    private bool _disposed;
    private double _speed = 1;
    private bool _preservePitch = true;

    public NAudioEngine()
    {
        int rate = 48000;
        try
        {
            _enumerator = new MMDeviceEnumerator();
            using var device = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            rate = device.AudioClient.MixFormat.SampleRate;
            _notifier = new DeviceNotifier(this);
            _enumerator.RegisterEndpointNotificationCallback(_notifier);
        }
        // 没有声卡、音频服务没开等: 引擎照常工作, 只是没有输出
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or PlatformNotSupportedException or TypeInitializationException)
        {
        }
        SampleRate = rate;
        _source = new PlaybackSource(rate, LoadHitsounds(rate));
        StartDevice();
    }

    public bool IsAvailable { get; private set; }

    public int SampleRate { get; }

    public bool IsPlaying { get; private set; }

    public float Volume
    {
        get => _source.Volume;
        set => _source.Volume = value;
    }

    public double Speed
    {
        get => _speed;
        set => _speed = Math.Clamp(value, 0.1, 4);
    }

    public bool PreservePitch
    {
        get => _preservePitch;
        set => _preservePitch = value;
    }

    public double PositionMs
    {
        get
        {
            lock (_deviceLock)
            {
                return _source.PositionAt(PlayedMs());
            }
        }
    }

    public float HitsoundVolume
    {
        get => _source.HitsoundVolume;
        set => _source.HitsoundVolume = value;
    }

    public AudioClip Decode(string fileName, byte[] data, CancellationToken ct) => AudioDecoder.Decode(data, SampleRate, ct);

    public void SetHitsounds(IReadOnlyList<HitsoundEvent> events) => _source.SetHitsounds(events);

    /// <summary>内置打击音 (按 <see cref="HitsoundKind"/> 排列), 解码成输出采样率; 节拍器的声音现场合成。</summary>
    private static float[]?[] LoadHitsounds(int rate)
    {
        var result = new float[]?[Enum.GetValues<HitsoundKind>().Length];
        result[(int)HitsoundKind.Metronome] = ClickSynth.Generate(rate, ClickSynth.NormalHz);
        result[(int)HitsoundKind.MetronomeAccent] = ClickSynth.Generate(rate, ClickSynth.AccentHz);
        foreach (var kind in Enum.GetValues<HitsoundKind>())
        {
            if (result[(int)kind] is not null) continue;
            string name = $"Axphi.Audio.Assets.{kind.ToString().ToLowerInvariant()}.wav";
            using var stream = typeof(NAudioEngine).Assembly.GetManifestResourceStream(name);
            if (stream is null) continue;
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            result[(int)kind] = AudioDecoder.Decode(ms.ToArray(), rate, CancellationToken.None).Samples;
        }
        return result;
    }

    public void SetClip(AudioClip? clip)
    {
        _source.SetClip(clip);
        IsPlaying = false;
    }

    public void Play(double clipMs)
    {
        _source.Play(clipMs, _speed, _preservePitch);
        IsPlaying = true;
    }

    public void Pause()
    {
        _source.Pause();
        IsPlaying = false;
    }

    public void Dispose()
    {
        lock (_deviceLock)
        {
            if (_disposed) return;
            _disposed = true;
            if (_notifier is not null) _enumerator?.UnregisterEndpointNotificationCallback(_notifier);
            _enumerator?.Dispose();
            StopDevice();
        }
    }

    /// <summary>设备从启动起已经播出的毫秒数。</summary>
    private double PlayedMs()
    {
        if (_out is not { } o) return 0;
        try
        {
            return o.GetPosition() * 1000.0 / o.OutputWaveFormat.AverageBytesPerSecond;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return 0; // 设备刚被拔掉, 等切换
        }
    }

    private void StartDevice()
    {
        lock (_deviceLock)
        {
            if (_disposed) return;
            StopDevice();
            _source.ResetCounters();
            try
            {
                var o = new WasapiOut(AudioClientShareMode.Shared, true, LatencyMs);
                o.Init(_source);
                o.Play();
                _out = o;
                IsAvailable = true;
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException or PlatformNotSupportedException)
            {
                _out = null;
                IsAvailable = false;
            }
        }
    }

    private void StopDevice()
    {
        if (_out is null) return;
        try
        {
            _out.Stop();
            _out.Dispose();
        }
        catch (System.Runtime.InteropServices.COMException)
        {
        }
        _out = null;
    }

    /// <summary>默认设备变了: 换到新设备, 正在播放的从原位置继续。</summary>
    private void SwitchDevice()
    {
        lock (_deviceLock)
        {
            if (_disposed) return;
            double pos = _source.PositionAt(PlayedMs());
            StartDevice();
            if (IsPlaying) _source.Play(pos, _speed, _preservePitch);
        }
    }

    private sealed class DeviceNotifier(NAudioEngine engine) : IMMNotificationClient
    {
        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
        {
            if (flow != DataFlow.Render || role != Role.Multimedia) return;
            // 回调线程里不能直接操作设备; 稍等一下让系统把新设备准备好
            Task.Delay(300).ContinueWith(_ => engine.SwitchDevice(), TaskScheduler.Default);
        }

        public void OnDeviceAdded(string pwstrDeviceId) { }
        public void OnDeviceRemoved(string deviceId) { }
        public void OnDeviceStateChanged(string deviceId, DeviceState newState) { }
        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }
    }
}
