using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using NativeWrite.Ipc;

namespace NativeWrite.App;

public static class Program
{
    public static readonly Stopwatch StartupClock = Stopwatch.StartNew();
    private static Mutex? _instanceMutex;

    /// <summary>Command line: [file] | --present &lt;presentation&gt; | --capture &lt;png&gt; [--mode name]</summary>
    [STAThread]
    public static int Main(string[] args)
    {
        var launch = LaunchRequest.Parse(args);

        // Single instance: forward the request to the running app and exit immediately.
        _instanceMutex = new Mutex(true, $@"Local\NativeWrite.App.{Environment.UserName}", out bool first);
        if (!first)
        {
            var msg = launch.ToMessage();
            if (IpcClient.SendAsync(msg, 1500).GetAwaiter().GetResult()) return 0;
            // The other instance is not answering (e.g. still starting or hung): continue normally.
        }

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App(launch);
        });
        GC.KeepAlive(_instanceMutex);
        return 0;
    }
}

public sealed record LaunchRequest(string? OpenPath, string? CapturePath, string? CaptureMode, bool Present = false)
{
    public static LaunchRequest Parse(string[] args)
    {
        string? open = null, capture = null, mode = null;
        bool present = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--capture" && i + 1 < args.Length) capture = args[++i];
            else if (args[i] == "--present") present = true;
            else if (args[i] == "--mode" && i + 1 < args.Length) mode = args[++i];
            else if (!args[i].StartsWith("--", StringComparison.Ordinal)) open = args[i];
        }
        return new LaunchRequest(open, capture, mode, present && open is not null);
    }

    public IpcMessage ToMessage() =>
        CapturePath is not null ? new IpcMessage { Type = "capture", Path = CapturePath, Mode = CaptureMode, CapturedUtc = DateTime.UtcNow }
        : OpenPath is not null ? new IpcMessage { Type = "open", Path = OpenPath, Mode = Present ? "present" : null }
        : new IpcMessage { Type = "activate" };
}
