using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Refloww.PcAgent;

/// <summary>Runs PowerShell (Windows PowerShell 5.1, always present) and streams output to the bus.</summary>
public static class PsRunner
{
    static readonly Regex ProgressLine = new(@"\d{1,3}(\.\d+)?\s?%", RegexOptions.Compiled);

    static string PowerShellExe()
    {
        if (OperatingSystem.IsWindows())
        {
            var p = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            if (File.Exists(p)) return p;
            return "powershell.exe";
        }
        return "pwsh"; // dev/testing on Linux/macOS with PowerShell 7
    }

    /// <summary>Library script: prelude + script are provided by the server.</summary>
    public static Task<CmdResult> Run(string script, string? cwd, int id, OutputBus bus, CancellationToken ct)
    {
        var wrapped =
            "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8\n" +
            "$OutputEncoding = [System.Text.Encoding]::UTF8\n" +
            "& {\n" + script + "\n} | Out-String -Stream -Width 200\n" +
            "if ($LASTEXITCODE) { exit $LASTEXITCODE }\n";
        return Exec(wrapped, cwd, id, bus, ct);
    }

    /// <summary>Free-typed command: runs in the remembered working directory and reports the new one.</summary>
    public static Task<CmdResult> RunFree(string command, string cwd, int id, OutputBus bus, CancellationToken ct)
    {
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(command));
        var wrapped =
            "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8\n" +
            "$OutputEncoding = [System.Text.Encoding]::UTF8\n" +
            "$ProgressPreference = 'SilentlyContinue'\n" +
            "$global:LASTEXITCODE = $null\n" +
            "try { Set-Location -LiteralPath '" + cwd.Replace("'", "''") + "' -ErrorAction Stop } catch {}\n" +
            "$__rf = [System.Text.Encoding]::UTF8.GetString([System.Convert]::FromBase64String('" + b64 + "'))\n" +
            "$__ok = $true\n" +
            "try { Invoke-Expression $__rf | Out-String -Stream -Width 200 } catch { $__ok = $false; [Console]::Error.WriteLine($_.Exception.Message) }\n" +
            "$__code = 0; if ($global:LASTEXITCODE -ne $null) { $__code = $global:LASTEXITCODE } elseif (-not $__ok) { $__code = 1 }\n" +
            "Write-Output ('##CWD## ' + (Get-Location).ProviderPath)\n" +
            "exit $__code\n";
        return Exec(wrapped, cwd, id, bus, ct);
    }

    static async Task<CmdResult> Exec(string script, string? cwd, int id, OutputBus bus, CancellationToken ct)
    {
        var res = new CmdResult();
        // Write to a temp .ps1 (UTF-8 with BOM so PowerShell 5.1 reads non-ASCII correctly)
        var file = Path.Combine(Sys.TempDir, $"cmd_{id}_{Guid.NewGuid():N}.ps1");
        await File.WriteAllTextAsync(file, script, new UTF8Encoding(true), CancellationToken.None);

        var psi = new ProcessStartInfo
        {
            FileName = PowerShellExe(),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = (cwd != null && Directory.Exists(cwd)) ? cwd : Environment.SystemDirectory is { Length: > 0 } sd && Directory.Exists(sd) ? sd : Environment.CurrentDirectory,
        };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", file }) psi.ArgumentList.Add(a);
        psi.Environment["RF_TOOLS"] = Sys.ToolsDir;

        using var p = new Process { StartInfo = psi };
        try
        {
            p.Start();
            p.StandardInput.Close(); // anything that prompts for input fails instead of hanging

            var resultSb = new StringBuilder();
            var lastProgress = DateTime.MinValue;

            async Task Pump(StreamReader r, string stream)
            {
                string? line;
                while ((line = await r.ReadLineAsync()) != null)
                {
                    if (line.IndexOf('\0') >= 0) line = line.Replace("\0", ""); // native UTF-16 tools (sfc, dism)
                    if (stream == "out")
                    {
                        if (line.StartsWith("##RESULT## ")) { lock (resultSb) resultSb.Append(line, 11, line.Length - 11); continue; }
                        if (line.StartsWith("##CWD## ")) { res.Cwd = line.Substring(8).Trim(); continue; }
                        // Throttle "x% complete" spam from sfc/dism/chkdsk
                        if (line.Length < 120 && ProgressLine.IsMatch(line) && !line.Contains("100"))
                        {
                            if ((DateTime.UtcNow - lastProgress).TotalSeconds < 2) continue;
                            lastProgress = DateTime.UtcNow;
                        }
                        if (line.Trim().Length == 0 && line.Length > 0) line = "";
                    }
                    bus.Write(id, stream, line + "\n");
                }
            }

            var tOut = Pump(p.StandardOutput, "out");
            var tErr = Pump(p.StandardError, "err");
            try
            {
                await p.WaitForExitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                res.Cancelled = true;
            }
            await Task.WhenAny(Task.WhenAll(tOut, tErr), Task.Delay(3000));
            if (!res.Cancelled) res.ExitCode = p.ExitCode;

            if (resultSb.Length > 0)
            {
                try { res.Result = JsonNode.Parse(resultSb.ToString()); }
                catch (Exception ex) { bus.Write(id, "sys", "[result parse error: " + ex.Message + "]\n"); }
            }
        }
        finally
        {
            try { File.Delete(file); } catch { }
        }
        return res;
    }
}
