using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace Refloww.PcAgent;

// ─────────────────────────────────────────────────────────────────────────
public sealed class Session
{
    readonly Api _api;
    readonly CancellationTokenSource _quit;
    readonly OutputBus _bus;
    readonly System.Threading.Channels.Channel<Cmd> _libQueue = System.Threading.Channels.Channel.CreateUnbounded<Cmd>();
    readonly System.Collections.Concurrent.ConcurrentDictionary<int, CancellationTokenSource> _running = new();
    readonly object _cwdLock = new();
    string _cwd = Environment.SystemDirectory;

    public string EndReason { get; private set; } = "Disconnected.";
    public Session(Api api, CancellationTokenSource quit) { _api = api; _quit = quit; _bus = new OutputBus(api); }

    public async Task<int> Run()
    {
        var busTask = _bus.RunAsync(_quit.Token);
        var libTask = LibraryWorker();
        int failures = 0;
        bool closedByShop = false;

        while (!_quit.IsCancellationRequested)
        {
            JsonNode? r;
            try { r = await _api.Poll(_quit.Token); if (failures > 0) Ui.Connection(true, null); failures = 0; }
            catch (OperationCanceledException) { break; }
            catch (UnauthorizedAccessException) { EndReason = "The shop ended this session."; closedByShop = true; break; }
            catch (Exception ex)
            {
                failures++;
                if (failures == 1) Ui.Connection(false, ex.Message);
                if (failures % 10 == 0) Ui.Warn($"Still reconnecting ({ex.Message})...");
                try { await Task.Delay(Math.Min(10000, 1000 * failures), _quit.Token); } catch { break; }
                continue;
            }
            if (r?["closed"]?.GetValue<bool>() == true) { EndReason = "The shop ended this session."; closedByShop = true; break; }

            foreach (var id in r?["cancel"]?.AsArray() ?? new JsonArray())
                if (id != null && _running.TryGetValue(id.GetValue<int>(), out var cts)) { cts.Cancel(); }

            foreach (var n in r?["commands"]?.AsArray() ?? new JsonArray())
            {
                if (n == null) continue;
                var c = Cmd.From(n);
                if (c.Mode == "ps-free") _ = Task.Run(() => Execute(c));
                else await _libQueue.Writer.WriteAsync(c);
            }
        }

        // Shut down: stop running work, tell the server, flush output
        foreach (var cts in _running.Values) { try { cts.Cancel(); } catch { } }
        _libQueue.Writer.TryComplete();
        try { await Task.WhenAny(libTask, Task.Delay(3000)); } catch { }
        await _bus.DrainAsync(TimeSpan.FromSeconds(4));
        if (!closedByShop) { try { await _api.Post("bye", new JsonObject(), CancellationToken.None, TimeSpan.FromSeconds(5)); } catch { } }
        _quit.Cancel();
        try { await busTask; } catch { }
        return 0;
    }

    async Task LibraryWorker()
    {
        try { await foreach (var c in _libQueue.Reader.ReadAllAsync()) await Execute(c); }
        catch { }
    }

    async Task Execute(Cmd c)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_quit.Token);
        cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(10, c.Timeout)));
        _running[c.Id] = cts;
        var sw = Stopwatch.StartNew();
        _bus.Start(c.Id);
        Ui.Started(c.Id, c.Mode == "ps-free" ? c.Command ?? "" : c.Label, c.Mode == "ps-free", CurrentCwd());

        var res = new CmdResult();
        try
        {
            switch (c.Mode)
            {
                case "ps":
                    res = await PsRunner.Run(c.Script!, null, c.Id, _bus, cts.Token);
                    break;
                case "ps-free":
                    res = await PsRunner.RunFree(c.Command!, CurrentCwd(), c.Id, _bus, cts.Token);
                    if (res.Cwd != null) lock (_cwdLock) _cwd = res.Cwd;
                    break;
                case "builtin":
                    res = await Builtins.Run(c.Builtin!, c.Args, c.Id, _bus, cts.Token);
                    break;
                default:
                    res.Error = "This agent doesn't know how to run that command. Update the agent.";
                    break;
            }
        }
        catch (OperationCanceledException) { res.Cancelled = true; }
        catch (Exception ex) { res.Error = ex.Message; }

        if (cts.IsCancellationRequested && !_quit.IsCancellationRequested && !res.Cancelled)
        {
            // Timeout or staff Stop
            res.Cancelled = true;
            _bus.Write(c.Id, "sys", "\n[stopped]\n");
        }
        _running.TryRemove(c.Id, out _);

        var done = new JsonObject
        {
            ["command_id"] = c.Id,
            ["exit_code"] = res.ExitCode,
            ["cancelled"] = res.Cancelled,
        };
        if (res.Result != null) done["result"] = res.Result;
        if (res.Error != null) done["error"] = res.Error;
        if (res.Cwd != null) done["cwd"] = res.Cwd;
        _bus.Done(c.Id, done);
        Ui.Finished(c.Id, res.Cancelled ? CmdState.Stopped : (res.Error != null ? CmdState.Failed : CmdState.Done), sw.Elapsed.TotalSeconds, res.Error);
    }

    string CurrentCwd() { lock (_cwdLock) return _cwd; }
}

// ─────────────────────────────────────────────────────────────────────────
public sealed class Cmd
{
    public int Id; public string Mode = ""; public string Label = "";
    public string? Script, Command, Cwd, Builtin; public JsonObject Args = new(); public int Timeout = 600;

    public static Cmd From(JsonNode n) => new()
    {
        Id = n["id"]!.GetValue<int>(),
        Mode = n["mode"]?.GetValue<string>() ?? "",
        Label = n["label"]?.GetValue<string>() ?? "",
        Script = n["script"]?.GetValue<string>(),
        Command = n["command"]?.GetValue<string>(),
        Cwd = n["cwd"]?.GetValue<string>(),
        Builtin = n["builtin"]?.GetValue<string>(),
        Args = n["args"] as JsonObject ?? new JsonObject(),
        Timeout = n["timeout"]?.GetValue<int>() ?? 600,
    };
}

public sealed class CmdResult
{
    public int? ExitCode; public JsonNode? Result; public string? Error; public string? Cwd; public bool Cancelled;
}

// ─────────────────────────────────────────────────────────────────────────
/// <summary>Ordered, batched uploader: start/output/done events per command are sent in order.</summary>
public sealed class OutputBus
{
    readonly Api _api;
    readonly System.Threading.Channels.Channel<Item> _ch = System.Threading.Channels.Channel.CreateUnbounded<Item>();
    int _pending;

    record Item(string Kind, int Id, string Stream = "", string Text = "", JsonObject? Payload = null);

    public OutputBus(Api api) { _api = api; }

    public void Start(int id) { Interlocked.Increment(ref _pending); _ch.Writer.TryWrite(new Item("start", id)); }
    public void Write(int id, string stream, string text) { if (text.Length == 0) return; Interlocked.Increment(ref _pending); _ch.Writer.TryWrite(new Item("out", id, stream, text)); }
    public void Done(int id, JsonObject payload) { Interlocked.Increment(ref _pending); _ch.Writer.TryWrite(new Item("done", id, Payload: payload)); }

    public async Task DrainAsync(TimeSpan max)
    {
        var until = DateTime.UtcNow + max;
        while (Volatile.Read(ref _pending) > 0 && DateTime.UtcNow < until) await Task.Delay(100);
    }

    public async Task RunAsync(CancellationToken quit)
    {
        var reader = _ch.Reader;
        var batch = new List<Item>();
        while (true)
        {
            try
            {
                if (!await reader.WaitToReadAsync(quit)) break;
            }
            catch (OperationCanceledException) { if (!reader.TryPeek(out _)) break; }

            // Collect for a short window so chatty output becomes few requests
            var windowEnd = DateTime.UtcNow.AddMilliseconds(300);
            int bytes = 0;
            while (DateTime.UtcNow < windowEnd && bytes < 32768)
            {
                while (reader.TryRead(out var it)) { batch.Add(it); bytes += it.Text.Length; if (it.Kind != "out") break; }
                if (batch.Count > 0 && batch[^1].Kind != "out") break;
                await Task.Delay(40);
            }
            await Flush(batch);
            Interlocked.Add(ref _pending, -batch.Count);
            batch.Clear();
        }
    }

    async Task Flush(List<Item> items)
    {
        int i = 0;
        while (i < items.Count)
        {
            var it = items[i];
            if (it.Kind == "start") { await Send("start", new JsonObject { ["command_id"] = it.Id }); i++; continue; }
            if (it.Kind == "done") { await Send("done", it.Payload!); i++; continue; }

            // Consecutive output for the same command → one request, merged by stream
            int id = it.Id;
            var chunks = new JsonArray();
            string? curS = null; var sb = new StringBuilder();
            while (i < items.Count && items[i].Kind == "out" && items[i].Id == id)
            {
                if (curS != null && items[i].Stream != curS) { chunks.Add(new JsonObject { ["s"] = curS, ["t"] = sb.ToString() }); sb.Clear(); }
                curS = items[i].Stream; sb.Append(items[i].Text); i++;
            }
            if (curS != null) chunks.Add(new JsonObject { ["s"] = curS, ["t"] = sb.ToString() });
            await Send("output", new JsonObject { ["command_id"] = id, ["chunks"] = chunks });
        }
    }

    async Task Send(string action, JsonObject body)
    {
        for (int attempt = 1; attempt <= 6; attempt++)
        {
            try { await _api.Post(action, body, CancellationToken.None, TimeSpan.FromSeconds(20)); return; }
            catch (UnauthorizedAccessException) { return; }
            catch { await Task.Delay(Math.Min(8000, 500 * attempt * attempt)); }
        }
    }
}

// ─────────────────────────────────────────────────────────────────────────
public sealed class Api
{
    readonly HttpClient _http;
    readonly string _base;
    public string? Token;

    public Api(string baseUrl)
    {
        _base = baseUrl.TrimEnd('/');
        _http = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5), ConnectTimeout = TimeSpan.FromSeconds(15) })
        { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("ReflowwPcAgent/" + AgentInfo.Version);
    }

    public Task<JsonNode?> Pair(string code, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["code"] = code,
            ["hostname"] = Environment.MachineName,
            ["os"] = Sys.OsName(),
            ["user"] = Environment.UserName,
            ["version"] = AgentInfo.Version,
            ["is_admin"] = Sys.IsAdmin(),
            ["cwd"] = Environment.SystemDirectory,
            ["env"] = AgentConfig.Load().Env, // rf-pcdiag-v4
        };
        return Post("pair", body, ct, TimeSpan.FromSeconds(20));
    }

    public Task<JsonNode?> Poll(CancellationToken ct) => Post("poll", new JsonObject(), ct, TimeSpan.FromSeconds(40));

    public async Task<JsonNode?> Post(string action, JsonObject body, CancellationToken ct, TimeSpan timeout)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{_base}/api/pcdiag/agent/{action}")
        { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        if (Token != null) req.Headers.Add("X-Agent-Token", Token);
        HttpResponseMessage res;
        try { res = await _http.SendAsync(req, cts.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException("request timed out"); }
        using (res)
        {
            var text = await res.Content.ReadAsStringAsync(CancellationToken.None);
            if (res.StatusCode == System.Net.HttpStatusCode.Unauthorized) throw new UnauthorizedAccessException("token rejected");
            JsonNode? node = null;
            try { node = JsonNode.Parse(text); } catch { }
            if (node == null) throw new HttpRequestException($"HTTP {(int)res.StatusCode} - not a Refloww server?");
            return node;
        }
    }
}

// ─────────────────────────────────────────────────────────────────────────
public sealed class AgentConfig
{
    public string? Shop;
    /// <summary>rf-pcdiag-v4 — "winpe" on the Rescue USB, "windows" otherwise; sent at pair.</summary>
    public string Env = "windows";
    /// <summary>rf-pcdiag-v4 — root domain that maps a pairing code to its shop (GET /api/pcdiag/resolve?code=).</summary>
    public string Resolver = "refloww.app";
    static string FilePath => Path.Combine(AppContext.BaseDirectory, "agent.json");

    public static AgentConfig Load()
    {
        var cfg = new AgentConfig();
        try
        {
            if (File.Exists(FilePath))
            {
                var n = JsonNode.Parse(File.ReadAllText(FilePath));
                cfg.Shop = n?["shop"]?.GetValue<string>();
                cfg.Env = n?["env"]?.GetValue<string>() ?? cfg.Env;
                cfg.Resolver = n?["resolver"]?.GetValue<string>() ?? cfg.Resolver;
            }
        }
        catch { }
        if (string.Equals(Environment.GetEnvironmentVariable("SystemDrive"), "X:", StringComparison.OrdinalIgnoreCase)) cfg.Env = "winpe";
        return cfg;
    }

    public void Save()
    {
        try { File.WriteAllText(FilePath, new JsonObject { ["shop"] = Shop, ["env"] = Env, ["resolver"] = Resolver }.ToJsonString()); } catch { /* read-only USB is fine */ }
    }
}

// ─────────────────────────────────────────────────────────────────────────
public static class Sys
{
    public static bool IsAdmin()
    {
        if (!OperatingSystem.IsWindows()) return Environment.UserName == "root";
        try
        {
            using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
            return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    public static string OsName()
    {
        if (!OperatingSystem.IsWindows()) return RuntimeInformation.OSDescription;
        try
        {
            var v = Environment.OSVersion.Version;
            string edition = "";
            using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
            {
                edition = (k?.GetValue("EditionID") as string) ?? "";
                var display = k?.GetValue("DisplayVersion") as string;
                if (display != null) edition += " " + display;
            }
            edition = edition.Replace("Professional", "Pro").Replace("Core", "Home").Trim();
            return $"Windows {(v.Build >= 22000 ? "11" : "10")} {edition} (build {v.Build})".Replace("  ", " ");
        }
        catch { return RuntimeInformation.OSDescription; }
    }

    public static string ToolsDir => Path.Combine(AppContext.BaseDirectory, "tools");
    public static string TempDir
    {
        get { var d = Path.Combine(Path.GetTempPath(), "refloww-agent"); Directory.CreateDirectory(d); return d; }
    }
}

// ─────────────────────────────────────────────────────────────────────────
public sealed class PairResult
{
    public bool Ok; public string? Error; public bool NetworkError; public Api? Api; public string Ticket = ""; public string? MinVersion; public string Shop = "";
}

public static class Connector
{
    public static string Normalize(string s)
    {
        s = s.Trim().TrimEnd('/');
        if (s == "") return "";
        if (!s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) s = "https://" + s;
        return s;
    }

    public static string Display(string shop) => shop.Replace("https://", "", StringComparison.OrdinalIgnoreCase).Replace("http://", "", StringComparison.OrdinalIgnoreCase);

    /// <summary>rf-pcdiag-v4 — one generic agent for every shop: ask the root domain which shop owns this code.
    /// Returns the shop host, or null when unknown / ambiguous / throttled / offline (caller then asks for the address).</summary>
    public static async Task<string?> Resolve(string codeInput, CancellationToken ct)
    {
        var code = new string((codeInput ?? "").Where(char.IsDigit).ToArray());
        if (code.Length != 6) return null;
        var resolver = Normalize(AgentConfig.Load().Resolver);
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ReflowwPcAgent/" + AgentInfo.Version);
            var txt = await http.GetStringAsync($"{resolver}/api/pcdiag/resolve?code={code}", ct);
            var n = JsonNode.Parse(txt);
            if (n?["ok"]?.GetValue<bool>() == true) { var h = n["host"]?.GetValue<string>(); if (!string.IsNullOrWhiteSpace(h)) return h; }
        }
        catch (OperationCanceledException) { throw; }
        catch { }
        return null;
    }

    public static async Task<PairResult> Pair(string shopInput, string codeInput, CancellationToken ct)
    {
        var shop = Normalize(shopInput);
        var code = new string((codeInput ?? "").Where(char.IsDigit).ToArray());
        var res = new PairResult { Shop = shop };
        if (shop == "") { res.Error = "Enter the shop address."; return res; }
        if (code.Length != 6) { res.Error = "The pairing code is 6 digits."; return res; }
        var api = new Api(shop);
        try
        {
            var r = await api.Pair(code, ct);
            if (r?["ok"]?.GetValue<bool>() == true)
            {
                api.Token = r["token"]!.GetValue<string>();
                res.Ok = true; res.Api = api;
                res.Ticket = r["ticket"]?.GetValue<string>() ?? "";
                res.MinVersion = r["min_version"]?.GetValue<string>();
                var cfg = AgentConfig.Load(); cfg.Shop = shop; cfg.Save();
            }
            else res.Error = r?["message"]?.GetValue<string>() ?? "Pairing failed.";
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { res.NetworkError = true; res.Error = $"Can't reach {Display(shop)}: {ex.Message}"; }
        return res;
    }
}

