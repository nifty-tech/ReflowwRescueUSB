// Refloww PC Agent — connects a customer PC to a Refloww ticket for remote diagnostics.
//
// Default: GUI (Avalonia). `--cli` runs the console version.
// `--shop host` and `--code 123456` prefill / auto-connect in either mode.

using Avalonia;

namespace Refloww.PcAgent;

public static class AgentInfo
{
    public const string Version = "1.2.0";
}

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        string? shop = Arg(args, "--shop"), code = Arg(args, "--code");
        if (args.Any(a => a.Equals("--cli", StringComparison.OrdinalIgnoreCase)))
            return Cli.Run(shop, code).GetAwaiter().GetResult();

#if SCREENSHOT
        if (args.Length > 1 && args[0] == "--screenshot") return Gui.Screenshots.Run(args[1]);
#endif
        Gui.App.StartShop = shop; Gui.App.StartCode = code;
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<Gui.App>().UsePlatformDetect().WithInterFont().LogToTrace();

    static string? Arg(string[] a, string n)
    {
        for (int i = 0; i < a.Length - 1; i++) if (a[i].Equals(n, StringComparison.OrdinalIgnoreCase)) return a[i + 1];
        return null;
    }
}
