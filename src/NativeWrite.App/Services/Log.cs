using System.Text;
using NativeWrite.Storage;

namespace NativeWrite.App.Services;

/// <summary>Minimal append-only log in %LocalAppData%\NativeWrite\Logs (no telemetry, local only).</summary>
public static class Log
{
    private static readonly object Gate = new();
    private static string Path => System.IO.Path.Combine(AppPaths.Logs, $"nativewrite-{DateTime.Now:yyyyMMdd}.log");

    public static void Info(string message) => Write("INFO", message, null);
    public static void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);

    private static void Write(string level, string message, Exception? ex)
    {
        try
        {
            var sb = new StringBuilder().Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append(' ').Append(level).Append(' ').Append(message);
            if (ex is not null) sb.Append(" | ").Append(ex);
            lock (Gate) File.AppendAllText(Path, sb.AppendLine().ToString());
        }
        catch { /* logging must never throw */ }
    }
}

/// <summary>
/// Last line of defence: on an unexpected UI exception, flush the open note so nothing is
/// lost, and keep running when the error is recoverable.
/// </summary>
public static class CrashGuard
{
    public static Func<Task>? EmergencySave { get; set; }

    public static bool TryRecover(Exception ex)
    {
        try { EmergencySave?.Invoke().Wait(TimeSpan.FromSeconds(3)); } catch { }
        // Out-of-memory / corrupted state is not recoverable; everything else keeps the app alive.
        return ex is not (OutOfMemoryException or AccessViolationException or StackOverflowException);
    }
}
