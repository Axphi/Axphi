using Axphi.Presentation.Audio;
using Axphi.Presentation.Inspector;
using Axphi.Presentation.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.ViewModels;

/// <summary>跟随同一输出设备的节拍点击。使用设备报告的时间，测到的是额外输出延迟和个人点击偏差之和。</summary>
public sealed partial class AudioCalibrationViewModel : ObservableObject
{
    private const int Period = 1000, Beats = 12;
    private readonly PlaybackController _playback;
    private readonly List<int> _samples = [];
    private int _lastBeat;
    private Axphi.Core.Audio.AudioOutput? _output;
    public string OutputName => _output?.Name ?? "默认输出";

    public AudioCalibrationViewModel(PlaybackController playback, UserPreferences preferences)
    {
        _playback = playback;
        _output = playback.Output;
        Latency = new ScrubNumber(() => preferences.LatencyFor(_output?.Id),
            v => preferences.SetLatencyFor(_output?.Id, (int)Math.Round(v)), -500, 500, 1, "0", " ms");
    }

    public ScrubNumber Latency { get; }
    [ObservableProperty] private bool _running;
    [ObservableProperty] private string _message = "声卡已报告的延迟会自动扣除，这里只补偿额外延迟。";
    [ObservableProperty] private int? _suggestedMs;
    [ObservableProperty] private double _phase;

    [RelayCommand]
    private void Toggle()
    {
        CheckOutput();
        if (Running) { Stop(); return; }
        _samples.Clear();
        SuggestedMs = null;
        _lastBeat = 0;
        Running = _playback.StartCalibration(Beats, Period);
        Message = Running ? "先听两声找节奏，再跟着声音点击。每拍只记一次。" : "没有可用的音频输出设备。";
    }

    private bool CheckOutput()
    {
        if (_playback.Output == _output) return true;
        if (Running) Stop();
        _output = _playback.Output;
        OnPropertyChanged(nameof(OutputName));
        Latency.Refresh();
        SuggestedMs = null;
        Message = "输出设备已切换，已读取该设备的补偿值。";
        return false;
    }

    public void Tick()
    {
        if (!CheckOutput() || !Running) return;
        if (_playback.CalibrationMs is not { } ms || ms >= (Beats + 0.5) * Period) Stop();
        else Phase = (ms + Period / 2) % Period;
    }

    public void Tap()
    {
        if (!CheckOutput() || !Running || _playback.CalibrationMs is not { } ms) return;
        int beat = (int)Math.Floor(ms / Period + 0.5);
        if (beat <= _lastBeat || beat > Beats) return;
        _lastBeat = beat;
        int delta = (int)Math.Round(ms - beat * Period);
        _samples.Add(delta);
        Message = $"第 {_samples.Count} 次    {delta:+0;-0;0} ms";
        if (_samples.Count == 8) Stop();
    }

    public void Stop()
    {
        if (!Running) return;
        _playback.EndCalibration();
        Running = false;
        if (_samples.Count < 4)
        {
            Message = "至少点击 4 次才能估算延迟。原设置未改动。";
            return;
        }
        _samples.Sort();
        int mid = _samples.Count / 2;
        SuggestedMs = (_samples[mid] + _samples[(_samples.Count - 1) / 2]) / 2;
        Message = $"共 {_samples.Count} 次，建议补偿 {SuggestedMs:+0;-0;0} ms（中位数）";
    }

    [RelayCommand]
    private void Apply()
    {
        if (CheckOutput() && SuggestedMs is { } ms) Latency.Value = ms;
    }

    [RelayCommand]
    private void Reset() => Latency.Value = 0;
}
