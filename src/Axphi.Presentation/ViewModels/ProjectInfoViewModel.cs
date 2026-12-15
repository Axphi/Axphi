using Axphi.Core.History;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Timeline;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Axphi.Presentation.ViewModels;

/// <summary>工程信息面板。每次提交 (失去焦点或回车) 是一条可撤销的修改。</summary>
public sealed class ProjectInfoViewModel : ObservableObject
{
    private readonly DocumentSession _session;

    public ProjectInfoViewModel(DocumentSession session)
    {
        _session = session;
        session.ChartChanged += (_, _) => OnPropertyChanged(string.Empty);
    }

    private ChartInfo Info => _session.Chart.Info;

    public static IReadOnlyList<Difficulty> Difficulties { get; } = Enum.GetValues<Difficulty>();

    public string SongName { get => Info.SongName; set => Set("修改曲名", Info.SongName, value, v => Info.SongName = v); }
    public string Composer { get => Info.Composer; set => Set("修改曲师", Info.Composer, value, v => Info.Composer = v); }
    public string Charter { get => Info.Charter; set => Set("修改谱师", Info.Charter, value, v => Info.Charter = v); }
    public string Illustrator { get => Info.Illustrator; set => Set("修改画师", Info.Illustrator, value, v => Info.Illustrator = v); }
    public Difficulty Difficulty { get => Info.Difficulty; set => Set("修改难度", Info.Difficulty, value, v => Info.Difficulty = v); }
    public double Level { get => Info.Level; set => Set("修改定数", Info.Level, value, v => Info.Level = v); }

    public double InitialBpm
    {
        get => _session.Chart.Tempo.InitialBpm;
        set
        {
            if (!double.IsFinite(value) || value < 0) return;
            var tempo = _session.Chart.Tempo;
            Set("修改 BPM", tempo.InitialBpm, value, v => tempo.InitialBpm = v);
        }
    }

    /// <summary>合成总长度, 显示为 "mm:ss.fff"; 输入秒数或 "分:秒" 均可。</summary>
    public string DurationText
    {
        get => TimeFormat.Clock(_session.Chart.Rulers.ToMs(_session.Chart.Duration));
        set
        {
            var chart = _session.Chart;
            if (!TimeFormat.TryParseClock(value, out double ms) || ms <= 0)
            {
                OnPropertyChanged(nameof(DurationText)); // 还原显示
                return;
            }
            var duration = TimeRef.Ms(Math.Round(ms, 3));
            if (Math.Abs(chart.Rulers.ToMs(chart.Duration) - duration.Local) < 0.0005) return;
            _session.Execute(new SetValueCommand<TimeRef>("修改时长", chart, nameof(Chart.Duration), v => chart.Duration = v, chart.Duration, duration));
        }
    }

    public string AudioFileName => _session.Project.Audio?.FileName ?? "(未导入)";
    public string IllustrationFileName => _session.Project.Illustration?.FileName ?? "(未导入)";

    private void Set<T>(string description, T oldValue, T newValue, Action<T> apply)
    {
        if (EqualityComparer<T>.Default.Equals(oldValue, newValue)) return;
        _session.Execute(new SetValueCommand<T>(description, Info, description, apply, oldValue, newValue));
    }
}
