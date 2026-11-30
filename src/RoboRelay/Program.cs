using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using TKCode.Arc;
using TKCode.Arc.Localization;

namespace RoboRelay;

internal static class Program
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr owner, string body, string title, uint flags);

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RoboRelay");
            if (args is ["--data-dir", var directory] && Path.IsPathFullyQualified(directory))
                root = Path.GetFullPath(directory);
            else if (args.Length != 0)
                throw new ArgumentException("用法：RoboRelay.exe [--data-dir 绝对路径]");
            Directory.CreateDirectory(root);
            FileStream instance;
            try { instance = new FileStream(Path.Combine(root, "instance.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex) when ((ex.HResult & 0xffff) == 32)
            {
                MessageBoxW(0, "RoboRelay 已在运行，请切换到已打开的窗口。", "RoboRelay", 0x40);
                return 0;
            }
            using (instance)
            using (var marker = new Mutex(false, @"Local\RoboRelay.Desktop"))
            {
                App.Storage = new Store(root);
                App.Storage.Recover();
                return AppBuilder.Configure<App>().UsePlatformDetect()
                    .UseArc(arc => arc.UseArcControls().UseLanguages(LanguageTags.ZhCN, [LanguageTags.ZhCN])
                        .WithTheme(theme => theme.Appearance(ArcAppearance.System).Accent(ArcAccentPreset.Green)))
                    .StartWithClassicDesktopLifetime(args);
            }
        }
        catch (Exception e)
        {
            MessageBoxW(0, e.Message, "RoboRelay 启动失败", 0x10);
            return 1;
        }
    }
}

public sealed partial class App : Application
{
    internal static Store Storage { get; set; } = null!;
    public override void Initialize() => AvaloniaXamlLoader.Load(this);
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow(Storage);
        base.OnFrameworkInitializationCompleted();
    }
}
