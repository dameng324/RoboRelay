using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using TKCode.Arc;
using ArcButton = TKCode.Arc.Button;

namespace RoboRelay;

internal static class RunLogView
{
    public static Accordion Create(string path)
    {
        var log = new SelectableTextBlock
        {
            FontFamily = new FontFamily("Cascadia Mono,Consolas,Microsoft YaHei UI"),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(4)
        };
        var scroll = new ScrollArea { Content = log, MaxHeight = 360, Label = "Robocopy 日志正文" };
        var back = new ArcButton { Content = "上一页", Variant = ButtonVariant.Secondary, IsEnabled = false, IsVisible = false };
        var forward = new ArcButton { Content = "下一页", Variant = ButtonVariant.Secondary, IsEnabled = false, IsVisible = false };
        var status = new TextBlock { Classes = { "note" }, VerticalAlignment = VerticalAlignment.Center };
        var navigation = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, Children = { back, forward, status }
        };
        var item = new AccordionItem
        {
            Header = "Robocopy 日志", HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel { Spacing = 8, Children = { scroll, navigation } }
        };
        var previous = new Stack<long>();
        long current = 0;
        long? next = null;
        var loaded = false;
        var loading = false;

        async Task Load(long offset)
        {
            if (loading) return;
            loading = true;
            navigation.IsVisible = true;
            back.IsEnabled = forward.IsEnabled = false;
            status.Text = "正在读取日志…";
            try
            {
                var page = await Store.ReadLogPage(path, offset);
                if (offset > current) previous.Push(current);
                if (offset < current) previous.Pop();
                current = offset;
                next = page.Next;
                log.Text = page.Text.Length == 0 ? "日志为空。" : page.Text;
                scroll.Offset = default;
                loaded = true;
                navigation.IsVisible = back.IsVisible = forward.IsVisible = previous.Count > 0 || next.HasValue;
                status.Text = $"第 {previous.Count + 1} 页";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                status.Text = $"无法读取日志。{e.Message}";
            }
            finally
            {
                loading = false;
                back.IsEnabled = previous.Count > 0;
                forward.IsEnabled = next.HasValue;
            }
        }

        item.ExpandedChanged += async (_, _) => { if (item.IsExpanded && !loaded) await Load(0); };
        back.Click += async (_, _) => { if (previous.TryPeek(out var offset)) await Load(offset); };
        forward.Click += async (_, _) => { if (next is long offset) await Load(offset); };
        return new Accordion { ExpandedIndex = -1, Items = { item } };
    }
}
