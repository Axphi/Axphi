using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Axphi.Audio;
using Axphi.Core.Audio;
using Axphi.Presentation.Audio;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Editing;
using Axphi.Presentation.Input;
using Axphi.Presentation.Preview;
using Axphi.Presentation.Services;
using Axphi.Presentation.Timeline;
using Axphi.Presentation.ViewModels;
using Axphi.Services;
using Axphi.Views;
using Microsoft.Extensions.DependencyInjection;

namespace Axphi;

public partial class App : Application
{
    /// <summary>命令行参数 (第一个非选项参数视为要打开的工程)。</summary>
    public static string[] StartupArgs { get; set; } = [];

    public static IServiceProvider Services { get; private set; } = null!;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        Services = ConfigureServices();
        Input.ClickAwayUnfocus.Install();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var vm = Services.GetRequiredService<MainWindowViewModel>();
            var window = new MainWindow { DataContext = vm };
            desktop.MainWindow = window;
            desktop.Exit += (_, _) => (Services as IDisposable)?.Dispose();

            if (StartupArgs.FirstOrDefault(a => !a.StartsWith('-') && File.Exists(a)) is { } path)
                window.Opened += async (_, _) => await vm.OpenPathAsync(path);
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>一个进程一个窗口、一个工程 (多开靠多进程), 所以基本都是单例。</summary>
    private static ServiceProvider ConfigureServices()
    {
        var s = new ServiceCollection();
        s.AddSingleton<DocumentSession>();
        s.AddSingleton<CommandRegistry>(_ => new CommandRegistry());
        s.AddSingleton<UserPreferences>(_ => UserPreferences.ForCurrentUser());
        s.AddSingleton<IDialogService, AvaloniaDialogService>();
        s.AddSingleton<IClipboardService, AvaloniaClipboardService>();
        s.AddSingleton<IInstanceLauncher, ProcessInstanceLauncher>();
        s.AddSingleton<MainWindowViewModel>();
        s.AddSingleton<ProjectInfoViewModel>();
        s.AddSingleton<Playhead>();
        // 音频输出: macOS 用 CoreAudio, 其他 (Windows) 用 NAudio / WASAPI; 不支持的系统上引擎照常工作, 只是没有声音
        s.AddSingleton<IAudioEngine>(_ => OperatingSystem.IsMacOS() ? new Axphi.Audio.Mac.CoreAudioEngine() : new NAudioEngine());
        s.AddSingleton<AudioTrack>();
        s.AddSingleton<PlaybackController>(sp => new PlaybackController(
            sp.GetRequiredService<DocumentSession>(), sp.GetRequiredService<Playhead>(),
            sp.GetRequiredService<AudioTrack>(), sp.GetRequiredService<IAudioEngine>(),
            preferences: sp.GetRequiredService<UserPreferences>()));
        s.AddSingleton<TimeGrid>();
        s.AddSingleton<TimelineViewModel>();
        s.AddSingleton<FrameCache>(sp => new FrameCache(sp.GetRequiredService<DocumentSession>()));
        s.AddSingleton<PreviewViewModel>();
        s.AddSingleton<NoteSelection>();
        s.AddSingleton<SelectionService>();
        s.AddSingleton<RulerService>();
        s.AddSingleton<Axphi.Presentation.LineEditor.LineEditorViewModel>();
        s.AddSingleton<Axphi.Presentation.Inspector.NoteInspectorViewModel>();
        s.AddSingleton<ClipboardController>();
        s.AddSingleton<Axphi.Presentation.Easings.EasingFavoritesStore>(_ => new Axphi.Presentation.Easings.EasingFavoritesStore());
        s.AddSingleton<Axphi.Presentation.Easings.EasingPanelViewModel>();
        s.AddSingleton<IUiScheduler, AvaloniaUiScheduler>();
        s.AddSingleton<Axphi.Presentation.Problems.ProblemService>();
        s.AddSingleton<Axphi.Presentation.Problems.ProblemsViewModel>();
        return s.BuildServiceProvider();
    }
}
