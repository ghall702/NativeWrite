using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace NativeWrite.Core.Updates;

public sealed record ReleaseAsset(string Name, string Url, long Size, string? Sha256);

/// <summary>
/// A NativeWrite release as published by CI on GitHub (tag v0.1.N, setup .exe per architecture,
/// each asset with a SHA-256 digest). Parsing and decisions are pure so they are unit-tested; the
/// app does the HTTP, the download and launching the installer (App/Services/Updater.cs).
/// </summary>
public sealed record ReleaseInfo(string Tag, Version Version, string PageUrl, string Notes, IReadOnlyList<ReleaseAsset> Assets)
{
    public const string LatestReleaseApi = "https://api.github.com/repos/ghall702/NativeWrite/releases/latest";

    /// <summary>Parses the GitHub "latest release" JSON; null when it isn't a usable NativeWrite release.</summary>
    public static ReleaseInfo? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("draft", out var draft) && draft.GetBoolean()) return null;
            var tag = root.GetProperty("tag_name").GetString() ?? "";
            if (!TryParseVersion(tag, out var version)) return null;
            var assets = new List<ReleaseAsset>();
            if (root.TryGetProperty("assets", out var arr))
                foreach (var a in arr.EnumerateArray())
                {
                    string? digest = a.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
                    string? sha = digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest[7..].ToLowerInvariant() : null;
                    assets.Add(new ReleaseAsset(a.GetProperty("name").GetString() ?? "", a.GetProperty("browser_download_url").GetString() ?? "",
                        a.TryGetProperty("size", out var sz) ? sz.GetInt64() : 0, sha));
                }
            return new ReleaseInfo(tag, version,
                root.TryGetProperty("html_url", out var u) ? u.GetString() ?? "" : "",
                root.TryGetProperty("body", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString() ?? "" : "",
                assets);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { return null; }
    }

    /// <summary>"v0.1.13" / "0.1.13" → 0.1.13.</summary>
    public static bool TryParseVersion(string tag, out Version version)
    {
        var t = tag.Trim().TrimStart('v', 'V');
        int dash = t.IndexOfAny(new[] { '-', '+' });
        if (dash >= 0) t = t[..dash];
        if (Version.TryParse(t, out var v)) { version = Normalize(v); return true; }
        version = new Version(0, 0, 0);
        return false;
    }

    private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    public bool IsNewerThan(Version current) => Version > Normalize(current);

    /// <summary>The setup .exe for this machine's architecture (x64 / arm64), only if it has a digest to verify.</summary>
    public ReleaseAsset? InstallerFor(Architecture arch)
    {
        string suffix = arch == Architecture.Arm64 ? "-arm64-setup.exe" : "-x64-setup.exe";
        return Assets.FirstOrDefault(a => a.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && a.Sha256 is { Length: 64 });
    }

    /// <summary>True when the downloaded file matches the digest GitHub published for the asset.</summary>
    public static bool Verify(ReleaseAsset asset, string filePath)
    {
        if (asset.Sha256 is null) return false;
        using var fs = File.OpenRead(filePath);
        var hash = Convert.ToHexStringLower(SHA256.HashData(fs));
        return string.Equals(hash, asset.Sha256, StringComparison.OrdinalIgnoreCase);
    }
}
