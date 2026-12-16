using System.Text;
using NAudio.Wave;
using static Axphi.Audio.Mac.MacNative;

namespace Axphi.Audio.Mac;

/// <summary>
/// macOS 系统解码器 (AudioToolbox 的 ExtAudioFile): mp3、m4a / aac、flac、alac、aiff、caf、压缩 wav 等。
/// ExtAudioFile 只能从文件打开, 所以先把数据写进临时文件 (保留原扩展名, 帮助判断格式), 用完删掉。
/// 输出为交错的 float, 声道数和采样率同原文件, 由 <see cref="AudioDecoder"/> 统一转成立体声并重采样。
/// </summary>
internal sealed unsafe class MacAudioFileDecoder : ISampleProvider, IDisposable
{
    private readonly string _tempPath;
    private IntPtr _file;

    private MacAudioFileDecoder(string tempPath, IntPtr file, int rate, int channels, long totalFrames)
    {
        _tempPath = tempPath;
        _file = file;
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(rate, channels);
        TotalFrames = totalFrames;
    }

    public WaveFormat WaveFormat { get; }

    /// <summary>总帧数 (原采样率); 未知时为 0。</summary>
    public long TotalFrames { get; }

    public static MacAudioFileDecoder Open(byte[] data, string? fileName)
    {
        string ext = Path.GetExtension(fileName ?? "");
        if (ext.Length is 0 or > 8 || ext.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '.')) ext = ".audio";
        string temp = Path.Combine(Path.GetTempPath(), $"axphi-decode-{Guid.NewGuid():N}{ext}");
        File.WriteAllBytes(temp, data);
        IntPtr file = IntPtr.Zero;
        try
        {
            var path = Encoding.UTF8.GetBytes(temp);
            IntPtr url;
            fixed (byte* p = path)
                url = CFURLCreateFromFileSystemRepresentation(IntPtr.Zero, p, path.Length, 0);
            if (url == IntPtr.Zero) throw new InvalidDataException("无法创建临时文件的路径。");
            int st;
            try
            {
                st = ExtAudioFileOpenURL(url, out file);
            }
            finally
            {
                CFRelease(url);
            }
            if (st != 0 || file == IntPtr.Zero) throw new InvalidDataException($"系统解码器打不开这个音频 ({StatusText(st)})。");

            var src = default(AudioStreamBasicDescription);
            uint size = (uint)sizeof(AudioStreamBasicDescription);
            st = ExtAudioFileGetProperty(file, kExtAudioFileProperty_FileDataFormat, ref size, &src);
            if (st != 0) throw new InvalidDataException($"读不出音频格式 ({StatusText(st)})。");
            int rate = (int)Math.Round(src.SampleRate);
            int channels = (int)src.ChannelsPerFrame;
            if (rate <= 0 || channels <= 0) throw new InvalidDataException("音频格式无效。");

            var client = AudioStreamBasicDescription.Float32(rate, (uint)channels);
            st = ExtAudioFileSetProperty(file, kExtAudioFileProperty_ClientDataFormat, (uint)sizeof(AudioStreamBasicDescription), &client);
            if (st != 0) throw new InvalidDataException($"无法解码成 float ({StatusText(st)})。");

            long frames = 0;
            size = sizeof(long);
            if (ExtAudioFileGetProperty(file, kExtAudioFileProperty_FileLengthFrames, ref size, &frames) != 0 || frames < 0) frames = 0;

            return new MacAudioFileDecoder(temp, file, rate, channels, frames);
        }
        catch
        {
            if (file != IntPtr.Zero) ExtAudioFileDispose(file);
            TryDelete(temp);
            throw;
        }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        if (_file == IntPtr.Zero) return 0;
        int channels = WaveFormat.Channels;
        uint frames = (uint)(count / channels);
        if (frames == 0) return 0;
        fixed (float* p = &buffer[offset])
        {
            var list = new AudioBufferList1
            {
                NumberBuffers = 1,
                Buffer = new AudioBuffer { NumberChannels = (uint)channels, DataByteSize = frames * (uint)channels * sizeof(float), Data = p },
            };
            int st = ExtAudioFileRead(_file, ref frames, &list);
            if (st != 0) throw new InvalidDataException($"解码出错 ({StatusText(st)})。");
        }
        return (int)frames * channels;
    }

    public void Dispose()
    {
        if (_file != IntPtr.Zero)
        {
            ExtAudioFileDispose(_file);
            _file = IntPtr.Zero;
        }
        TryDelete(_tempPath);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
