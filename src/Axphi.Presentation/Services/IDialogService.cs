using Axphi.Presentation.Input;
using Axphi.Presentation.ViewModels;

namespace Axphi.Presentation.Services;

public enum UnsavedChangesChoice
{
    Save,
    Discard,
    Cancel,
}

/// <summary>对话框与文件选择。由各 UI 框架实现。</summary>
public interface IDialogService
{
    Task<string?> PickProjectToOpenAsync();
    Task<string?> PickProjectSavePathAsync(string suggestedName);

    /// <summary>导出官谱 (JSON) 的保存位置。</summary>
    Task<string?> PickOfficialChartSavePathAsync(string suggestedName);
    Task<string?> PickAudioAsync();
    Task<string?> PickImageAsync();

    Task<UnsavedChangesChoice> AskSaveChangesAsync(string documentName);
    Task ShowErrorAsync(string title, string message);

    /// <summary>显示快捷键设置对话框 (在 <paramref name="viewModel"/> 的草稿上编辑)。点确定返回 true, 取消或关闭返回 false。</summary>
    Task<bool> ShowKeybindingsAsync(KeybindingsViewModel viewModel);

    /// <summary>显示设置对话框 (修改即时生效, 关闭后返回)。</summary>
    Task ShowSettingsAsync(SettingsViewModel viewModel);
}

/// <summary>启动新的 Axphi 进程 (多开)。</summary>
public interface IInstanceLauncher
{
    void LaunchNewInstance(string? projectPath = null);
}
