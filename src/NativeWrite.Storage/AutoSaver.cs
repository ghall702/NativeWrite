using System.Diagnostics;
using NativeWrite.Core.Diagnostics;
using NativeWrite.Core.Document;

namespace NativeWrite.Storage;

/// <summary>
/// Debounced background autosave. Snapshots are taken on the UI thread (O(pages), no copying
/// of ink because content is immutable) and written on a worker thread, so writing never
/// stalls the pen. A failed save re-marks the snapshot dirty and is retried.
/// </summary>
public sealed class AutoSaver : IAsyncDisposable
{
    private readonly NoteDocument _doc;
    private readonly NoteFile _file;
    private readonly Action<Action> _ui;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly Timer _timer;
    private DateTime? _dirtySince;
    private bool _disposed;

    public AutoSaver(NoteDocument doc, NoteFile file, Action<Action> uiDispatcher)
    {
        _doc = doc;
        _file = file;
        _ui = uiDispatcher;
        _timer = new Timer(_ => _ui(SaveFromUi), null, Timeout.Infinite, Timeout.Infinite);
        _doc.Changed += OnChanged;
    }

    public TimeSpan IdleDelay { get; init; } = TimeSpan.FromMilliseconds(1200);
    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromSeconds(5);

    public event Action<TimeSpan>? Saved;
    public event Action<Exception>? SaveFailed;

    public bool IsSaving => _writeLock.CurrentCount == 0;

    private void OnChanged(DocumentChange _)
    {
        if (_disposed) return;
        var now = DateTime.UtcNow;
        _dirtySince ??= now;
        var due = now - _dirtySince.Value >= MaxDelay ? TimeSpan.Zero : IdleDelay;
        _timer.Change(due, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Called on the UI thread.</summary>
    private void SaveFromUi()
    {
        if (_disposed || !_doc.IsDirty) return;
        _dirtySince = null;
        var snap = _doc.TakeSnapshot();
        _ = Task.Run(() => WriteAsync(snap));
    }

    private async Task WriteAsync(DocumentSnapshot snap)
    {
        await _writeLock.WaitAsync().ConfigureAwait(false);
        var sw = Stopwatch.StartNew();
        try
        {
            _file.Save(snap);
            PerfStats.SaveMs.Add(sw.Elapsed.TotalMilliseconds);
            Saved?.Invoke(sw.Elapsed);
        }
        catch (Exception ex)
        {
            _ui(() =>
            {
                _doc.RestoreDirty(snap);
                OnChanged(default);
            });
            SaveFailed?.Invoke(ex);
        }
        finally { _writeLock.Release(); }
    }

    /// <summary>Saves immediately and waits. Call on the UI thread (close, suspend, switching notes).</summary>
    public async Task FlushAsync()
    {
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
        _dirtySince = null;
        if (_doc.IsDirty)
        {
            var snap = _doc.TakeSnapshot();
            await Task.Run(() => WriteAsync(snap)).ConfigureAwait(true);
        }
        // Wait for any in-flight write.
        await _writeLock.WaitAsync().ConfigureAwait(true);
        _writeLock.Release();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        await FlushAsync();
        _disposed = true;
        _doc.Changed -= OnChanged;
        await _timer.DisposeAsync();
    }
}
