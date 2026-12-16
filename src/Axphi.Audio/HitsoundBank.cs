using Axphi.Presentation.Audio;

namespace Axphi.Audio;

/// <summary>内置打击音 (各平台的音频引擎共用)。</summary>
internal static class HitsoundBank
{
    /// <summary>内置打击音 (按 <see cref="HitsoundKind"/> 排列), 解码成输出采样率; 节拍器的声音现场合成。</summary>
    public static float[]?[] Load(int rate)
    {
        var result = new float[]?[Enum.GetValues<HitsoundKind>().Length];
        result[(int)HitsoundKind.Metronome] = ClickSynth.Generate(rate, ClickSynth.NormalHz);
        result[(int)HitsoundKind.MetronomeAccent] = ClickSynth.Generate(rate, ClickSynth.AccentHz);
        foreach (var kind in Enum.GetValues<HitsoundKind>())
        {
            if (result[(int)kind] is not null) continue;
            string name = $"Axphi.Audio.Assets.{kind.ToString().ToLowerInvariant()}.wav";
            using var stream = typeof(HitsoundBank).Assembly.GetManifestResourceStream(name);
            if (stream is null) continue;
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            // 内置的都是 PCM wav, 由托管代码解码, 不依赖平台解码器
            result[(int)kind] = AudioDecoder.Decode(ms.ToArray(), rate, CancellationToken.None).Samples;
        }
        return result;
    }
}
