using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Axphi.Presentation.Services;

namespace Axphi.Services;

/// <summary>用主窗口 (TopLevel) 的剪贴板读写文本。</summary>
public sealed class AvaloniaClipboardService : IClipboardService
{
    private static IClipboard? Clipboard =>
        ((Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow)?.Clipboard;

    public async Task<string?> GetTextAsync()
    {
        if (Clipboard is not { } clipboard) return null;
        try
        {
            return await clipboard.TryGetTextAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null; // 剪贴板被别的程序占用等, 当作没有内容
        }
    }

    public async Task<bool> SetTextAsync(string text)
    {
        if (Clipboard is not { } clipboard) return false;
        try
        {
            await clipboard.SetTextAsync(text);
            // 让数据在本进程退出后仍留在剪贴板里 (只有 Windows 需要)
            await clipboard.FlushAsync();
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }
}
