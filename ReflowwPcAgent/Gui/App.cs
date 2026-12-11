using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace Refloww.PcAgent.Gui;

public sealed class App : Application
{
    public static string? StartShop;
    public static string? StartCode;
    /// <summary>True on the Rescue USB (Windows PE): full-screen window with network status and power buttons.</summary>
    public static bool Rescue;

    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Light;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow(StartShop, StartCode);
        base.OnFrameworkInitializationCompleted();
    }
}
