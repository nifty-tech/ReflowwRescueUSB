#if SCREENSHOT
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;

namespace Refloww.PcAgent.Gui;

/// <summary>Test-only: renders each screen headlessly to PNG (build with -p:Screenshot=true).</summary>
public static class Screenshots
{
    public static int Run(string dir)
    {
        Directory.CreateDirectory(dir);
        AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont().SetupWithoutStarting();

        void Shot(string name, Action<MainWindow> setup)
        {
            var w = new MainWindow(null, null);
            w.Show();
            setup(w);
            Dispatcher.UIThread.RunJobs();
            var frame = w.CaptureRenderedFrame();
            frame?.Save(Path.Combine(dir, name + ".png"));
            w.Close();
            Console.WriteLine("saved " + name);
        }

        Shot("1-connect", w => { w.DemoShop("ace.refloww.app"); w.DemoCode("48"); });
        Shot("2-connect-error", w => { w.DemoShop("ace.refloww.app"); w.DemoCode("482913"); Dispatcher.UIThread.RunJobs(); w.DemoConnectError("Code not found or expired. Generate a new one on the ticket."); });
        var now = DateTime.Now;
        ActivityItem Item(int id, string t, CmdState st, int secsAgo, double dur, bool typed = false, string? err = null)
        {
            var i = new ActivityItem { Id = id, Title = t, Typed = typed, StartedAt = now.AddSeconds(-secsAgo) };
            i.State = st;
            i.Meta = i.StartedAt.ToString("h:mm:ss tt") + " · " + (st == CmdState.Running ? "running" : st == CmdState.Done ? $"done in {dur:F1}s" : st == CmdState.Stopped ? "stopped" : "failed");
            if (err != null) i.Error = err;
            return i;
        }
        Shot("3-connected", w => w.DemoConnected("ace.refloww.app", "Ticket #10423", new[]
        {
            Item(9, "Disk Benchmark", CmdState.Running, 4, 0),
            Item(8, "ipconfig /all", CmdState.Done, 20, 0.8, typed: true),
            Item(7, "RAM Benchmark", CmdState.Done, 32, 9.0),
            Item(6, "CPU Benchmark", CmdState.Done, 55, 21.5),
            Item(5, "Scam / Remote Access Check", CmdState.Done, 61, 3.2),
            Item(4, "SMART Details (smartctl)", CmdState.Failed, 70, 0.4, err: "smartctl.exe not found in tools folder"),
            Item(3, "Crash History (BSOD)", CmdState.Done, 80, 6.1),
            Item(2, "Drive Health", CmdState.Done, 88, 2.4),
            Item(1, "System Specs", CmdState.Done, 95, 4.2),
        }));
        Shot("4-connected-empty-reconnecting", w => w.DemoConnected("ace.refloww.app", "Ticket #10423", Array.Empty<ActivityItem>(), reconnecting: true));
        Shot("5-ended", w => { w.DemoConnected("ace.refloww.app", "Ticket #10423", new[] { Item(1, "System Specs", CmdState.Done, 9, 4.2), Item(2, "Drive Health", CmdState.Done, 5, 2.4) }); w.DemoEnded("The shop ended this session."); });
        return 0;
    }
}
#endif
