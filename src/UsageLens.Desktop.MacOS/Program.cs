using Avalonia;
using SkiaSharp;
using UsageLens.Desktop.Bootstrap;

namespace UsageLens.Desktop.MacOS;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // 限制 Skia CPU 资源/字形缓存上限，避免关窗后残留几十 MB 原生字形与纹理缓存
        SKGraphics.SetResourceCacheTotalByteLimit(4 * 1024 * 1024);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseAvaloniaNative()
            .UseSkia()
            .UseHarfBuzz()
            .ConfigureUsageLens(static () => new MacPlatformShell());
}
