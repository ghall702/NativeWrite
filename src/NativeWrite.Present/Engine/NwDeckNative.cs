using System.Runtime.InteropServices;

namespace NativeWrite.Present.Engine;

/// <summary>P/Invoke surface of native/nwdeck (Rust cdylib over the DeckCraft engine).</summary>
internal static unsafe partial class NwDeckNative
{
    public const string Lib = "nwdeck";
    public const uint ExpectedAbi = 1;

    static NwDeckNative()
    {
        NativeLibrary.SetDllImportResolver(typeof(NwDeckNative).Assembly, (name, asm, path) =>
        {
            if (name != Lib) return IntPtr.Zero;
            if (NativeLibrary.TryLoad(name, asm, path, out var h)) return h;
            string file = OperatingSystem.IsWindows() ? "nwdeck.dll" : OperatingSystem.IsMacOS() ? "libnwdeck.dylib" : "libnwdeck.so";
            foreach (var dir in new[] { AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, "native") })
            {
                var p = Path.Combine(dir, file);
                if (File.Exists(p) && NativeLibrary.TryLoad(p, out h)) return h;
            }
            return IntPtr.Zero;
        });
    }

    [LibraryImport(Lib)] public static partial uint nwdeck_abi_version();
    [LibraryImport(Lib)] public static partial void nwdeck_free_string(IntPtr s);
    [LibraryImport(Lib)] public static partial IntPtr nwdeck_session_new();
    [LibraryImport(Lib)] public static partial void nwdeck_session_free(IntPtr h);
    [LibraryImport(Lib)] public static partial IntPtr nwdeck_execute(IntPtr h, byte* id, byte* paramsJson);
    [LibraryImport(Lib)] public static partial IntPtr nwdeck_commands(IntPtr h);
    [LibraryImport(Lib)] public static partial IntPtr nwdeck_pointer(IntPtr h, int kind, double x, double y, uint mods, double tol, float pressure);
    [LibraryImport(Lib)] public static partial IntPtr nwdeck_key(IntPtr h, byte* key, uint mods);
    [LibraryImport(Lib)] public static partial IntPtr nwdeck_type_text(IntPtr h, byte* text);
    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] public static partial bool nwdeck_set_tool(IntPtr h, byte* toolJson);
    [LibraryImport(Lib)] public static partial IntPtr nwdeck_state(IntPtr h);
    [LibraryImport(Lib)] public static partial IntPtr nwdeck_commit_ink(IntPtr h, uint slide, byte* strokesJson);
    [LibraryImport(Lib)] public static partial IntPtr nwdeck_snapshot(IntPtr h);
    [LibraryImport(Lib)] public static partial void nwdeck_snapshot_free(IntPtr s);
    [LibraryImport(Lib)] public static partial uint nwdeck_snapshot_info(IntPtr s, double* size);
    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool nwdeck_render(IntPtr s, uint index, uint width, uint height, [MarshalAs(UnmanagedType.U1)] bool edit, ushort threads, byte* output, nuint outLen);
    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] public static partial bool nwdeck_show_start(IntPtr h, uint from, double now);
    [LibraryImport(Lib)] public static partial IntPtr nwdeck_show_nav(IntPtr h, int op, uint arg, double now);
    [LibraryImport(Lib)] public static partial int nwdeck_show_frame(IntPtr h, double now, uint width, uint height, ushort threads, byte* output, nuint outLen);
    [LibraryImport(Lib)] public static partial IntPtr nwdeck_show_info(IntPtr h);

    /// <summary>Copies and frees a string returned by the library.</summary>
    public static string Take(IntPtr p)
    {
        if (p == IntPtr.Zero) return "";
        try { return Marshal.PtrToStringUTF8(p) ?? ""; }
        finally { nwdeck_free_string(p); }
    }

    public static byte[] Utf8Z(string? s) => s is null ? new byte[] { 0 } : System.Text.Encoding.UTF8.GetBytes(s + "\0");

    /// <summary>True when the native engine is present and ABI-compatible (probes once).</summary>
    public static bool IsAvailable => _available ??= Probe();
    private static bool? _available;

    private static bool Probe()
    {
        try { return nwdeck_abi_version() == ExpectedAbi; }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
        catch (BadImageFormatException) { return false; }
    }
}
