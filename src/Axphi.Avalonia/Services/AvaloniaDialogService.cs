using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Axphi.Core.IO;
using Axphi.Presentation.Input;
using Axphi.Presentation.Services;
using Axphi.Presentation.ViewModels;
using Axphi.Views.Dialogs;

namespace Axphi.Services;

public sealed class AvaloniaDialogService : IDialogService
{
    private static readonly FilePickerFileType ProjectType = new("Axphi 工程") { Patterns = ["*" + AxpFile.Extension] };
    private static readonly FilePickerFileType AudioType = new("音频") { Patterns = ["*.ogg", "*.mp3", "*.wav", "*.flac"] };
    private static readonly FilePickerFileType OfficialChartType = new("官谱 JSON") { Patterns = ["*.json"] };
    private static readonly FilePickerFileType ImageType = new("图片") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp"] };

    /// <summary>对话框的所有者: 当前激活的窗口 (例如从设置对话框里打开快捷键设置), 没有时用主窗口。</summary>
    private static Window Owner
    {
        get
        {
            var desktop = Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
            return desktop?.Windows.LastOrDefault(w => w.IsActive) ?? desktop?.MainWindow
                ?? throw new InvalidOperationException("主窗口尚未创建。");
        }
    }

    public Task<string?> PickProjectToOpenAsync() => PickOne("打开工程", ProjectType);
    public Task<string?> PickAudioAsync() => PickOne("导入音频", AudioType);
    public Task<string?> PickImageAsync() => PickOne("导入曲绘", ImageType);

    public Task<string?> PickImportFileAsync(string title, string typeName, IReadOnlyList<string> patterns) =>
        PickOne(title, new FilePickerFileType(typeName) { Patterns = [.. patterns] });

    public async Task<string?> PickExportPathAsync(string title, string suggestedName, string typeName, IReadOnlyList<string> patterns)
    {
        var file = await Owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            DefaultExtension = patterns.Count > 0 ? patterns[0].TrimStart('*', '.') : null,
            FileTypeChoices = patterns.Select(p => new FilePickerFileType($"{typeName} ({p})") { Patterns = [p] }).ToList(),
            ShowOverwritePrompt = true,
        });
        return file?.TryGetLocalPath();
    }

    public async Task<string?> PickProjectSavePathAsync(string suggestedName)
    {
        var file = await Owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "保存工程",
            SuggestedFileName = suggestedName,
            DefaultExtension = AxpFile.Extension.TrimStart('.'),
            FileTypeChoices = [ProjectType],
            ShowOverwritePrompt = true,
        });
        return file?.TryGetLocalPath();
    }

    public async Task<string?> PickOfficialChartSavePathAsync(string suggestedName)
    {
        var file = await Owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "导出官谱",
            SuggestedFileName = suggestedName,
            DefaultExtension = "json",
            FileTypeChoices = [OfficialChartType],
            ShowOverwritePrompt = true,
        });
        return file?.TryGetLocalPath();
    }

    public async Task<UnsavedChangesChoice> AskSaveChangesAsync(string documentName)
    {
        int r = await MessageDialog.ShowAsync(Owner, "Axphi", $"是否保存对 “{documentName}” 的修改?", ["保存", "不保存", "取消"]);
        return r switch
        {
            0 => UnsavedChangesChoice.Save,
            1 => UnsavedChangesChoice.Discard,
            _ => UnsavedChangesChoice.Cancel,
        };
    }

    public Task ShowErrorAsync(string title, string message) =>
        MessageDialog.ShowAsync(Owner, title, message, ["确定"]);

    public Task<bool> ShowKeybindingsAsync(KeybindingsViewModel viewModel) =>
        new KeybindingsDialog(viewModel).ShowDialog<bool>(Owner);

    public Task ShowSettingsAsync(SettingsViewModel viewModel) =>
        new SettingsDialog(viewModel).ShowDialog(Owner);

    public Task ShowMessageAsync(string title, string message) =>
        MessageDialog.ShowAsync(Owner, title, message, ["确定"]);

    public Task<bool> ShowOfficialImportOptionsAsync(OfficialImportOptionsViewModel viewModel) =>
        new OfficialImportDialog(viewModel).ShowDialog<bool>(Owner);

    public Task<bool> ShowBpmAnalysisAsync(BpmAnalysisViewModel viewModel) =>
        new BpmAnalysisDialog(viewModel).ShowDialog<bool>(Owner);

    public IProgressDialog ShowProgress(string title) => ProgressDialog.Show(Owner, title);

    private static async Task<string?> PickOne(string title, FilePickerFileType type)
    {
        var files = await Owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = [type],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }
}
