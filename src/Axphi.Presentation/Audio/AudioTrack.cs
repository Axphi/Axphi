using Axphi.Core.Audio;
using Axphi.Core.History;
using Axphi.Core.Model;
using Axphi.Presentation.Documents;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Axphi.Presentation.Audio;

public enum AudioTrackState
{
    None,
    Loading,
    Ready,
    Failed,
}

/// <summary>
/// 工程的音频轨: 工程里的音频文件变化时 (导入、撤销导入、打开工程) 在后台解码并计算波形, 交给引擎;
/// 以及偏移、锁定、音量这些设置。
/// </summary>
public sealed partial class AudioTrack : ObservableObject
{
    private readonly DocumentSession _session;
    private readonly IAudioEngine _engine;
    private ProjectAsset? _asset;
    private CancellationTokenSource? _cts;

    public AudioTrack(DocumentSession session, IAudioEngine engine)
    {
        _session = session;
        _engine = engine;
        session.DocumentReplaced += (_, _) => { _engine.Volume = (float)Volume; Sync(); };
        session.ChartChanged += (_, _) => Sync();
        _engine.Volume = (float)Volume;
        Sync();
    }

    [ObservableProperty] private AudioClip? _clip;
    [ObservableProperty] private WaveformPeaks? _peaks;
    [ObservableProperty] private AudioTrackState _state;
    [ObservableProperty] private string? _error;

    /// <summary>当前的加载任务 (测试用)。</summary>
    public Task LoadTask { get; private set; } = Task.CompletedTask;

    public string? FileName => _asset?.FileName;

    private ProjectMetadata Meta => _session.Metadata;

    /// <summary>音频偏移 (毫秒, 正数表示音频推后): 谱面时间 = 音频时间 + 偏移。</summary>
    public double OffsetMs => Meta.AudioOffsetMs;

    public bool IsLocked => Meta.AudioTrackLocked;

    public double Volume => Math.Clamp(Meta.AudioVolume, 0, 1);

    /// <summary>修改偏移 (可撤销; 在事务里连续修改会合并为一步)。锁定时忽略。</summary>
    public void SetOffset(double ms)
    {
        if (IsLocked || !double.IsFinite(ms)) return;
        ms = Math.Round(ms, 3);
        if (ms == Meta.AudioOffsetMs) return;
        var meta = Meta;
        _session.Execute(new SetValueCommand<double>("修改音频偏移", meta, nameof(ProjectMetadata.AudioOffsetMs), v => meta.AudioOffsetMs = v, meta.AudioOffsetMs, ms));
    }

    public void ToggleLock()
    {
        Meta.AudioTrackLocked = !Meta.AudioTrackLocked;
        _session.NotifyViewStateChanged();
    }

    /// <summary>音量是试听设置, 不进撤销栈。</summary>
    public void SetVolume(double volume)
    {
        volume = Math.Clamp(volume, 0, 1);
        if (volume == Meta.AudioVolume) return;
        Meta.AudioVolume = volume;
        _engine.Volume = (float)volume;
        _session.NotifyViewStateChanged();
    }

    private void Sync()
    {
        var asset = _session.Project.Audio;
        if (ReferenceEquals(asset, _asset)) return;
        _asset = asset;
        OnPropertyChanged(nameof(FileName));
        _cts?.Cancel();
        _cts = null;
        _engine.SetClip(null);
        Clip = null;
        Peaks = null;
        Error = null;
        if (asset is null)
        {
            State = AudioTrackState.None;
            LoadTask = Task.CompletedTask;
            return;
        }
        State = AudioTrackState.Loading;
        var cts = _cts = new CancellationTokenSource();
        LoadTask = LoadAsync(asset, cts.Token);
    }

    private async Task LoadAsync(ProjectAsset asset, CancellationToken ct)
    {
        try
        {
            var (clip, peaks) = await Task.Run(() =>
            {
                var c = _engine.Decode(asset.FileName, asset.Data, ct);
                return (c, WaveformPeaks.Build(c, ct));
            }, ct);
            if (ct.IsCancellationRequested) return;
            _engine.SetClip(clip);
            Clip = clip;
            Peaks = peaks;
            State = AudioTrackState.Ready;
        }
        catch (OperationCanceledException)
        {
        }
        // 解码器可能抛出任何类型的异常 (格式错误、COM 错误…), 都只表示这个文件用不了
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            State = AudioTrackState.Failed;
            Error = ex.Message;
        }
    }
}
