// Refloww PC Agent — connects a customer PC to a Refloww ticket for remote diagnostics.
//
// Default: GUI (Avalonia). `--cli` runs the console version.
// On the Rescue USB (Windows PE) the same GUI starts full-screen in Rescue mode with software rendering;
// if it cannot start there the exe exits 3 and startnet.cmd falls back to the simple launcher / console.
// `--shop host` and `--code 123456` prefill / auto-connect in either mode.

using System.Runtime.InteropServices;
using Avalonia;

namespace Refloww.PcAgent;

public static class AgentInfo
{
    public const string Version = "1.3.0";
}

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        string? shop = Arg(args, "--shop"), code = Arg(args, "--code");
        if (args.Any(a => a.Equals("--cli", StringComparison.OrdinalIgnoreCase)))
        {
            ConsoleHost.Ensure(); // this is a GUI-subsystem exe: borrow the parent's console (or open one) so the prompts are visible
            return Cli.Run(shop, code).GetAwaiter().GetResult();
        }
        bool rescue = AgentConfig.Load().Env == "winpe";

#if SCREENSHOT
        if (args.Length > 1 && args[0] == "--screenshot") return Gui.Screenshots.Run(args[1]);
#endif
        Gui.App.StartShop = shop; Gui.App.StartCode = code; Gui.App.Rescue = rescue;
        if (!rescue) return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        try { return BuildAvaloniaApp(true).StartWithClassicDesktopLifetime(args); }
        catch (Exception ex)
        {
            // Windows PE is missing pieces of the desktop stack on some builds - leave a note and let startnet.cmd fall back
            try { File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "gui-error.log"), DateTime.Now + "\r\n" + ex); } catch { }
            return 3;
        }
    }

    public static AppBuilder BuildAvaloniaApp() => BuildAvaloniaApp(false);

    public static AppBuilder BuildAvaloniaApp(bool rescue)
    {
        var b = AppBuilder.Configure<Gui.App>().UsePlatformDetect().WithInterFont().LogToTrace();
        // PE has no DWM / GPU drivers: plain software rendering into a normal window surface
        if (rescue) b = b.With(new Win32PlatformOptions { RenderingMode = new[] { Win32RenderingMode.Software }, CompositionMode = new[] { Win32CompositionMode.RedirectionSurface } });
        return b;
    }

    static string? Arg(string[] a, string n)
    {
        for (int i = 0; i < a.Length - 1; i++) if (a[i].Equals(n, StringComparison.OrdinalIgnoreCase)) return a[i + 1];
        return null;
    }
}

/// <summary>Console for --cli when the exe was started without one (it is built as a windowed app).</summary>
static class ConsoleHost
{
    [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);
    [DllImport("kernel32.dll")] static extern bool AllocConsole();
    [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int n);
    [DllImport("kernel32.dll")] static extern int GetFileType(IntPtr h);

    public static void Ensure()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var h = GetStdHandle(-11);
            if (h != IntPtr.Zero && h != new IntPtr(-1) && GetFileType(h) != 0) return; // already a console, or output is redirected to a file/pipe
            if (!AttachConsole(-1)) AllocConsole();
        }
        catch { }
    }
}
