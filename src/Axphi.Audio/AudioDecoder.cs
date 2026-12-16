using Axphi.Presentation.Audio;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using NVorbis;

namespace Axphi.Audio;

/// <summary>
/// 把音频文件整个解码成立体声 float 采样, 并重采样到输出采样率。
/// ogg 用 NVorbis (Windows 自带的 Media Foundation 一般解不了), PCM wav 直接读, 都是托管代码, 各平台一样;
/// 其余 (mp3、flac、m4a、压缩 wav…) 交给系统解码器: Windows 用 Media Foundation, macOS 用 AudioToolbox (ExtAudioFile)。
/// </summary>
internal static class AudioDecoder
{
    /// <param name="fileName">原文件名 (可选): macOS 的解码器靠扩展名辅助判断格式。</param>
    public static AudioClip Decode(byte[] data, int targetRate, CancellationToken ct, string? fileName = null)
    {
        if (StartsWith(data, "OggS"u8))
        {
            using var vorbis = new VorbisSampleProvider(new MemoryStream(data, writable: false));
            return ReadAll(vorbis, vorbis.TotalFrames, targetRate, ct);
        }
        if (StartsWith(data, "RIFF"u8))
        {
            try
            {
                using var wav = new WaveFileReader(new MemoryStream(data, writable: false));
                return ReadAll(wav.ToSampleProvider(), wav.SampleCount, targetRate, ct);
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException)
            {
                // 压缩格式的 wav (ADPCM 等): 交给系统解码器
            }
        }
        if (OperatingSystem.IsMacOS())
        {
            using var mac = Mac.MacAudioFileDecoder.Open(data, fileName);
            return ReadAll(mac, mac.TotalFrames, targetRate, ct);
        }
        if (!OperatingSystem.IsWindows())
            throw new NotSupportedException("这个系统上只支持 ogg 和 wav 音频。");
        using var mf = new StreamMediaFoundationReader(new MemoryStream(data, writable: false));
        long frames = mf.WaveFormat.BlockAlign > 0 ? mf.Length / mf.WaveFormat.BlockAlign : 0;
        return ReadAll(mf.ToSampleProvider(), frames, targetRate, ct);
    }

    private static bool StartsWith(byte[] data, ReadOnlySpan<byte> magic) => data.AsSpan().StartsWith(magic);

    private static AudioClip ReadAll(ISampleProvider source, long estimatedFrames, int targetRate, CancellationToken ct)
    {
        int srcRate = source.WaveFormat.SampleRate;
        source = source.WaveFormat.Channels switch
        {
            1 => new MonoToStereoSampleProvider(source),
            2 => source,
            _ => new FrontPairSampleProvider(source),
        };
        if (srcRate != targetRate) source = new WdlResamplingSampleProvider(source, targetRate);

        long estimate = estimatedFrames > 0 ? (long)(estimatedFrames * (double)targetRate / srcRate) * 2 + 8192 : 1 << 20;
        var samples = new float[Math.Clamp(estimate, 8192, Array.MaxLength)];
        int length = 0;
        var chunk = new float[16384];
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            int read = source.Read(chunk, 0, chunk.Length);
            if (read <= 0) break;
            if (length + read > samples.Length)
            {
                if (samples.Length == Array.MaxLength) throw new InvalidDataException("音频太长。");
                Array.Resize(ref samples, (int)Math.Min((long)samples.Length * 2, Array.MaxLength));
            }
            chunk.AsSpan(0, read).CopyTo(samples.AsSpan(length));
            length += read;
        }
        length -= length % 2;
        if (length == 0) throw new InvalidDataException("音频里没有声音数据。");
        Array.Resize(ref samples, length);
        return new AudioClip(samples, targetRate, 2);
    }

    private sealed class VorbisSampleProvider : ISampleProvider, IDisposable
    {
        private readonly VorbisReader _reader;

        public VorbisSampleProvider(Stream stream)
        {
            _reader = new VorbisReader(stream, closeOnDispose: true);
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(_reader.SampleRate, _reader.Channels);
        }

        public WaveFormat WaveFormat { get; }

        public long TotalFrames => _reader.TotalSamples;

        public int Read(float[] buffer, int offset, int count)
        {
            count -= count % WaveFormat.Channels;
            return _reader.ReadSamples(buffer, offset, count);
        }

        public void Dispose() => _reader.Dispose();
    }

    /// <summary>多声道只取前两个声道 (前左、前右)。</summary>
    private sealed class FrontPairSampleProvider(ISampleProvider source) : ISampleProvider
    {
        private readonly int _channels = source.WaveFormat.Channels;
        private float[] _buffer = [];

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);

        public int Read(float[] buffer, int offset, int count)
        {
            int frames = count / 2;
            int need = frames * _channels;
            if (_buffer.Length < need) _buffer = new float[need];
            int read = source.Read(_buffer, 0, need) / _channels;
            for (int i = 0; i < read; i++)
            {
                buffer[offset + i * 2] = _buffer[i * _channels];
                buffer[offset + i * 2 + 1] = _buffer[i * _channels + 1];
            }
            return read * 2;
        }
    }
}
