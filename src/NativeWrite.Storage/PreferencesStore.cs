using NativeWrite.Core.Settings;

namespace NativeWrite.Storage;

public static class PreferencesStore
{
    public static AppPreferences Load(string? path = null)
    {
        path ??= AppPaths.PreferencesFile;
        try
        {
            return File.Exists(path) ? AppPreferences.Deserialize(File.ReadAllText(path)) : new AppPreferences();
        }
        catch (Exception)
        {
            // Corrupt preferences must never prevent startup; keep a copy for diagnosis.
            try { File.Copy(path, path + ".corrupt", overwrite: true); } catch { }
            return new AppPreferences();
        }
    }

    public static void Save(AppPreferences prefs, string? path = null) =>
        AtomicFile.WriteAllText(path ?? AppPaths.PreferencesFile, prefs.Serialize());
}
