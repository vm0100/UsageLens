using Avalonia.Markup.Xaml;
using Avalonia.Styling;

namespace UsageLens.Desktop.Windows;

public sealed partial class WindowsTrayMenuStyles : Styles
{
    public WindowsTrayMenuStyles()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
