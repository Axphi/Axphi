using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Axphi.Views.Dialogs;

/// <summary>简单的消息框: 一段文字 + 若干按钮, 返回按下的按钮下标 (关闭窗口返回 -1)。</summary>
public sealed class MessageDialog : Window
{
    private int _result = -1;

    private MessageDialog(string title, string message, IReadOnlyList<string> buttons, int defaultButton)
    {
        Title = title;
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        MinWidth = 320;
        MaxWidth = 560;

        var buttonPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
        };
        for (int i = 0; i < buttons.Count; i++)
        {
            int index = i;
            var b = new Button { Content = buttons[i], MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
            if (i == defaultButton) b.Classes.Add("accent");
            b.Click += (_, _) => { _result = index; Close(); };
            buttonPanel.Children.Add(b);
        }

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 20,
            Children =
            {
                new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                buttonPanel,
            },
        };
    }

    public static async Task<int> ShowAsync(Window owner, string title, string message, IReadOnlyList<string> buttons, int defaultButton = 0)
    {
        var dialog = new MessageDialog(title, message, buttons, defaultButton);
        await dialog.ShowDialog(owner);
        return dialog._result;
    }
}
