using System.Text;

namespace Refloww.PcAgent;

/// <summary>Console mode: ReflowwPcAgent --cli [--shop host] [--code 123456]. Used for scripting/testing.</summary>
public static class Cli
{
    static readonly object L = new();
    static void W(ConsoleColor c, string s) { lock (L) { var o = Console.ForegroundColor; Console.ForegroundColor = c; Console.WriteLine(s); Console.ForegroundColor = o; } }
    static string T => DateTime.Now.ToString("HH:mm:ss");

    public static async Task<int> Run(string? shopArg, string? codeArg)
    {
        try { Console.OutputEncoding = Encoding.UTF8; } catch { }
        var quit = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; quit.Cancel(); };

        Ui.Line += (k, s) => W(k switch { LogKind.Ok => ConsoleColor.Green, LogKind.Warn => ConsoleColor.Yellow, LogKind.Dim => ConsoleColor.DarkGray, _ => ConsoleColor.Gray },
                              (k == LogKind.Ok ? "  ✓ " : k == LogKind.Warn ? "  ! " : "  ") + s);
        Ui.CommandStarted += (id, text, typed, cwd) => W(ConsoleColor.White, $"  [{T}] ▶ {(typed ? $"PS {cwd}> " : "")}{text}");
        Ui.CommandFinished += (id, st, secs, err) => W(st == CmdState.Done ? ConsoleColor.DarkGreen : ConsoleColor.DarkYellow,
            $"  [{T}]   {st switch { CmdState.Done => $"done ({secs:F1}s)", CmdState.Stopped => "stopped", _ => "failed: " + err }}");
        Ui.ConnectionChanged += (ok, err) => { if (ok) Ui.Ok("Reconnected."); else Ui.Warn($"Connection problem ({err}) - retrying..."); };

        W(ConsoleColor.Cyan, $"\n  Refloww PC Agent v{AgentInfo.Version} (console mode)\n");
        if (!Sys.IsAdmin()) Ui.Warn("Not running as administrator - some tests will be limited.");

        var cfg = AgentConfig.Load();
        string shop = shopArg ?? "";
        while (true)
        {
            // rf-pcdiag-v4 — the code comes first; with no shop given, the root domain tells us which shop owns it
            string code = codeArg ?? ""; codeArg = null;
            if (code == "")
            {
                Console.Write("  Pairing code (6 digits from the ticket): ");
                var l = Console.ReadLine(); if (l == null || quit.IsCancellationRequested) return 0;
                code = l;
            }
            if (shop == "" && !string.IsNullOrEmpty(cfg.Shop) && shopArg == null) shop = cfg.Shop;
            if (shop == "")
            {
                Console.Write("  Finding your shop... ");
                string? found = null;
                try { found = await Connector.Resolve(code, quit.Token); } catch (OperationCanceledException) { return 0; }
                if (found != null) { shop = found; Console.WriteLine(Connector.Display(found)); }
                else
                {
                    Console.WriteLine("not found.");
                    Console.Write("  Shop address (e.g. yourshop.refloww.app): ");
                    var l = Console.ReadLine(); if (l == null || quit.IsCancellationRequested) return 0;
                    shop = l.Trim();
                }
            }
            PairResult r;
            try { r = await Connector.Pair(shop, code, quit.Token); } catch (OperationCanceledException) { return 0; }
            if (r.Ok)
            {
                Ui.Ok($"Connected to {Connector.Display(r.Shop)}{(r.Ticket != "" ? " · " + r.Ticket : "")}");
                Ui.Dim("  Leave this window open. Press Ctrl+C to disconnect.\n");
                var session = new Session(r.Api!, quit);
                await session.Run();
                Ui.Info(session.EndReason);
                return 0;
            }
            Ui.Warn(r.Error ?? "Pairing failed.");
            shop = ""; cfg.Shop = null; // rf-pcdiag-v4 — next attempt resolves again from the new code
        }
    }
}
