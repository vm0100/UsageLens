using AtomUI;
using AtomUI.Controls;
using AtomUI.DesignLanguages.AntDesign;
using AtomUI.Desktop.Controls;
using AtomUI.Desktop.Controls.Themes.AntDesign;
using AtomUI.Localization;
using AtomUI.Theme;
using AtomUI.Theme.Configuration;
using AtomUI.Theme.DesignTokens;
using AtomUI.Theme.Languages;
using Avalonia;
using Avalonia.Media;
using Microsoft.Extensions.DependencyInjection;
using ReactiveUI.Avalonia.Splat;
using UsageLens.Core.Bootstrap;
using UsageLens.Desktop.Platform;

namespace UsageLens.Desktop.Bootstrap;

public static class AppStartup
{
    public static AppBuilder ConfigureUsageLens(
        this AppBuilder builder,
        Func<IPlatformShell> platformShellFactory)
    {
        return builder
            .With(BuildFontManagerOptions())
            .UseAtomUI(static atom =>
            {
                atom.UseLanguages(LanguageTags.ZhCN, [LanguageTags.ZhCN]);
                atom.UseDesktopControls();
                atom.UseAntDesign(static language => language.AddDesktopControls());
                atom.WithInitialTheme(
                    AntDesignThemes.DaybreakBlue,
                    new ThemeConfigBuilder()
                        .WithAppearance(ThemeAppearance.Light)
                        .WithDensity(DesignDensity.Default)
                        .WithToken(nameof(DesignToken.BorderRadiusLG), "8")
                        .Build());
            })
            .UseReactiveUIWithMicrosoftDependencyResolver(
                services => services
                    .AddUsageLensCore()
                    .AddUsageLensDesktop()
                    .AddSingleton<IPlatformShell>(_ => platformShellFactory()),
                static sp => App.Services = sp!);
    }

    private static FontManagerOptions BuildFontManagerOptions()
    {
        if (OperatingSystem.IsWindows())
        {
            return new FontManagerOptions
            {
                DefaultFamilyName = "Microsoft YaHei UI",
                FontFallbacks =
                [
                    new FontFallback { FontFamily = new FontFamily("Microsoft YaHei UI") },
                    new FontFallback { FontFamily = new FontFamily("Segoe UI") }
                ]
            };
        }

        return new FontManagerOptions
        {
            DefaultFamilyName = "PingFang SC",
            FontFallbacks =
            [
                new FontFallback { FontFamily = new FontFamily("PingFang SC") },
                new FontFallback { FontFamily = new FontFamily("SF Pro Text") }
            ]
        };
    }
}
