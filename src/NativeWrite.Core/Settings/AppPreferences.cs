using System.Text.Json;
using System.Text.Json.Serialization;
using NativeWrite.Core.Document;
using NativeWrite.Core.Ink;
using NativeWrite.Core.Input;
using NativeWrite.Core.Profiles;

namespace NativeWrite.Core.Settings;

public sealed record DocumentViewMemory(string Path, int PageIndex, float Zoom, float OffsetX, float OffsetY);
public sealed record RecentDocument(string Path, DocumentKind Kind, DateTime OpenedUtc);

/// <summary>What opening a PDF does: ask, write into the PDF itself, or annotate a copy (keeps a master PDF untouched).</summary>
public enum PdfOpenMode { Ask = 0, EditOriginal = 1, WorkOnCopy = 2 }

/// <summary>A remembered "open this PDF as …" choice for one file.</summary>
public sealed record PdfOpenChoice(string Path, PdfOpenMode Mode);

public sealed record ToolState(ArgbColor Color, float WidthMm, float Opacity);

public enum ScreenshotDestination { NewNote = 0, CurrentNote = 1 }
public enum ScreenshotLayout { FitToA4 = 0, MatchScreenshot = 1 }
public enum CaptureMode { CurrentDisplay = 0, ActiveWindow = 1, Region = 2, AllDisplays = 3 }

/// <summary>
/// Per-device application preferences (stored in %LocalAppData%, not in the portable library,
/// because device profile and paths are specific to this machine).
/// </summary>
public sealed class AppPreferences
{
    public int Version { get; set; } = 1;
    public bool OnboardingComplete { get; set; }
    public DeviceProfileKind Profile { get; set; } = DeviceProfileKind.Tablet;
    public Handedness Handedness { get; set; } = Handedness.Right;
    /// <summary>Extra toolbar scale on top of the profile (accessibility), 0.8 – 1.6.</summary>
    public double ToolbarScale { get; set; } = 1.0;
    /// <summary>Overrides; null = use profile default.</summary>
    public bool? FingerDrawing { get; set; }
    public bool? MouseDrawing { get; set; }
    public ToolbarPlacement? ToolbarPlacement { get; set; }
    public BarrelButtonAction BarrelButton { get; set; } = BarrelButtonAction.Eraser;
    public string PressureCurve { get; set; } = "normal";
    /// <summary>Library root. Null = default (Documents\NativeWrite).</summary>
    public string? LibraryPath { get; set; }

    public ToolKind ActiveTool { get; set; } = ToolKind.Ballpoint;
    public ToolKind LastPenTool { get; set; } = ToolKind.Ballpoint;
    public ToolKind LastEraser { get; set; } = ToolKind.StrokeEraser;
    public float EraserSizeMm { get; set; } = 6f;
    public bool LassoSelectsImages { get; set; } = true;
    public Dictionary<ToolKind, ToolState> Tools { get; set; } = DefaultTools();
    public List<ArgbColor> QuickColors { get; set; } = new()
    {
        ArgbColor.FromRgb(0x1A1A1A), ArgbColor.FromRgb(0x2463EB), ArgbColor.FromRgb(0xE5383B),
        ArgbColor.FromRgb(0x2A9D4B), ArgbColor.FromRgb(0xF4A100), ArgbColor.FromRgb(0x8E44AD),
    };
    public List<float> WidthPresetsMm { get; set; } = new() { 0.3f, 0.6f, 1.2f };
    public List<StrokeStyle> FavoritePens { get; set; } = new();

    public ScreenshotDestination ScreenshotDestination { get; set; } = ScreenshotDestination.NewNote;
    public ScreenshotLayout ScreenshotLayout { get; set; } = ScreenshotLayout.FitToA4;
    public CaptureMode DefaultCaptureMode { get; set; } = CaptureMode.CurrentDisplay;
    /// <summary>Play the screenshot muncher after a capture (taskbar, tray, floating button).</summary>
    public bool MunchAnimation { get; set; }
    public bool MunchSound { get; set; } = true;
    public NativeWrite.Core.Capture.MunchColor MunchColor { get; set; } = NativeWrite.Core.Capture.MunchColor.Blue;
    /// <summary>Global hotkey, e.g. "Ctrl+Alt+S".</summary>
    public string CaptureHotkey { get; set; } = "Ctrl+Alt+S";
    public bool StartCaptureWithWindows { get; set; }

    public PageSettings DefaultPageSettings { get; set; } = PageSettings.Default;
    /// <summary>Null = follow the Windows "animation effects" setting.</summary>
    public bool? ReduceMotion { get; set; }
    public bool ShowPerformanceOverlay { get; set; }

    public string? LastOpenNotePath { get; set; }

    /// <summary>Look for a newer NativeWrite release on GitHub when the app starts (at most twice a day).</summary>
    public bool CheckForUpdates { get; set; } = true;
    public DateTime? LastUpdateCheckUtc { get; set; }
    /// <summary>A release tag the user chose to skip ("Skip this version").</summary>
    public string? SkippedUpdate { get; set; }

    /// <summary>Show the handwriting toolbar when opening PDFs (pen writes either way).</summary>
    public bool PdfToolbarVisible { get; set; } = true;
    /// <summary>When opening a PDF without a remembered choice.</summary>
    public PdfOpenMode PdfOpenDefault { get; set; } = PdfOpenMode.Ask;
    /// <summary>Per-file choices ("remember for this PDF"; copies NativeWrite made are remembered as Edit).</summary>
    public List<PdfOpenChoice> PdfOpenChoices { get; set; } = new();

    /// <summary>The mode to use for <paramref name="path"/>: its remembered choice, else the default.</summary>
    public PdfOpenMode PdfModeFor(string path) =>
        PdfOpenChoices.FirstOrDefault(c => string.Equals(c.Path, path, StringComparison.OrdinalIgnoreCase))?.Mode ?? PdfOpenDefault;

    public void RememberPdfMode(string path, PdfOpenMode mode)
    {
        PdfOpenChoices.RemoveAll(c => string.Equals(c.Path, path, StringComparison.OrdinalIgnoreCase));
        if (mode != PdfOpenMode.Ask) PdfOpenChoices.Insert(0, new PdfOpenChoice(path, mode));
        if (PdfOpenChoices.Count > 500) PdfOpenChoices.RemoveRange(500, PdfOpenChoices.Count - 500);
    }

    /// <summary>
    /// Where "Work on a copy" puts the copy: next to the original (so OneDrive syncs it too),
    /// named "Worksheet (copy 3 Dec 2026).pdf", numbered if that name is taken.
    /// </summary>
    public static string PdfCopyPath(string original, DateTime now, Func<string, bool> exists, string? folder = null)
    {
        var dir = folder ?? System.IO.Path.GetDirectoryName(original) ?? ".";
        var stem = System.IO.Path.GetFileNameWithoutExtension(original);
        var baseName = $"{stem} (copy {now.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture)})";
        var candidate = System.IO.Path.Combine(dir, baseName + ".pdf");
        for (int i = 2; exists(candidate); i++) candidate = System.IO.Path.Combine(dir, $"{baseName} ({i}).pdf");
        return candidate;
    }

    /// <summary>Write handwriting and highlights into the PDF file itself shortly after each change.</summary>
    public bool AutoSavePdfs { get; set; } = true;
    /// <summary>Last page/zoom per external document (PDF, presentation), most recent first.</summary>
    public List<DocumentViewMemory> DocumentViews { get; set; } = new();
    /// <summary>Recently opened documents of every kind, most recent first.</summary>
    public List<RecentDocument> RecentDocuments { get; set; } = new();
    /// <summary>Preferred slide-show engine; null = automatic (PowerPoint when available).</summary>
    public string? PreferredPresentationEngine { get; set; }
    public bool PresenterViewOnSecondDisplay { get; set; } = true;
    /// <summary>Slide-show toolbar at the bottom (true) or top.</summary>
    public bool ShowToolbarAtBottom { get; set; } = true;

    public void RememberView(string path, ViewState view)
    {
        DocumentViews.RemoveAll(v => string.Equals(v.Path, path, StringComparison.OrdinalIgnoreCase));
        DocumentViews.Insert(0, new DocumentViewMemory(path, view.PageIndex, view.Zoom, view.OffsetX, view.OffsetY));
        if (DocumentViews.Count > 200) DocumentViews.RemoveRange(200, DocumentViews.Count - 200);
    }

    public ViewState? RecallView(string path) =>
        DocumentViews.FirstOrDefault(v => string.Equals(v.Path, path, StringComparison.OrdinalIgnoreCase)) is { } m
            ? new ViewState(m.PageIndex, m.Zoom, m.OffsetX, m.OffsetY) : null;

    public void TouchRecent(string path, DocumentKind kind)
    {
        RecentDocuments.RemoveAll(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase));
        RecentDocuments.Insert(0, new RecentDocument(path, kind, DateTime.UtcNow));
        if (RecentDocuments.Count > 50) RecentDocuments.RemoveRange(50, RecentDocuments.Count - 50);
    }
    public bool CleanShutdown { get; set; } = true;

    public static Dictionary<ToolKind, ToolState> DefaultTools() => new()
    {
        [ToolKind.Ballpoint] = new(ArgbColor.FromRgb(0x1A1A1A), 0.5f, 1f),
        [ToolKind.Fountain] = new(ArgbColor.FromRgb(0x1B2A6B), 0.8f, 1f),
        [ToolKind.Pencil] = new(ArgbColor.FromRgb(0x3C3C3C), 0.45f, 0.85f),
        [ToolKind.Marker] = new(ArgbColor.FromRgb(0xE5383B), 1.6f, 1f),
        [ToolKind.Highlighter] = new(ArgbColor.FromRgb(0xFFE14D), 5f, 0.38f),
    };

    public ToolState GetTool(ToolKind kind) =>
        Tools.TryGetValue(kind, out var s) ? s : DefaultTools().GetValueOrDefault(kind, new(ArgbColor.Black, 0.5f, 1f));

    public StrokeStyle StyleFor(ToolKind kind)
    {
        var t = GetTool(kind);
        return new StrokeStyle(kind, t.Color, t.WidthMm, t.Opacity);
    }

    public InputSettings BuildInputSettings()
    {
        var p = DeviceProfile.For(Profile).Input;
        return p with
        {
            TouchDraws = FingerDrawing ?? p.TouchDraws,
            MouseDraws = MouseDrawing ?? p.MouseDraws,
            BarrelButton = BarrelButton,
        };
    }

    public string Serialize() => JsonSerializer.Serialize(this, PreferencesJsonContext.Default.AppPreferences);

    public static AppPreferences Deserialize(string json)
    {
        var p = JsonSerializer.Deserialize(json, PreferencesJsonContext.Default.AppPreferences) ?? new AppPreferences();
        // Fill in tools added in newer versions.
        foreach (var (k, v) in DefaultTools()) p.Tools.TryAdd(k, v);
        return p;
    }
}

public sealed class ArgbColorJsonConverter : JsonConverter<ArgbColor>
{
    public override ArgbColor Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        ArgbColor.Parse(reader.GetString() ?? "#FF000000");
    public override void Write(Utf8JsonWriter writer, ArgbColor value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true,
    Converters = new[] { typeof(ArgbColorJsonConverter) })]
[JsonSerializable(typeof(AppPreferences))]
[JsonSerializable(typeof(PageSettings))]
[JsonSerializable(typeof(ViewState))]
public partial class PreferencesJsonContext : JsonSerializerContext { }
