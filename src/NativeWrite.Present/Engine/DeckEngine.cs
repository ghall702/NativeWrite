using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using static NativeWrite.Present.Engine.NwDeckNative;

namespace NativeWrite.Present.Engine;

public sealed class DeckCommandException(string command, string message) : Exception($"{command}: {message}")
{
    public string Command { get; } = command;
}

public sealed record DeckShapeBox(ulong Id, double X, double Y, double W, double H, double Rot, bool Locked, string Name);

/// <summary>Editor state reported by the engine after each operation.</summary>
public sealed record DeckState
{
    public bool Open { get; init; }
    public string Title { get; init; } = "";
    public string? Path { get; init; }
    public bool Dirty { get; init; }
    public ulong Revision { get; init; }
    public int SlideCount { get; init; }
    public int Slide { get; init; }
    public double SlideWidth { get; init; }
    public double SlideHeight { get; init; }
    public List<DeckShapeBox> Selection { get; init; } = new();
    public ulong? EditingText { get; init; }
    /// <summary>Caret line in slide points: [x1, y1, x2, y2].</summary>
    public double[]? Caret { get; init; }
    public bool CanUndo { get; init; }
    public bool CanRedo { get; init; }
    public List<string> MissingFonts { get; init; } = new();
    public List<bool> Hidden { get; init; } = new();
    /// <summary>Changes whenever a slide's content changes (thumbnail cache keys).</summary>
    public List<ulong> SlideKeys { get; init; } = new();
    /// <summary>Stable slide identities (annotations are keyed by these).</summary>
    public List<ulong> SlideIds { get; init; } = new();
}

public sealed record ShowInfo
{
    public bool Closed { get; init; }
    public int Slide { get; init; }
    public int Step { get; init; }
    public int Steps { get; init; }
    public bool Playing { get; init; }
    public bool Ended { get; init; }
    public bool InTransition { get; init; }
    public int SlideCount { get; init; }
    public int? Next { get; init; }
}

public enum PointerPhase { Down = 0, Drag = 1, Up = 2, Move = 3, DoubleClick = 4, TripleClick = 5, ContextClick = 6 }

[Flags]
public enum KeyMods : uint { None = 0, Shift = 1, Alt = 2, Ctrl = 4 }

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(DeckState))]
[JsonSerializable(typeof(ShowInfo))]
internal partial class DeckJson : JsonSerializerContext { }

/// <summary>
/// One open presentation in the integrated DeckCraft engine. Methods are thread-safe (serialised
/// on an internal lock); rendering uses immutable snapshots and may run in parallel with edits.
/// </summary>
public sealed unsafe class DeckEngine : IDisposable
{
    private IntPtr _h;
    private readonly object _lock = new();
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    public DeckEngine()
    {
        if (!IsAvailable) throw new InvalidOperationException("The integrated presentation engine (nwdeck) is not installed or is incompatible.");
        _h = nwdeck_session_new();
        if (_h == IntPtr.Zero) throw new InvalidOperationException("The presentation engine failed to start.");
    }

    public static bool Available => IsAvailable;

    /// <summary>Monotonic show clock in seconds.</summary>
    public static double Now => Clock.Elapsed.TotalSeconds;

    public event Action? Changed;

    private IntPtr H => _h != IntPtr.Zero ? _h : throw new ObjectDisposedException(nameof(DeckEngine));

    /// <summary>Runs a command; throws <see cref="DeckCommandException"/> when the engine refuses it.</summary>
    public JsonNode? Execute(string id, object? parameters = null)
    {
        var r = TryExecute(id, parameters, out var error);
        if (error is not null) throw new DeckCommandException(id, error);
        return r;
    }

    public JsonNode? TryExecute(string id, object? parameters, out string? error)
    {
        string json = parameters switch
        {
            null => "{}",
            string s => s,
            JsonNode n => n.ToJsonString(),
            _ => JsonSerializer.Serialize(parameters, parameters.GetType(), new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }),
        };
        string reply;
        var idz = Utf8Z(id);
        var pz = Utf8Z(json);
        lock (_lock)
            fixed (byte* pi = idz)
            fixed (byte* pp = pz)
                reply = Take(nwdeck_execute(H, pi, pp));
        var node = JsonNode.Parse(reply);
        if (node?["ok"]?.GetValue<bool>() == true)
        {
            error = null;
            Changed?.Invoke();
            return node["result"];
        }
        error = node?["error"]?.GetValue<string>() ?? "unknown error";
        return null;
    }

    public DeckState State
    {
        get
        {
            string s;
            lock (_lock) s = Take(nwdeck_state(H));
            return JsonSerializer.Deserialize(s, DeckJson.Default.DeckState) ?? new DeckState();
        }
    }

    public JsonArray Commands()
    {
        lock (_lock) return JsonNode.Parse(Take(nwdeck_commands(H))) as JsonArray ?? new JsonArray();
    }

    public JsonNode? Pointer(PointerPhase phase, double xPt, double yPt, KeyMods mods = KeyMods.None, double tolPt = 4, float? pressure = null)
    {
        string r;
        lock (_lock) r = Take(nwdeck_pointer(H, (int)phase, xPt, yPt, (uint)mods, tolPt, pressure ?? -1f));
        Changed?.Invoke();
        return JsonNode.Parse(r)?["result"];
    }

    public void Key(string key, KeyMods mods = KeyMods.None)
    {
        var k = Utf8Z(key);
        lock (_lock) fixed (byte* p = k) Take(nwdeck_key(H, p, (uint)mods));
        Changed?.Invoke();
    }

    public void TypeText(string text)
    {
        var t = Utf8Z(text);
        lock (_lock) fixed (byte* p = t) Take(nwdeck_type_text(H, p));
        Changed?.Invoke();
    }

    /// <summary>Pointer tool: "select", "textBox" or a preset shape name ("rect", "ellipse", "rightArrow"…).</summary>
    public bool SetTool(string tool)
    {
        string json = tool switch
        {
            "select" => """{"kind":"select"}""",
            "textBox" => """{"kind":"textBox"}""",
            _ => $$"""{"kind":"shape","preset":"{{tool}}"}""",
        };
        var z = Utf8Z(json);
        lock (_lock) fixed (byte* p = z) return nwdeck_set_tool(H, p);
    }

    public DeckSnapshot? Snapshot()
    {
        IntPtr s;
        lock (_lock) s = nwdeck_snapshot(H);
        return s == IntPtr.Zero ? null : new DeckSnapshot(s);
    }

    /// <summary>Inserts strokes into a slide as editable ink shapes (saved in the PPTX). Returns the count.</summary>
    public int CommitInk(int slideIndex, string strokesJson)
    {
        var z = Utf8Z(strokesJson);
        string r;
        lock (_lock) fixed (byte* p = z) r = Take(nwdeck_commit_ink(H, (uint)slideIndex, p));
        var node = JsonNode.Parse(r);
        if (node?["ok"]?.GetValue<bool>() != true) throw new DeckCommandException("commit ink", node?["error"]?.GetValue<string>() ?? "failed");
        Changed?.Invoke();
        return node["result"]?["strokes"]?.GetValue<int>() ?? 0;
    }

    // ---- Files -------------------------------------------------------------------------------

    public void New() => Execute("file.new");
    public void Open(string path) => Execute("file.open", new { path });
    public void Save() => Execute("file.save");
    public void SaveAs(string path) => Execute("file.saveAs", new { path });

    // ---- Show ----------------------------------------------------------------------------------

    public bool StartShow(int fromSlide)
    {
        lock (_lock) return nwdeck_show_start(H, (uint)Math.Max(0, fromSlide), Now);
    }

    private ShowInfo Nav(int op, int arg = 0)
    {
        string s;
        lock (_lock) s = Take(nwdeck_show_nav(H, op, (uint)Math.Max(0, arg), Now));
        return JsonSerializer.Deserialize(s, DeckJson.Default.ShowInfo) ?? new ShowInfo { Closed = true };
    }

    public ShowInfo ShowNext() => Nav(0);
    public ShowInfo ShowPrevious() => Nav(1);
    public ShowInfo ShowGoTo(int slide) => Nav(2, slide);
    public void EndShow() => Nav(3);

    public ShowInfo ShowInfo
    {
        get
        {
            string s;
            lock (_lock) s = Take(nwdeck_show_info(H));
            return JsonSerializer.Deserialize(s, DeckJson.Default.ShowInfo) ?? new ShowInfo { Closed = true };
        }
    }

    /// <summary>Renders the current show frame (premultiplied RGBA). Returns (animating, ended), or null without a show.</summary>
    public (bool Animating, bool Ended)? RenderShowFrame(Span<byte> rgba, int width, int height, int threads = 0)
    {
        int r;
        lock (_lock)
            fixed (byte* p = rgba)
                r = nwdeck_show_frame(H, Now, (uint)width, (uint)height, (ushort)threads, p, (nuint)rgba.Length);
        if (r < 0) return null;
        return ((r & 1) != 0, (r & 2) != 0);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_h != IntPtr.Zero) nwdeck_session_free(_h);
            _h = IntPtr.Zero;
        }
    }
}

/// <summary>An immutable presentation snapshot; renders on any thread.</summary>
public sealed unsafe class DeckSnapshot : IDisposable
{
    private IntPtr _s;

    internal DeckSnapshot(IntPtr s)
    {
        _s = s;
        double* size = stackalloc double[2];
        SlideCount = (int)nwdeck_snapshot_info(s, size);
        SlideWidthPt = size[0];
        SlideHeightPt = size[1];
    }

    public int SlideCount { get; }
    public double SlideWidthPt { get; }
    public double SlideHeightPt { get; }

    /// <summary>Renders a slide into <paramref name="rgba"/> (width*height*4 bytes, premultiplied RGBA).</summary>
    public bool Render(int index, int width, int height, Span<byte> rgba, bool edit = false, int threads = 0)
    {
        if (_s == IntPtr.Zero) return false;
        fixed (byte* p = rgba) return nwdeck_render(_s, (uint)index, (uint)width, (uint)height, edit, (ushort)threads, p, (nuint)rgba.Length);
    }

    public byte[]? Render(int index, int width, int height, bool edit = false, int threads = 0)
    {
        var buf = new byte[width * height * 4];
        return Render(index, width, height, buf, edit, threads) ? buf : null;
    }

    public void Dispose()
    {
        if (_s != IntPtr.Zero) nwdeck_snapshot_free(_s);
        _s = IntPtr.Zero;
    }
}
