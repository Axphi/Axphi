using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit;

namespace Axphi.Input;

/// <summary>
/// 点击输入框以外的地方 (包括空白处) 时让输入框失去焦点。各输入框都在失去焦点时提交, 所以 "点空白处 = 提交"。
/// 面板、文字等不可聚焦的元素本身不会抢焦点, 不处理的话光标会一直留在输入框里闪烁。
/// 对所有窗口 (主窗口和对话框) 生效; 下拉框、菜单等弹出层是单独的顶层, 不受影响。
/// </summary>
public static class ClickAwayUnfocus
{
    public static void Install() =>
        InputElement.PointerPressedEvent.AddClassHandler<Window>(OnPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);

    private static void OnPointerPressed(Window window, PointerPressedEventArgs e)
    {
        var fm = window.FocusManager;
        if (fm?.GetFocusedElement() is not Visual focused) return;
        // 输入区域: 普通文本框, 或代码编辑器 (焦点在内部的 TextArea 上, 滚动条等也算编辑器的一部分)
        var input = focused.GetSelfAndVisualAncestors().FirstOrDefault(v => v is TextBox or TextEditor);
        if (input is null) return;
        if (e.Source is Visual hit && hit.GetSelfAndVisualAncestors().Contains(input)) return;
        fm.Focus(null);
    }
}
