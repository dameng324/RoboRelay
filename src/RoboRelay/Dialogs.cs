using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using TKCode.Arc;
using ArcButton = TKCode.Arc.Button;

namespace RoboRelay;

internal static class Dialogs
{
    public static Task<bool> Confirm(Window owner, string title, string detail, string action)
    {
        var dialog = new Window { Title = title, Width = 410, SizeToContent = SizeToContent.Height,
            CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        var panel = new StackPanel { Margin = new Thickness(24), Spacing = 16 };
        panel.Children.Add(new TextBlock { Text = title, Classes = { "section" } });
        panel.Children.Add(new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new ArcButton { Content = "取消", Variant = ButtonVariant.Secondary, IsCancel = true };
        var confirm = new ArcButton { Content = action };
        cancel.Click += (_, _) => dialog.Close(false);
        confirm.Click += (_, _) => dialog.Close(true);
        actions.Children.Add(cancel); actions.Children.Add(confirm);
        panel.Children.Add(actions);
        dialog.Content = panel;
        return dialog.ShowDialog<bool>(owner);
    }
}
