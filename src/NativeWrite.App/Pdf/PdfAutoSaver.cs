using Microsoft.UI.Dispatching;
using NativeWrite.App.Services;
using NativeWrite.Pdf;

namespace NativeWrite.App.Pdf;

internal enum PdfSaveStatus { Saved, Pending, Saving, ReadOnly, Conflict, Failed, Off }

/// <summary>
/// Saves handwriting and highlights straight into the open PDF shortly after you stop writing,
/// so the file itself (e.g. a worksheet in OneDrive) always has your changes and syncs to other
/// devices. Writes happen off the UI thread with an atomic replace; never while ink is loading;
/// never over a version another device or app saved meanwhile (that becomes a choice for the user).
/// </summary>
internal sealed class PdfAutoSaver : IDisposable
{
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(1.5);   // after the last change
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(8);   // even while writing continuously
    private static readonly int[] LockedRetryMs = { 300, 1000, 2500 };   // OneDrive/antivirus briefly holding the file

    private readonly PdfSession _session;
    private readonly DispatcherQueueTimer _timer;
    private DateTime? _firstPending;
    private bool _saving, _again, _disposed;

    public PdfAutoSaver(PdfSession session, DispatcherQueue queue, bool enabled)
    {
        _session = session;
        _timer = queue.CreateTimer();
        _timer.IsRepeating = false;
        _timer.Tick += async (_, _) => await SaveNowAsync();
        Enabled = enabled;
        Status = !enabled ? PdfSaveStatus.Off : session.CanSaveInPlace ? PdfSaveStatus.Saved : PdfSaveStatus.ReadOnly;
    }

    public bool Enabled { get; set; }
    public PdfSaveStatus Status { get; private set; }
    public string? Detail { get; private set; }
    public event Action? StatusChanged;

    /// <summary>Call after every change to ink, highlights or pages.</summary>
    public void NotifyChanged()
    {
        if (!Enabled || _disposed || Status is PdfSaveStatus.Conflict or PdfSaveStatus.ReadOnly) return;
        if (!_session.HasUnsavedChanges) { Set(PdfSaveStatus.Saved); return; }
        var now = DateTime.UtcNow;
        _firstPending ??= now;
        Set(_saving ? PdfSaveStatus.Saving : PdfSaveStatus.Pending);
        var due = _firstPending.Value + MaxWait - now;
        _timer.Stop();
        _timer.Interval = due < Quiet ? (due > TimeSpan.Zero ? due : TimeSpan.FromMilliseconds(1)) : Quiet;
        _timer.Start();
    }

    /// <summary>Saves now if there is anything to save. True when the file on disk is up to date.</summary>
    public async Task<bool> SaveNowAsync()
    {
        _timer.Stop();
        if (_disposed) return false;
        if (!_session.HasUnsavedChanges) { _firstPending = null; Set(PdfSaveStatus.Saved); return true; }
        if (!_session.CanSaveInPlace) { Set(PdfSaveStatus.ReadOnly, "This PDF is read-only. Use Save as… to keep your changes."); return false; }
        if (Status == PdfSaveStatus.Conflict) return false;
        if (_saving) { _again = true; return false; }

        var snap = _session.CaptureForSave();
        if (snap is null) { Retry(300); return false; } // ink still loading for a page

        _saving = true;
        Set(PdfSaveStatus.Saving);
        try
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    await Task.Run(() => _session.Save(snap, checkDisk: true));
                    break;
                }
                catch (IOException ex) when (ex is not PdfChangedOnDiskException and not PdfSaveRetryException && IsLocked(ex) && attempt < LockedRetryMs.Length)
                {
                    await Task.Delay(LockedRetryMs[attempt]);
                }
            }
            _firstPending = null;
            Set(PdfSaveStatus.Saved);
            Log.Info($"Autosaved {_session.Title}");
            return !_session.HasUnsavedChanges || await AgainAsync();
        }
        catch (PdfSaveRetryException) { Retry(300); return false; }
        catch (PdfChangedOnDiskException ex)
        {
            Set(PdfSaveStatus.Conflict, ex.Message);
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            Set(PdfSaveStatus.ReadOnly, "NativeWrite isn't allowed to change this file. Use Save as… to keep your changes.");
            return false;
        }
        catch (Exception ex)
        {
            Log.Error("PDF autosave failed", ex);
            Set(PdfSaveStatus.Failed, ex.Message);
            Retry(5000);
            return false;
        }
        finally
        {
            _saving = false;
            if (_again) { _again = false; NotifyChanged(); }
        }
    }

    private async Task<bool> AgainAsync()
    {
        // Writing continued while we saved: save those strokes too (normal debounce).
        NotifyChanged();
        await Task.CompletedTask;
        return false;
    }

    /// <summary>After the user chose to overwrite the other version, saving resumes.</summary>
    public async Task<bool> OverwriteAsync()
    {
        _session.AcceptDiskVersion();
        Set(PdfSaveStatus.Pending);
        return await SaveNowAsync();
    }

    /// <summary>The PDF now lives at a new path (Save as / keep both): resume normal autosave there.</summary>
    public void Reset()
    {
        _firstPending = null;
        Set(!Enabled ? PdfSaveStatus.Off : _session.CanSaveInPlace ? PdfSaveStatus.Saved : PdfSaveStatus.ReadOnly);
        NotifyChanged();
    }

    private void Retry(int ms)
    {
        if (_disposed) return;
        _timer.Stop();
        _timer.Interval = TimeSpan.FromMilliseconds(ms);
        _timer.Start();
    }

    // ERROR_SHARING_VIOLATION (32) / ERROR_LOCK_VIOLATION (33) / ERROR_USER_MAPPED_FILE (1224)
    private static bool IsLocked(IOException ex) => (ex.HResult & 0xFFFF) is 32 or 33 or 1224;

    private void Set(PdfSaveStatus s, string? detail = null)
    {
        if (Status == s && Detail == detail) return;
        Status = s;
        Detail = detail;
        StatusChanged?.Invoke();
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Stop();
    }
}
