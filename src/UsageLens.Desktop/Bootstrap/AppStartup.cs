using AtomUI;
using AtomUI.DesignLanguages.AntDesign;
using AtomUI.Desktop.Controls;
using AtomUI.Desktop.Controls.Themes.AntDesign;
using AtomUI.Localization;
using AtomUI.Theme;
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
                atom.WithInitialTheme(AntDesignThemes.DaybreakBlue, UsageLensThemes.DefaultTheme);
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
                DefaultFamilyName = UsageLensThemes.UiFontFamilyName,
                FontFallbacks =
                [
                    new FontFallback { FontFamily = new FontFamily(UsageLensThemes.UiFontFamilyName) },
                    new FontFallback { FontFamily = new FontFamily("Segoe UI") }
                ]
            };
        }

        return new FontManagerOptions
        {
            DefaultFamilyName = UsageLensThemes.UiFontFamilyName,
            FontFallbacks =
            [
                new FontFallback { FontFamily = new FontFamily(UsageLensThemes.UiFontFamilyName) }
            ]
        };
    }
}
