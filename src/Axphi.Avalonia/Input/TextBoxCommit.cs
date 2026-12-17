using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Axphi.Input;

/// <summary>
/// 失去焦点才提交的输入框 (UpdateSourceTrigger=LostFocus) 的按键习惯: 回车提交并移开焦点, Esc 撤回这次输入并移开焦点。
/// 用法: <c>&lt;TextBox input:TextBoxCommit.OnEnter="True" Text="{Binding X, UpdateSourceTrigger=LostFocus}" /&gt;</c>。
/// 按键标记为已处理, 不会再触发窗口上的快捷键 (例如回车 = 重命名图层)。
/// </summary>
public static class TextBoxCommit
{
    public static readonly AttachedProperty<bool> OnEnterProperty =
        AvaloniaProperty.RegisterAttached<TextBox, bool>("OnEnter", typeof(TextBoxCommit));

    static TextBoxCommit()
    {
        OnEnterProperty.Changed.AddClassHandler<TextBox>((box, e) =>
        {
            box.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown);
            if (e.NewValue is true) box.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Bubble);
        });
    }

    public static bool GetOnEnter(TextBox box) => box.GetValue(OnEnterProperty);

    public static void SetOnEnter(TextBox box, bool value) => box.SetValue(OnEnterProperty, value);

    private static void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not TextBox box || e.Handled || e.KeyModifiers != KeyModifiers.None) return;
        var binding = BindingOperations.GetBindingExpressionBase(box, TextBox.TextProperty);
        switch (e.Key)
        {
            case Key.Enter when !box.AcceptsReturn:
                binding?.UpdateSource();
                break;
            case Key.Escape:
                binding?.UpdateTarget();
                break;
            default:
                return;
        }
        e.Handled = true;
        TopLevel.GetTopLevel(box)?.FocusManager?.Focus(null);
    }
}
