using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace RoboRelay;

public partial class SettingsView : UserControl
{
    private readonly Store store;
    private ReleasePackage? available;
    internal bool IsDownloading { get; private set; }
    internal event Action<string>? InstallerReady;

    public SettingsView() : this(App.Storage) { }

    internal SettingsView(Store store)
    {
        this.store = store;
        InitializeComponent();
        VersionText.Text = $"RoboRelay  {Updater.Current}";
        try { Endpoint.Text = Bark.Reveal(store.Settings.ProtectedBarkUrl); }
        catch (Exception) { Feedback.Text = "无法解密已保存的设备地址，请重新输入。"; }
    }

    private void SaveClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            store.SaveSettings(store.Settings with { ProtectedBarkUrl = Bark.Protect(Endpoint.Text ?? "") });
            Feedback.Text = "已保存通知设置";
        }
        catch (Exception ex) { Feedback.Text = ex.Message; }
    }

    private async void TestClick(object? sender, RoutedEventArgs e)
    {
        TestButton.IsEnabled = false;
        try
        {
            var value = Bark.Protect(Endpoint.Text ?? "");
            if (value.Length == 0) throw new ArgumentException("请先输入 Bark 设备地址。");
            await Bark.Send(value, "RoboRelay", "测试通知");
            Feedback.Text = "Bark 已接收测试通知";
        }
        catch (ArgumentException ex) { Feedback.Text = ex.Message; }
        catch (Exception) { Feedback.Text = "测试通知发送失败，请检查设备地址和网络。"; }
        finally { TestButton.IsEnabled = true; }
    }

    private async void UpdateClick(object? sender, RoutedEventArgs e)
    {
        UpdateButton.IsEnabled = false;
        try
        {
            if (available == null)
            {
                Feedback.Text = "正在检查 GitHub Releases…";
                available = await Updater.Check();
                Feedback.Text = available == null ? "当前已是最新版本。" : $"发现新版本 {available.Version}，安装包 {available.Bytes / 1048576d:0.0} MiB。";
                if (available != null) UpdateButton.Content = "下载并安装更新";
            }
            else
            {
                IsDownloading = true;
                Feedback.Text = "正在下载安装包并校验 SHA-256…";
                var file = await Updater.Download(available, Path.Combine(store.Root, "updates"));
                IsDownloading = false;
                InstallerReady?.Invoke(file);
            }
        }
        catch (Exception ex) { Feedback.Text = $"更新失败。{ex.Message}"; }
        finally { IsDownloading = false; UpdateButton.IsEnabled = true; }
    }

    private void OpenClick(object? sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(store.Root) { UseShellExecute = true }); }
        catch (Exception ex) { Feedback.Text = ex.Message; }
    }
}
