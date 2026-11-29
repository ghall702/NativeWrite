using Windows.Storage.Pickers;

namespace NativeWrite.App.Services;

/// <summary>System file pickers, initialised with the window handle (required for desktop apps).</summary>
internal static class Pickers
{
    public static async Task<string?> PickImageAsync(nint hwnd)
    {
        var p = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary, ViewMode = PickerViewMode.Thumbnail };
        foreach (var ext in new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tif", ".tiff" }) p.FileTypeFilter.Add(ext);
        WinRT.Interop.InitializeWithWindow.Initialize(p, hwnd);
        var f = await p.PickSingleFileAsync();
        return f?.Path;
    }

    /// <summary>Notebooks, PDFs and presentations.</summary>
    public static async Task<string?> PickDocumentAsync(nint hwnd)
    {
        var p = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        foreach (var ext in new[] { ".pdf", ".pptx", ".ppt", ".ppsx", ".pps", ".potx", ".odp", ".nwnote" }) p.FileTypeFilter.Add(ext);
        WinRT.Interop.InitializeWithWindow.Initialize(p, hwnd);
        var f = await p.PickSingleFileAsync();
        return f?.Path;
    }

    public static async Task<string?> PickSaveAsync(nint hwnd, string suggestedName, string label, string extension)
    {
        var p = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, SuggestedFileName = suggestedName };
        p.FileTypeChoices.Add(label, new List<string> { extension });
        WinRT.Interop.InitializeWithWindow.Initialize(p, hwnd);
        var f = await p.PickSaveFileAsync();
        return f?.Path;
    }

    public static async Task<string?> PickFolderAsync(nint hwnd)
    {
        var p = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        p.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(p, hwnd);
        var f = await p.PickSingleFolderAsync();
        return f?.Path;
    }
}
