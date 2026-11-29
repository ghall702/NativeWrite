namespace NativeWrite.Storage;

public sealed record RelocationResult(int FilesCopied, long BytesCopied, string NewRoot);

/// <summary>
/// Moves the whole library to a new folder (another drive, a USB stick, a synced folder).
/// Copies first, verifies every file, and only then removes the originals, so an interruption
/// never loses notes.
/// </summary>
public static class LibraryRelocator
{
    public static async Task<RelocationResult> MoveAsync(string oldRoot, string newRoot, bool deleteOriginal,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        oldRoot = Path.GetFullPath(oldRoot);
        newRoot = Path.GetFullPath(newRoot);
        if (string.Equals(oldRoot.TrimEnd(Path.DirectorySeparatorChar), newRoot.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            return new RelocationResult(0, 0, newRoot);
        if (newRoot.StartsWith(oldRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The new location cannot be inside the current library.");

        Directory.CreateDirectory(newRoot);
        var files = Directory.Exists(oldRoot)
            ? Directory.EnumerateFiles(oldRoot, "*", SearchOption.AllDirectories)
                .Where(f => !Path.GetFileName(f).EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
                            && !f.EndsWith("-journal", StringComparison.OrdinalIgnoreCase)).ToList()
            : new List<string>();
        long total = files.Sum(f => new FileInfo(f).Length), done = 0;
        int count = 0;

        foreach (var src in files)
        {
            ct.ThrowIfCancellationRequested();
            var rel = Path.GetRelativePath(oldRoot, src);
            var dst = Path.Combine(newRoot, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            if (File.Exists(dst)) dst = Path.Combine(Path.GetDirectoryName(dst)!,
                $"{Path.GetFileNameWithoutExtension(dst)} (moved){Path.GetExtension(dst)}");
            await using (var i = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, true))
            await using (var o = new FileStream(dst, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, true))
                await i.CopyToAsync(o, ct);
            File.SetCreationTimeUtc(dst, File.GetCreationTimeUtc(src));
            File.SetLastWriteTimeUtc(dst, File.GetLastWriteTimeUtc(src));
            if (new FileInfo(dst).Length != new FileInfo(src).Length)
                throw new IOException($"Verification failed for {rel}; the original library was left untouched.");
            done += new FileInfo(src).Length;
            count++;
            progress?.Report(total == 0 ? 1 : (double)done / total);
        }

        if (deleteOriginal && Directory.Exists(oldRoot))
        {
            foreach (var f in files) File.Delete(f);
            foreach (var d in Directory.EnumerateDirectories(oldRoot, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
                if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d);
            if (!Directory.EnumerateFileSystemEntries(oldRoot).Any()) Directory.Delete(oldRoot);
        }
        return new RelocationResult(count, done, newRoot);
    }
}
