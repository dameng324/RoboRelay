using System.Runtime.InteropServices;
using AwAUI;
using AwAUI.Desktop;
using AwAUI.Graphics;
using AwAUI.Imaging;
using AwAUI.Platform;
using AwAUI.Shadcn;
using AwAUI.UI;

namespace RoboRelay;

internal static class Program
{
    internal static Store Storage { get; set; } = null!;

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
                Storage = new Store(root);
                Storage.Recover();
                return AwAppBuilder.Create().UseShadcnTheme().Run<RoboRelayApplication>(args);
            }
        }
        catch (Exception e)
        {
            MessageBoxW(0, e.Message, "RoboRelay 启动失败", 0x10);
            return 1;
        }
    }
}

internal sealed class RoboRelayApplication : Application
{
    public override void Initialize() { }

    public override void OnFrameworkInitializationCompleted()
    {
        if (Lifetime is not DesktopApplicationLifetime desktop) return;
        var page = new MainPage(Program.Storage);
        var window = new Window(new WindowOptions
        {
            Title = "RoboRelay",
            Size = new Size(1180, 840),
            Icon = LoadWindowIcon(),
            Decorations = WindowDecorations.ExtendClientArea,
            CornerPreference = WindowCornerPreference.Round,
        }) { Content = page };
        page.AttachWindow(window);
        desktop.MainWindow = window;
    }

    private static Bitmap? LoadWindowIcon()
    {
        try
        {
            using var stream = typeof(RoboRelayApplication).Assembly.GetManifestResourceStream("RoboRelay.ico");
            if (stream is null) return null;
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            var bytes = ms.ToArray();
            return IcoCodec.Decode(bytes);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
