using System.Runtime.InteropServices;

namespace Axphi.Audio.Mac;

/// <summary>
/// macOS 系统框架 (AudioUnit、AudioToolbox、CoreAudio、CoreFoundation) 的 P/Invoke 声明。
/// 都是系统自带的框架, 不需要随程序分发原生库。结构体布局按 64 位 (arm64 / x86_64) 的 C 定义。
/// </summary>
internal static unsafe class MacNative
{
    private const string AudioUnitLib = "/System/Library/Frameworks/AudioUnit.framework/AudioUnit";
    private const string AudioToolboxLib = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";
    private const string CoreAudioLib = "/System/Library/Frameworks/CoreAudio.framework/CoreAudio";
    private const string CoreFoundationLib = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string LibSystem = "/usr/lib/libSystem.dylib";

    /// <summary>四字符码 (如 'lpcm') → UInt32。</summary>
    public static uint FourCC(string s) => (uint)(s[0] << 24 | s[1] << 16 | s[2] << 8 | s[3]);

    // ---------- 常量 ----------

    public static readonly uint kAudioUnitType_Output = FourCC("auou");
    public static readonly uint kAudioUnitSubType_DefaultOutput = FourCC("def ");
    public static readonly uint kAudioUnitManufacturer_Apple = FourCC("appl");
    public static readonly uint kAudioFormatLinearPCM = FourCC("lpcm");

    public const uint kAudioFormatFlagIsFloat = 1;
    public const uint kAudioFormatFlagIsPacked = 8;

    public const uint kAudioUnitProperty_StreamFormat = 8;
    public const uint kAudioUnitProperty_SetRenderCallback = 23;
    public const uint kAudioOutputUnitProperty_CurrentDevice = 2000;
    public const uint kAudioUnitScope_Global = 0;
    public const uint kAudioUnitScope_Input = 1;
    public const uint kAudioUnitScope_Output = 2;

    public static readonly uint kExtAudioFileProperty_FileDataFormat = FourCC("ffmt");
    public static readonly uint kExtAudioFileProperty_ClientDataFormat = FourCC("cfmt");
    public static readonly uint kExtAudioFileProperty_FileLengthFrames = FourCC("#frm");

    public static readonly uint kAudioDevicePropertyLatency = FourCC("ltnc");
    public static readonly uint kAudioDevicePropertySafetyOffset = FourCC("saft");
    public static readonly uint kAudioObjectPropertyScopeOutput = FourCC("outp");
    public const uint kAudioObjectPropertyElementMain = 0;

    public const uint kAudioTimeStampHostTimeValid = 1 << 1;

    // ---------- 结构体 ----------

    [StructLayout(LayoutKind.Sequential)]
    public struct AudioComponentDescription
    {
        public uint ComponentType;
        public uint ComponentSubType;
        public uint ComponentManufacturer;
        public uint ComponentFlags;
        public uint ComponentFlagsMask;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AudioStreamBasicDescription
    {
        public double SampleRate;
        public uint FormatID;
        public uint FormatFlags;
        public uint BytesPerPacket;
        public uint FramesPerPacket;
        public uint BytesPerFrame;
        public uint ChannelsPerFrame;
        public uint BitsPerChannel;
        public uint Reserved;

        /// <summary>交错、紧凑的 32 位 float PCM。</summary>
        public static AudioStreamBasicDescription Float32(double rate, uint channels) => new()
        {
            SampleRate = rate,
            FormatID = kAudioFormatLinearPCM,
            FormatFlags = kAudioFormatFlagIsFloat | kAudioFormatFlagIsPacked,
            BytesPerPacket = 4 * channels,
            FramesPerPacket = 1,
            BytesPerFrame = 4 * channels,
            ChannelsPerFrame = channels,
            BitsPerChannel = 32,
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AudioBuffer
    {
        public uint NumberChannels;
        public uint DataByteSize;
        public void* Data;
    }

    /// <summary>只有一个缓冲区的 AudioBufferList (交错格式只需要一个)。C 里 mBuffers 按指针对齐, 在偏移 8 处。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct AudioBufferList1
    {
        public uint NumberBuffers;
        public AudioBuffer Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SMPTETime
    {
        public short Subframes;
        public short SubframeDivisor;
        public uint Counter;
        public uint Type;
        public uint Flags;
        public short Hours;
        public short Minutes;
        public short Seconds;
        public short Frames;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AudioTimeStamp
    {
        public double SampleTime;
        public ulong HostTime;
        public double RateScalar;
        public ulong WordClockTime;
        public SMPTETime SMPTETime;
        public uint Flags;
        public uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AURenderCallbackStruct
    {
        public delegate* unmanaged<IntPtr, uint*, AudioTimeStamp*, uint, uint, AudioBufferList1*, int> InputProc;
        public IntPtr InputProcRefCon;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AudioObjectPropertyAddress
    {
        public uint Selector;
        public uint Scope;
        public uint Element;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MachTimebaseInfo
    {
        public uint Numer;
        public uint Denom;
    }

    // ---------- AudioUnit ----------

    [DllImport(AudioUnitLib)]
    public static extern IntPtr AudioComponentFindNext(IntPtr inComponent, ref AudioComponentDescription inDesc);

    [DllImport(AudioUnitLib)]
    public static extern int AudioComponentInstanceNew(IntPtr inComponent, out IntPtr outInstance);

    [DllImport(AudioUnitLib)]
    public static extern int AudioComponentInstanceDispose(IntPtr inInstance);

    [DllImport(AudioUnitLib)]
    public static extern int AudioUnitInitialize(IntPtr inUnit);

    [DllImport(AudioUnitLib)]
    public static extern int AudioUnitUninitialize(IntPtr inUnit);

    [DllImport(AudioUnitLib)]
    public static extern int AudioUnitSetProperty(IntPtr inUnit, uint inID, uint inScope, uint inElement, void* inData, uint inDataSize);

    [DllImport(AudioUnitLib)]
    public static extern int AudioUnitGetProperty(IntPtr inUnit, uint inID, uint inScope, uint inElement, void* outData, ref uint ioDataSize);

    [DllImport(AudioUnitLib)]
    public static extern int AudioOutputUnitStart(IntPtr ci);

    [DllImport(AudioUnitLib)]
    public static extern int AudioOutputUnitStop(IntPtr ci);

    // ---------- CoreAudio (设备属性) ----------

    [DllImport(CoreAudioLib)]
    public static extern int AudioObjectGetPropertyData(uint inObjectID, ref AudioObjectPropertyAddress inAddress,
        uint inQualifierDataSize, IntPtr inQualifierData, ref uint ioDataSize, void* outData);

    // ---------- ExtAudioFile ----------

    [DllImport(AudioToolboxLib)]
    public static extern int ExtAudioFileOpenURL(IntPtr inURL, out IntPtr outExtAudioFile);

    [DllImport(AudioToolboxLib)]
    public static extern int ExtAudioFileDispose(IntPtr inExtAudioFile);

    [DllImport(AudioToolboxLib)]
    public static extern int ExtAudioFileGetProperty(IntPtr inExtAudioFile, uint inPropertyID, ref uint ioPropertyDataSize, void* outPropertyData);

    [DllImport(AudioToolboxLib)]
    public static extern int ExtAudioFileSetProperty(IntPtr inExtAudioFile, uint inPropertyID, uint inPropertyDataSize, void* inPropertyData);

    [DllImport(AudioToolboxLib)]
    public static extern int ExtAudioFileRead(IntPtr inExtAudioFile, ref uint ioNumberFrames, AudioBufferList1* ioData);

    // ---------- CoreFoundation ----------

    [DllImport(CoreFoundationLib)]
    public static extern IntPtr CFURLCreateFromFileSystemRepresentation(IntPtr allocator, byte* buffer, nint bufLen, byte isDirectory);

    [DllImport(CoreFoundationLib)]
    public static extern void CFRelease(IntPtr cf);

    [DllImport(CoreFoundationLib)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool CFStringGetCString(IntPtr str, byte* buffer, nint size, uint encoding);

    // ---------- 时钟 ----------

    [DllImport(LibSystem)]
    public static extern ulong mach_absolute_time();

    [DllImport(LibSystem)]
    public static extern int mach_timebase_info(out MachTimebaseInfo info);

    /// <summary>OSStatus 写成可读的文本 (四字符码或数字)。</summary>
    public static string StatusText(int status)
    {
        uint u = (uint)status;
        var chars = new[] { (char)(u >> 24 & 0xFF), (char)(u >> 16 & 0xFF), (char)(u >> 8 & 0xFF), (char)(u & 0xFF) };
        return chars.All(c => c is >= ' ' and <= '~') ? $"'{new string(chars)}' ({status})" : status.ToString();
    }
}
