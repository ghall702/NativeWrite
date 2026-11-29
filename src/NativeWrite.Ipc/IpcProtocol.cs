using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NativeWrite.Ipc;

/// <summary>Message from NativeWrite Capture (or a second app instance) to the running app.</summary>
public sealed record IpcMessage
{
    /// <summary>"capture" | "activate" | "open"</summary>
    public required string Type { get; init; }
    /// <summary>For capture: PNG file in the capture inbox. For open: a note path.</summary>
    public string? Path { get; init; }
    public string? Mode { get; init; }
    public int PixelWidth { get; init; }
    public int PixelHeight { get; init; }
    /// <summary>Effective DPI of the captured display(s), for physical sizing.</summary>
    public int Dpi { get; init; }
    public DateTime CapturedUtc { get; init; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(IpcMessage))]
internal partial class IpcJsonContext : JsonSerializerContext { }

public static class IpcPaths
{
    public static string AppData
    {
        get
        {
            var d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NativeWrite");
            Directory.CreateDirectory(d);
            return d;
        }
    }

    public static string CaptureInbox
    {
        get { var d = Path.Combine(AppData, "Inbox"); Directory.CreateDirectory(d); return d; }
    }

    public static string PreferencesFile => Path.Combine(AppData, "preferences.json");

    /// <summary>Per user and per logon session, so fast user switching never crosses sessions.</summary>
    public static string PipeName
    {
        get
        {
            int session = 0;
            try { session = System.Diagnostics.Process.GetCurrentProcess().SessionId; } catch { }
            var user = Environment.UserName.Replace('\\', '_');
            return $"NativeWrite.App.{user}.{session}";
        }
    }

    /// <summary>Deletes inbox files older than a day (captures are imported into notes immediately).</summary>
    public static void CleanInbox(TimeSpan? maxAge = null)
    {
        try
        {
            var cutoff = DateTime.UtcNow - (maxAge ?? TimeSpan.FromDays(1));
            foreach (var f in Directory.EnumerateFiles(CaptureInbox))
                if (File.GetLastWriteTimeUtc(f) < cutoff) File.Delete(f);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

/// <summary>Named-pipe server hosted by the main app. Restricted to the current user.</summary>
public sealed class IpcServer : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private readonly Func<IpcMessage, Task> _handler;
    private readonly string _pipeName;
    private Task? _loop;

    public IpcServer(Func<IpcMessage, Task> handler, string? pipeName = null)
    {
        _handler = handler;
        _pipeName = pipeName ?? IpcPaths.PipeName;
    }

    public void Start() => _loop = Task.Run(() => LoopAsync(_cts.Token));

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                var conn = server;
                server = null;
                _ = Task.Run(() => HandleAsync(conn, ct), ct);
            }
            catch (OperationCanceledException) { break; }
            catch (IOException) { await Task.Delay(200, ct).ConfigureAwait(false); }
            finally { server?.Dispose(); }
        }
    }

    private async Task HandleAsync(NamedPipeServerStream conn, CancellationToken ct)
    {
        await using (conn)
        {
            try
            {
                using var reader = new StreamReader(conn, Encoding.UTF8, leaveOpen: true);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                var line = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false);
                if (line is null || line.Length > 64 * 1024) return;
                var msg = JsonSerializer.Deserialize(line, IpcJsonContext.Default.IpcMessage);
                if (msg is null) return;
                await _handler(msg).ConfigureAwait(false);
                await conn.WriteAsync("ok\n"u8.ToArray(), ct).ConfigureAwait(false);
                await conn.FlushAsync(ct).ConfigureAwait(false);
            }
            catch (Exception) { /* malformed or aborted client */ }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        if (_loop is not null) { try { await _loop.ConfigureAwait(false); } catch { } }
        _cts.Dispose();
    }
}

public static class IpcClient
{
    /// <summary>Sends a message to the running app. Returns false if the app is not running.</summary>
    public static async Task<bool> SendAsync(IpcMessage message, int connectTimeoutMs = 300, string? pipeName = null)
    {
        try
        {
            await using var client = new NamedPipeClientStream(".", pipeName ?? IpcPaths.PipeName, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await client.ConnectAsync(connectTimeoutMs).ConfigureAwait(false);
            var json = JsonSerializer.Serialize(message, IpcJsonContext.Default.IpcMessage) + "\n";
            await client.WriteAsync(Encoding.UTF8.GetBytes(json)).ConfigureAwait(false);
            await client.FlushAsync().ConfigureAwait(false);
            using var reader = new StreamReader(client, Encoding.UTF8);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var reply = await reader.ReadLineAsync(cts.Token).ConfigureAwait(false);
            return reply == "ok";
        }
        catch (TimeoutException) { return false; }
        catch (IOException) { return false; }
        catch (OperationCanceledException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
