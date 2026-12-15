namespace Axphi.Presentation.Services;

/// <summary>系统剪贴板 (文本)。由各 UI 框架实现。复制粘贴的数据是 JSON 文本, 所以能在多开的进程之间传递。</summary>
public interface IClipboardService
{
    /// <summary>读取剪贴板里的文本; 没有文本或读取失败时返回 null。</summary>
    Task<string?> GetTextAsync();

    /// <summary>把文本放进剪贴板。返回是否成功 (剪贴板被其他程序占用时可能失败)。</summary>
    Task<bool> SetTextAsync(string text);
}
