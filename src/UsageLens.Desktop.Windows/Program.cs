using Avalonia;
using SkiaSharp;
using UsageLens.Desktop.Bootstrap;

namespace UsageLens.Desktop.Windows;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        SKGraphics.SetResourceCacheTotalByteLimit(4 * 1024 * 1024);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseWin32()
            .UseSkia()
            .UseHarfBuzz()
            .ConfigureUsageLens(static () => new WindowsPlatformShell());
}
