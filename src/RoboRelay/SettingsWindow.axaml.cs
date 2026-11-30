using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace RoboRelay;

public partial class SettingsWindow : Window
{
    private readonly Store store;
    private ReleasePackage? available;
    private bool downloading;

    public SettingsWindow() : this(App.Storage) { }

    internal SettingsWindow(Store store)
    {
        this.store = store;
        InitializeComponent();
        VersionText.Text = $"RoboRelay  {Updater.Current}";
        try { Endpoint.Text = Bark.Reveal(store.Settings.ProtectedBarkUrl); }
        catch (Exception) { Feedback.Text = "无法解密已保存的设备地址，请重新输入。"; }
        Closing += (_, e) => { if (downloading) e.Cancel = true; };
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
                downloading = true;
                Feedback.Text = "正在下载安装包并校验 SHA-256…";
                var file = await Updater.Download(available, Path.Combine(store.Root, "updates"));
                downloading = false;
                Close(file);
            }
        }
        catch (Exception ex) { Feedback.Text = $"更新失败。{ex.Message}"; }
        finally { downloading = false; UpdateButton.IsEnabled = true; }
    }

    private void OpenClick(object? sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(store.Root) { UseShellExecute = true }); }
        catch (Exception ex) { Feedback.Text = ex.Message; }
    }
}
