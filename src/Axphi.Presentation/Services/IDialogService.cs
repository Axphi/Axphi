using Axphi.Core.IO;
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

    /// <summary>选择要导入的文件。<paramref name="patterns"/> 形如 <c>*.pez</c>。</summary>
    Task<string?> PickImportFileAsync(string title, string typeName, IReadOnlyList<string> patterns);

    /// <summary>选择导出路径。每个 <paramref name="patterns"/> 是一种可选的文件类型, 第一个为默认。</summary>
    Task<string?> PickExportPathAsync(string title, string suggestedName, string typeName, IReadOnlyList<string> patterns);

    Task<UnsavedChangesChoice> AskSaveChangesAsync(string documentName);
    Task ShowErrorAsync(string title, string message);

    /// <summary>普通提示 (例如导入结果)。</summary>
    Task ShowMessageAsync(string title, string message);

    /// <summary>显示快捷键设置对话框 (在 <paramref name="viewModel"/> 的草稿上编辑)。点确定返回 true, 取消或关闭返回 false。</summary>
    Task<bool> ShowKeybindingsAsync(KeybindingsViewModel viewModel);

    /// <summary>显示设置对话框 (修改即时生效, 关闭后返回)。</summary>
    Task ShowSettingsAsync(SettingsViewModel viewModel);

    /// <summary>导入官谱前的选项 (父子关系、误差、合并斜坡)。点导入返回 true (选择在 <paramref name="viewModel"/> 里), 取消或关闭返回 false。</summary>
    Task<bool> ShowOfficialImportOptionsAsync(OfficialImportOptionsViewModel viewModel);

    /// <summary>BPM 分析的结果 (选一种建议)。点应用返回 true (选择在 <paramref name="viewModel"/> 里), 取消或关闭返回 false。</summary>
    Task<bool> ShowBpmAnalysisAsync(BpmAnalysisViewModel viewModel);

    /// <summary>
    /// 为耗时操作显示进度弹窗 (不等待, 操作期间挡住主窗口)。很快完成的操作不会闪出弹窗。
    /// 用完 Dispose 关闭; 用户点取消或关窗时 <see cref="IProgressDialog.CancellationToken"/> 被取消。
    /// </summary>
    IProgressDialog ShowProgress(string title);
}

/// <summary>进度弹窗。<see cref="IProgress{T}.Report"/> 可从任意线程调用。</summary>
public interface IProgressDialog : IProgress<ImportProgress>, IDisposable
{
    CancellationToken CancellationToken { get; }
}

/// <summary>启动新的 Axphi 进程 (多开)。</summary>
public interface IInstanceLauncher
{
    void LaunchNewInstance(string? projectPath = null);
}
