using Microsoft.UI.Xaml;
using NativeWrite.Core.Settings;
using NativeWrite.Storage;

namespace NativeWrite.App.Shell;

/// <summary>Services the window offers to views (keeps views decoupled from the window).</summary>
public interface IShell
{
    AppPreferences Prefs { get; }
    NoteLibrary Library { get; }
    nint Hwnd { get; }
    XamlRoot XamlRoot { get; }
    double CaptionButtonsWidth { get; }
    bool IsFullScreen { get; }
    void SavePreferences();
    void SetTitleBarDragRegion(UIElement element);
    void SetFullScreen(bool on);
    Task ShowLibraryAsync();
    Task OpenNoteAsync(string path);
    void ShowSettings();
    void LaunchCapture(CaptureMode? mode);
}
