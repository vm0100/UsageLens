using System.Runtime.Versioning;
using Avalonia;
using SkiaSharp;
using UsageLens.Desktop.Bootstrap;

[assembly: SupportedOSPlatform("windows")]

namespace UsageLens.Desktop.Windows;

public static class Program
{
    internal const string ActivationEventName = @"Local\UsageLens.Activate";
    private const string SingleInstanceMutexName = @"Local\UsageLens.SingleInstance";

    [STAThread]
    public static void Main(string[] args)
    {
        using var singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var createdNew);
        if (!createdNew)
        {
            if (EventWaitHandle.TryOpenExisting(ActivationEventName, out var activateEvent))
            {
                using (activateEvent)
                {
                    activateEvent.Set();
                }
            }
            return;
        }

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
