namespace Refloww.PcAgent;

public enum CmdState { Running, Done, Failed, Stopped }
public enum LogKind { Info, Ok, Warn, Dim }

/// <summary>Engine → front-end events. Raised from background threads; the GUI marshals to its UI thread.</summary>
public static class Ui
{
    public static event Action<LogKind, string>? Line;
    public static event Action<int, string, bool, string>? CommandStarted;            // id, text, isTyped, cwd
    public static event Action<int, CmdState, double, string?>? CommandFinished;      // id, state, seconds, error
    public static event Action<bool, string?>? ConnectionChanged;                      // ok, error

    public static void Ok(string s) => Line?.Invoke(LogKind.Ok, s);
    public static void Warn(string s) => Line?.Invoke(LogKind.Warn, s);
    public static void Info(string s) => Line?.Invoke(LogKind.Info, s);
    public static void Dim(string s) => Line?.Invoke(LogKind.Dim, s);
    public static void Started(int id, string text, bool typed, string cwd) => CommandStarted?.Invoke(id, text, typed, cwd);
    public static void Finished(int id, CmdState st, double secs, string? err) => CommandFinished?.Invoke(id, st, secs, err);
    public static void Connection(bool ok, string? err) => ConnectionChanged?.Invoke(ok, err);
}
