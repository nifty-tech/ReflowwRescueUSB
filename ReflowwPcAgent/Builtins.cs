using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace Refloww.PcAgent;

/// <summary>Native benchmarks and the stress/throttle test.</summary>
public static class Builtins
{
    public static Task<CmdResult> Run(string name, JsonObject args, int id, OutputBus bus, CancellationToken ct) => name switch
    {
        "bench_cpu" => Task.Run(() => Cpu(args, id, bus, ct), ct),
        "bench_ram" => Task.Run(() => Ram(id, bus, ct), ct),
        "bench_disk" => Task.Run(() => Disk(args, id, bus, ct), ct),
        "stress" => Stress(args, id, bus, ct),
        _ => Task.FromResult(new CmdResult { Error = "Unknown built-in: " + name }),
    };

    static int Arg(JsonObject a, string k, int def) { try { return a[k]?.GetValue<int>() ?? def; } catch { return def; } }
    static void Out(OutputBus bus, int id, string s) => bus.Write(id, "out", s + "\n");

    // ─── CPU ────────────────────────────────────────────────────────────
    // Fixed integer + floating-point kernel; score = work units per second / 200,000.
    // Scores compare runs of this agent (before/after, PC vs PC), not other benchmark suites.
    const int Batch = 50_000;
    static volatile int _sink;

    static long Kernel(ulong seed)
    {
        ulong x = seed | 1; double d = 1.0001;
        for (int i = 0; i < Batch; i++)
        {
            x ^= x << 13; x ^= x >> 7; x ^= x << 17;
            d = d * 1.0000001 + (x & 0xFF) * 1e-9;
            if (d > 2) d -= 1;
        }
        _sink = (int)(x ^ (ulong)(d * 1e6));
        return Batch;
    }

    static double Measure(int threads, double seconds, CancellationToken ct)
    {
        long total = 0;
        var sw = Stopwatch.StartNew();
        var deadline = TimeSpan.FromSeconds(seconds);
        var ts = Enumerable.Range(0, threads).Select(t => new Thread(() =>
        {
            long n = 0; ulong seed = (ulong)(t + 1) * 0x9E3779B97F4A7C15UL;
            while (sw.Elapsed < deadline && !ct.IsCancellationRequested) n += Kernel(seed++);
            Interlocked.Add(ref total, n);
        }) { IsBackground = true, Priority = ThreadPriority.AboveNormal }).ToList();
        ts.ForEach(t => t.Start());
        ts.ForEach(t => t.Join());
        ct.ThrowIfCancellationRequested();
        return total / sw.Elapsed.TotalSeconds;
    }

    static CmdResult Cpu(JsonObject args, int id, OutputBus bus, CancellationToken ct)
    {
        int secs = Math.Clamp(Arg(args, "seconds", 10), 3, 60);
        int threads = Environment.ProcessorCount;
        Out(bus, id, $"  Warming up...");
        Measure(1, 1.5, ct);
        Out(bus, id, $"  Single-core test ({secs}s)...");
        double single = Measure(1, secs, ct) / 200_000;
        Out(bus, id, $"  Single-core score        {single:F0}");
        Out(bus, id, $"  Multi-core test, {threads} threads ({secs}s)...");
        double multi = Measure(threads, secs, ct) / 200_000;
        Out(bus, id, $"  Multi-core score         {multi:F0}");
        Out(bus, id, $"  Scaling                  {multi / Math.Max(1, single):F1}x across {threads} threads");
        return new CmdResult
        {
            ExitCode = 0,
            Result = new JsonObject { ["single"] = Math.Round(single), ["multi"] = Math.Round(multi), ["threads"] = threads, ["scaling"] = Math.Round(multi / Math.Max(1, single), 1) },
        };
    }

    // ─── RAM ────────────────────────────────────────────────────────────
    static CmdResult Ram(int id, OutputBus bus, CancellationToken ct)
    {
        int mb = 128;
        byte[] a, b; int[] chain;
        try
        {
            a = GC.AllocateUninitializedArray<byte>(mb << 20);
            b = GC.AllocateUninitializedArray<byte>(mb << 20);
            chain = new int[32 << 20]; // 128 MB - far larger than any CPU cache
        }
        catch (OutOfMemoryException) { return new CmdResult { Error = "Not enough free memory for the RAM test" }; }
        Random.Shared.NextBytes(a);

        // Copy bandwidth
        Out(bus, id, $"  Copy bandwidth ({mb} MB blocks)...");
        b.AsSpan().Clear();
        long bytes = 0; var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < 3) { ct.ThrowIfCancellationRequested(); a.AsSpan().CopyTo(b); bytes += a.Length; }
        double gbs = bytes / sw.Elapsed.TotalSeconds / 1e9;
        Out(bus, id, $"  Copy                     {gbs:F1} GB/s");

        // Latency: random pointer chase through one big cycle (Sattolo's algorithm)
        Out(bus, id, "  Latency (random access)...");
        int n = chain.Length;
        for (int i = 0; i < n; i++) chain[i] = i;
        var rnd = new Random(12345);
        for (int i = n - 1; i > 0; i--) { int j = rnd.Next(i); (chain[i], chain[j]) = (chain[j], chain[i]); }
        ct.ThrowIfCancellationRequested();
        int p = 0; const int steps = 20_000_000;
        sw.Restart();
        for (int i = 0; i < steps; i++) p = chain[p];
        double ns = sw.Elapsed.TotalMilliseconds * 1e6 / steps;
        _sink = p;
        Out(bus, id, $"  Latency                  {ns:F0} ns");
        return new CmdResult { ExitCode = 0, Result = new JsonObject { ["copy_gbs"] = Math.Round(gbs, 1), ["latency_ns"] = Math.Round(ns) } };
    }

    // ─── Disk ───────────────────────────────────────────────────────────
    const FileOptions NoBuffering = (FileOptions)0x20000000; // bypass the OS cache → real drive speed

    static unsafe CmdResult Disk(JsonObject args, int id, OutputBus bus, CancellationToken ct)
    {
        long sizeMb = Math.Clamp(Arg(args, "size_mb", 1024), 128, 8192);
        string dir = Path.GetTempPath();
        var drive = new DriveInfo(Path.GetPathRoot(dir)!);
        long freeMb = drive.AvailableFreeSpace >> 20;
        if (freeMb < sizeMb + 2048) sizeMb = Math.Max(0, Math.Min(sizeMb, (freeMb - 1024) / 2)) / 64 * 64;
        if (sizeMb < 128) return new CmdResult { Error = $"Not enough free space on {drive.Name} for a disk test ({freeMb} MB free)" };

        string path = Path.Combine(dir, $"rf_bench_{Guid.NewGuid():N}.tmp");
        long size = sizeMb << 20;
        const int Block = 1 << 20, Small = 4096;
        Out(bus, id, $"  Drive {drive.Name}  test file {sizeMb} MB (deleted afterward)");

        void* buf = NativeMemory.AlignedAlloc(Block, 4096);
        try
        {
            var span = new Span<byte>(buf, Block);
            Random.Shared.NextBytes(span);
            using var h = File.OpenHandle(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                FileOptions.WriteThrough | NoBuffering | FileOptions.DeleteOnClose, size);

            // Sequential write
            var sw = Stopwatch.StartNew();
            for (long off = 0; off < size; off += Block) { ct.ThrowIfCancellationRequested(); RandomAccess.Write(h, span, off); }
            double seqW = sizeMb / sw.Elapsed.TotalSeconds;
            Out(bus, id, $"  Sequential write         {seqW:F0} MB/s");

            // Sequential read
            sw.Restart();
            for (long off = 0; off < size; off += Block) { ct.ThrowIfCancellationRequested(); RandomAccess.Read(h, span, off); }
            double seqR = sizeMb / sw.Elapsed.TotalSeconds;
            Out(bus, id, $"  Sequential read          {seqR:F0} MB/s");

            // 4K random read / write, queue depth 1 (what makes Windows feel fast or slow)
            var small = new Span<byte>(buf, Small);
            long slots = size / Small;
            var rnd = new Random(42);
            long ops = 0; sw.Restart();
            while (sw.Elapsed.TotalSeconds < 5) { ct.ThrowIfCancellationRequested(); RandomAccess.Read(h, small, rnd.NextInt64(slots) * Small); ops++; }
            double rr = ops / sw.Elapsed.TotalSeconds;
            Out(bus, id, $"  4K random read           {rr * Small / 1e6:F1} MB/s  ({rr:F0} IOPS)");

            ops = 0; sw.Restart();
            while (sw.Elapsed.TotalSeconds < 5) { ct.ThrowIfCancellationRequested(); RandomAccess.Write(h, small, rnd.NextInt64(slots) * Small); ops++; }
            double rw = ops / sw.Elapsed.TotalSeconds;
            Out(bus, id, $"  4K random write          {rw * Small / 1e6:F1} MB/s  ({rw:F0} IOPS)");

            return new CmdResult
            {
                ExitCode = 0,
                Result = new JsonObject
                {
                    ["drive"] = drive.Name, ["size_mb"] = sizeMb,
                    ["seq_read_mbs"] = Math.Round(seqR), ["seq_write_mbs"] = Math.Round(seqW),
                    ["rnd_read_mbs"] = Math.Round(rr * Small / 1e6, 1), ["rnd_write_mbs"] = Math.Round(rw * Small / 1e6, 1),
                    ["rnd_read_iops"] = Math.Round(rr), ["rnd_write_iops"] = Math.Round(rw),
                },
            };
        }
        finally
        {
            NativeMemory.AlignedFree(buf);
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    // ─── Stress / throttle ──────────────────────────────────────────────
    static async Task<CmdResult> Stress(JsonObject args, int id, OutputBus bus, CancellationToken ct)
    {
        int secs = Math.Clamp(Arg(args, "seconds", 120), 20, 900);
        int threads = Environment.ProcessorCount;

        // Sampler: % Processor Performance (100 = base clock, >100 = turbo) + ACPI thermal zone if exposed
        int samples = secs / 2 + 3;
        string sampler =
            "$cn = '\\Processor Information(_Total)\\% Processor Performance'\n" +
            $"for ($i = 0; $i -lt {samples}; $i++) {{\n" +
            "  $p = ''; try { $p = [math]::Round((Get-Counter $cn -SampleInterval 1 -MaxSamples 1 -ErrorAction Stop).CounterSamples[0].CookedValue) } catch {}\n" +
            "  $t = ''; try { $t = (Get-CimInstance -Namespace root/wmi -ClassName MSAcpi_ThermalZoneTemperature -ErrorAction Stop | ForEach-Object { [math]::Round($_.CurrentTemperature / 10 - 273.15) } | Measure-Object -Maximum).Maximum } catch {}\n" +
            "  [Console]::Out.WriteLine(\"##S## $p $t\"); [Console]::Out.Flush()\n" +
            "}\n";

        var perf = new List<(double t, double p)>(); var temps = new List<double>();
        var sw = Stopwatch.StartNew();
        bool loadOn = false;

        using var samplerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var samplerTask = SampleLoop(sampler, samplerCts.Token, (p, t) =>
        {
            if (p is double pv) lock (perf) perf.Add((sw.Elapsed.TotalSeconds, loadOn ? pv : -pv));
            if (t is double tv && tv > 0 && tv < 130) lock (temps) temps.Add(tv);
            Out(bus, id, $"  {sw.Elapsed.TotalSeconds,5:F0}s  {(loadOn ? "LOAD" : "idle")}  clock {(p is double x ? x + "%" : "n/a"),-6} of base{(t is double y ? $"   {y:F0} °C" : "")}");
        });

        Out(bus, id, $"  Idle baseline (5s), then {threads} threads at 100% for {secs}s...");
        try { await Task.Delay(5000, ct); } catch (OperationCanceledException) { samplerCts.Cancel(); throw; }

        loadOn = true; var loadStart = sw.Elapsed.TotalSeconds;
        using var loadCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var workers = Enumerable.Range(0, threads).Select(t => new Thread(() =>
        {
            ulong seed = (ulong)(t + 7) * 0x9E3779B97F4A7C15UL;
            while (!loadCts.IsCancellationRequested) Kernel(seed++);
        }) { IsBackground = true }).ToList();
        workers.ForEach(w => w.Start());
        try { await Task.Delay(TimeSpan.FromSeconds(secs), ct); }
        finally { loadCts.Cancel(); workers.ForEach(w => w.Join(2000)); samplerCts.Cancel(); }
        try { await samplerTask; } catch { }

        // Analyse
        List<double> idle, load;
        lock (perf)
        {
            idle = perf.Where(x => x.p < 0).Select(x => -x.p).ToList();
            load = perf.Where(x => x.p >= 0 && x.t > loadStart + 4).Select(x => x.p).ToList();
        }
        var res = new JsonObject { ["seconds"] = secs, ["threads"] = threads };
        bool throttling = false; string detail = "";
        if (load.Count >= 6)
        {
            int q = Math.Max(2, load.Count / 4);
            double first = load.Take(q).Average(), last = load.Skip(load.Count - q).Average(), avg = load.Average();
            res["perf_idle"] = idle.Count > 0 ? Math.Round(idle.Average()) : null;
            res["perf_avg"] = Math.Round(avg); res["perf_first"] = Math.Round(first); res["perf_last"] = Math.Round(last);
            if (last < first * 0.85) { throttling = true; detail = $"Clock fell from {first:F0}% to {last:F0}% of base as it heated up."; }
            else if (avg < 70) { throttling = true; detail = $"Ran at only {avg:F0}% of base clock under load (thermal or power limit)."; }
            Out(bus, id, "");
            Out(bus, id, $"  Under load: start {first:F0}%  end {last:F0}%  average {avg:F0}% of base clock");
        }
        else Out(bus, id, "  Clock-speed counters not available on this PC; throttling not measured.");
        if (temps.Count > 0) { res["max_temp_c"] = Math.Round(temps.Max()); Out(bus, id, $"  Max temperature (ACPI)   {temps.Max():F0} °C"); }
        else Out(bus, id, "  CPU temperature not exposed by this PC's firmware.");
        res["throttling"] = throttling;
        if (detail != "") res["throttle_detail"] = detail;
        Out(bus, id, throttling ? "  !! THROTTLING: " + detail : "  No throttling detected.");
        return new CmdResult { ExitCode = 0, Result = res };
    }

    static async Task SampleLoop(string script, CancellationToken ct, Action<double?, double?> onSample)
    {
        var file = Path.Combine(Sys.TempDir, $"sampler_{Guid.NewGuid():N}.ps1");
        await File.WriteAllTextAsync(file, script, new System.Text.UTF8Encoding(true), CancellationToken.None);
        var psi = new ProcessStartInfo
        {
            FileName = OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe") : "pwsh",
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", file }) psi.ArgumentList.Add(a);
        Process? p = null;
        try
        {
            p = Process.Start(psi);
            if (p == null) return;
            _ = p.StandardError.ReadToEndAsync();
            string? line;
            while ((line = await p.StandardOutput.ReadLineAsync(ct)) != null)
            {
                if (!line.StartsWith("##S##")) continue;
                var parts = line.Substring(5).Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                double? pv = parts.Length > 0 && double.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var a1) ? a1 : null;
                double? tv = parts.Length > 1 && double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var a2) ? a2 : null;
                onSample(pv, tv);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception) { /* sampler is best-effort */ }
        finally
        {
            try { if (p != null && !p.HasExited) p.Kill(true); } catch { }
            p?.Dispose();
            try { File.Delete(file); } catch { }
        }
    }
}
