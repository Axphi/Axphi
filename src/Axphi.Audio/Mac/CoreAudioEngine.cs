using System.Runtime.InteropServices;
using Axphi.Core.Audio;
using static Axphi.Audio.Mac.MacNative;

namespace Axphi.Audio.Mac;

/// <summary>
/// macOS 的音频输出: CoreAudio 的默认输出单元 (kAudioUnitSubType_DefaultOutput), 拉取模式从 <see cref="PlaybackSource"/> 取数据。
/// <para>同 Windows 版: 设备一直开着 (暂停时输出静音), 跳转不用重启设备。默认输出单元自己跟随系统默认设备 (插拔耳机),
/// 设备采样率变了也由它转换, 所以不需要监听设备变化。</para>
/// <para>播放位置: 渲染回调里记下"这一块的第一帧什么时候发声"(回调时间戳的主机时间 + 设备延迟) 和它之前已写出的帧数,
/// 读取时按主机时钟插值, 得到设备已经播出的帧数。</para>
/// </summary>
public sealed unsafe class CoreAudioEngine : IAudioEngine
{
    private const uint Channels = 2;

    private readonly PlaybackSource _source;
    private readonly object _clockLock = new();
    private readonly double _hostTicksToSeconds;
    private GCHandle _self;
    private IntPtr _unit;
    private bool _disposed;
    private double _speed = 1;
    private bool _preservePitch = true;

    // 音频线程写、UI 线程读 (受 _clockLock 保护)
    private long _framesRendered;
    private long _blockStartFrames;
    private ulong _blockStartHost;
    private bool _haveTimestamp;

    // 只在音频线程使用
    private float[] _scratch = new float[4096];
    private ulong _latencyHostTicks;

    public CoreAudioEngine()
    {
        mach_timebase_info(out var tb);
        _hostTicksToSeconds = tb.Denom == 0 ? 1e-9 : tb.Numer / (double)tb.Denom * 1e-9;

        int rate = 48000;
        try
        {
            _unit = CreateUnit(out rate);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
        {
            // 没有输出设备等: 引擎照常工作, 只是没有声音 (播放改用系统时钟)
            System.Diagnostics.Trace.WriteLine($"CoreAudio 输出不可用: {ex.Message}");
            _unit = IntPtr.Zero;
        }
        SampleRate = rate;
        _source = new PlaybackSource(rate, HitsoundBank.Load(rate));
        if (_unit != IntPtr.Zero) Start();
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

    public double PositionMs => _source.PositionAt(PlayedMs());

    public float HitsoundVolume
    {
        get => _source.HitsoundVolume;
        set => _source.HitsoundVolume = value;
    }

    public float MetronomeVolume
    {
        get => _source.MetronomeVolume;
        set => _source.MetronomeVolume = value;
    }

    public AudioClip Decode(string fileName, byte[] data, CancellationToken ct) => AudioDecoder.Decode(data, SampleRate, ct, fileName);

    public void SetHitsounds(IReadOnlyList<HitsoundEvent> events) => _source.SetHitsounds(events);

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
        if (_disposed) return;
        _disposed = true;
        if (_unit != IntPtr.Zero)
        {
            AudioOutputUnitStop(_unit);
            AudioUnitUninitialize(_unit);
            AudioComponentInstanceDispose(_unit);
            _unit = IntPtr.Zero;
        }
        if (_self.IsAllocated) _self.Free();
    }

    // 默认输出单元会自行换设备。系统的临时设备号只用来发现变化，存设置使用 UID。
    private uint _device;
    private AudioOutput? _output;
    private long _nextCheck;
    public AudioOutput? Output
    {
        get
        {
            if (_unit == IntPtr.Zero) return null;
            if (Environment.TickCount64 < _nextCheck) return _output;
            _nextCheck = Environment.TickCount64 + 250;
            uint device = CurrentDevice(_unit);
            if (device != _device)
            {
                _device = device;
                _output = device != 0 && DeviceText(device, "uid ") is { } uid
                    ? new(uid, DeviceText(device, "lnam") ?? "默认输出") : null;
                _latencyHostTicks = SecondsToHost(DeviceLatencySeconds(_unit, SampleRate));
            }
            return _output;
        }
    }

    private static string? DeviceText(uint device, string selector)
    {
        var address = new AudioObjectPropertyAddress { Selector = FourCC(selector), Scope = FourCC("glob") };
        IntPtr value = IntPtr.Zero;
        uint size = (uint)IntPtr.Size;
        if (AudioObjectGetPropertyData(device, ref address, 0, IntPtr.Zero, ref size, &value) != 0 || value == IntPtr.Zero) return null;
        try
        {
            byte* buffer = stackalloc byte[1024];
            return CFStringGetCString(value, buffer, 1024, 0x08000100) ? Marshal.PtrToStringUTF8((IntPtr)buffer) : null;
        }
        finally { CFRelease(value); }
    }

    private static uint CurrentDevice(IntPtr unit)
    {
        uint device = 0, size = sizeof(uint);
        return AudioUnitGetProperty(unit, kAudioOutputUnitProperty_CurrentDevice, kAudioUnitScope_Global, 0, &device, ref size) == 0 ? device : 0;
    }

    // ================= 设备 =================

    /// <summary>创建默认输出单元: 输入端设为交错的立体声 float、采样率同硬件 (避免一次重采样), 挂上渲染回调。</summary>
    private IntPtr CreateUnit(out int rate)
    {
        var desc = new AudioComponentDescription
        {
            ComponentType = kAudioUnitType_Output,
            ComponentSubType = kAudioUnitSubType_DefaultOutput,
            ComponentManufacturer = kAudioUnitManufacturer_Apple,
        };
        var component = AudioComponentFindNext(IntPtr.Zero, ref desc);
        if (component == IntPtr.Zero) throw new InvalidOperationException("找不到默认输出单元。");
        Check(AudioComponentInstanceNew(component, out var unit), "AudioComponentInstanceNew");
        try
        {
            // 硬件一侧的格式 (输出端) 决定采样率
            var hw = default(AudioStreamBasicDescription);
            uint size = (uint)sizeof(AudioStreamBasicDescription);
            int st = AudioUnitGetProperty(unit, kAudioUnitProperty_StreamFormat, kAudioUnitScope_Output, 0, &hw, ref size);
            rate = st == 0 && hw.SampleRate is >= 8000 and <= 384000 ? (int)Math.Round(hw.SampleRate) : 48000;

            var fmt = AudioStreamBasicDescription.Float32(rate, Channels);
            Check(AudioUnitSetProperty(unit, kAudioUnitProperty_StreamFormat, kAudioUnitScope_Input, 0, &fmt, (uint)sizeof(AudioStreamBasicDescription)),
                "设置输入格式");

            _self = GCHandle.Alloc(this);
            var cb = new AURenderCallbackStruct { InputProc = &Render, InputProcRefCon = GCHandle.ToIntPtr(_self) };
            Check(AudioUnitSetProperty(unit, kAudioUnitProperty_SetRenderCallback, kAudioUnitScope_Input, 0, &cb, (uint)sizeof(AURenderCallbackStruct)),
                "设置渲染回调");
            Check(AudioUnitInitialize(unit), "AudioUnitInitialize");
            _latencyHostTicks = SecondsToHost(DeviceLatencySeconds(unit, rate));
            return unit;
        }
        catch
        {
            AudioComponentInstanceDispose(unit);
            if (_self.IsAllocated) _self.Free();
            throw;
        }
    }

    private void Start()
    {
        int st = AudioOutputUnitStart(_unit);
        IsAvailable = st == 0;
        if (st != 0) System.Diagnostics.Trace.WriteLine($"AudioOutputUnitStart 失败: {StatusText(st)}");
    }

    /// <summary>当前输出设备的延迟 + 安全偏移 (秒); 取不到时为 0。</summary>
    private static double DeviceLatencySeconds(IntPtr unit, int rate)
    {
        uint device = CurrentDevice(unit);
        if (device == 0) return 0;
        uint frames = 0;
        foreach (var selector in new[] { kAudioDevicePropertyLatency, kAudioDevicePropertySafetyOffset })
        {
            var addr = new AudioObjectPropertyAddress { Selector = selector, Scope = kAudioObjectPropertyScopeOutput, Element = kAudioObjectPropertyElementMain };
            uint value = 0;
            uint vs = sizeof(uint);
            if (AudioObjectGetPropertyData(device, ref addr, 0, IntPtr.Zero, ref vs, &value) == 0 && value < 1_000_000) frames += value;
        }
        return frames / (double)rate;
    }

    private static void Check(int status, string what)
    {
        if (status != 0) throw new InvalidOperationException($"{what} 失败: {StatusText(status)}");
    }

    private ulong SecondsToHost(double seconds) => (ulong)Math.Max(0, seconds / _hostTicksToSeconds);

    // ================= 时钟 =================

    /// <summary>设备从启动起已经播出的毫秒数。</summary>
    private double PlayedMs()
    {
        long rendered, startFrames;
        ulong startHost;
        lock (_clockLock)
        {
            if (!_haveTimestamp) return 0;
            rendered = _framesRendered;
            startFrames = _blockStartFrames;
            startHost = _blockStartHost;
        }
        // 主机时间可能还没到这一块的发声时刻 (负的经过时间): 说明前面的帧还在播
        double elapsed = (long)(mach_absolute_time() - startHost) * _hostTicksToSeconds;
        double frames = Math.Clamp(startFrames + elapsed * SampleRate, 0, rendered);
        return frames * 1000.0 / SampleRate;
    }

    // ================= 音频线程 =================

    [UnmanagedCallersOnly]
    private static int Render(IntPtr refCon, uint* flags, AudioTimeStamp* timeStamp, uint bus, uint frameCount, AudioBufferList1* data)
    {
        try
        {
            if (GCHandle.FromIntPtr(refCon).Target is CoreAudioEngine engine) engine.Fill(timeStamp, frameCount, data);
        }
        catch
        {
            // 回调里不能让异常穿出去 (会直接终止进程); 这一块输出静音
            if (data is not null && data->NumberBuffers > 0 && data->Buffer.Data is not null)
                new Span<byte>(data->Buffer.Data, (int)data->Buffer.DataByteSize).Clear();
        }
        return 0;
    }

    private void Fill(AudioTimeStamp* timeStamp, uint frameCount, AudioBufferList1* data)
    {
        if (data is null || data->NumberBuffers == 0 || data->Buffer.Data is null) return;
        int capacity = (int)(data->Buffer.DataByteSize / sizeof(float));
        int count = Math.Min((int)(frameCount * Channels), capacity);
        count -= count % (int)Channels;
        if (_scratch.Length < count) _scratch = new float[count];

        int read = _source.Read(_scratch, 0, count);
        var output = new Span<float>(data->Buffer.Data, capacity);
        _scratch.AsSpan(0, read).CopyTo(output);
        output[read..].Clear();

        long frames = count / Channels;
        lock (_clockLock)
        {
            if (timeStamp is not null && (timeStamp->Flags & kAudioTimeStampHostTimeValid) != 0)
            {
                _blockStartFrames = _framesRendered;
                _blockStartHost = timeStamp->HostTime + _latencyHostTicks;
                _haveTimestamp = true;
            }
            else if (!_haveTimestamp)
            {
                // 没有主机时间: 假定这一块马上发声
                _blockStartFrames = _framesRendered;
                _blockStartHost = mach_absolute_time() + _latencyHostTicks;
                _haveTimestamp = true;
            }
            _framesRendered += frames;
        }
    }
}
