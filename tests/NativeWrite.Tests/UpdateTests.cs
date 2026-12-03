using System.Runtime.InteropServices;
using System.Security.Cryptography;
using NativeWrite.Core.Updates;

namespace NativeWrite.Tests;

public class UpdateTests
{
    private static string ReleaseJson(string tag, string x64Digest, bool armDigest = true) => $$"""
    {
      "tag_name": "{{tag}}", "draft": false, "prerelease": false,
      "html_url": "https://github.com/ghall702/NativeWrite/releases/tag/{{tag}}",
      "body": "Which file do I need?",
      "assets": [
        { "name": "NativeWrite-0.1.20-arm64-portable.zip", "browser_download_url": "https://example.invalid/a.zip", "size": 10, "digest": "sha256:{{new string('a', 64)}}" },
        { "name": "NativeWrite-0.1.20-arm64-setup.exe", "browser_download_url": "https://example.invalid/arm.exe", "size": 20{{(armDigest ? $", \"digest\": \"sha256:{new string('b', 64)}\"" : "")}} },
        { "name": "NativeWrite-0.1.20-x64-setup.exe", "browser_download_url": "https://example.invalid/x64.exe", "size": 30, "digest": "{{x64Digest}}" }
      ]
    }
    """;

    [Fact]
    public void ParsesGitHubRelease_AndPicksTheInstallerForThisMachine()
    {
        var r = ReleaseInfo.Parse(ReleaseJson("v0.1.20", "sha256:" + new string('C', 64)))!;
        Assert.Equal(new Version(0, 1, 20), r.Version);
        Assert.Equal("https://github.com/ghall702/NativeWrite/releases/tag/v0.1.20", r.PageUrl);
        Assert.Equal("https://example.invalid/x64.exe", r.InstallerFor(Architecture.X64)!.Url);
        Assert.Equal(new string('c', 64), r.InstallerFor(Architecture.X64)!.Sha256); // normalised to lower case
        Assert.Equal("https://example.invalid/arm.exe", r.InstallerFor(Architecture.Arm64)!.Url);
        // No digest → nothing to verify → not offered as an in-app install.
        Assert.Null(ReleaseInfo.Parse(ReleaseJson("v0.1.20", "", armDigest: false))!.InstallerFor(Architecture.Arm64));
    }

    [Theory]
    [InlineData("v0.1.14", "0.1.13", true)]
    [InlineData("v0.1.13", "0.1.13", false)]
    [InlineData("v0.1.9", "0.1.13", false)]     // numeric, not text, comparison
    [InlineData("v0.2.0", "0.1.99", true)]
    [InlineData("v1.0.0-beta+abc", "0.9.0", true)]
    public void ComparesVersions(string tag, string current, bool newer)
    {
        var r = ReleaseInfo.Parse(ReleaseJson(tag, "sha256:" + new string('c', 64)))!;
        Assert.Equal(newer, r.IsNewerThan(Version.Parse(current)));
        Assert.Equal(newer, r.IsNewerThan(new Version(Version.Parse(current).Major, Version.Parse(current).Minor, Version.Parse(current).Build, 0)));
    }

    [Fact]
    public void RejectsGarbageAndDrafts()
    {
        Assert.Null(ReleaseInfo.Parse("not json"));
        Assert.Null(ReleaseInfo.Parse("""{ "message": "Not Found" }"""));
        Assert.Null(ReleaseInfo.Parse("""{ "tag_name": "nightly", "assets": [] }"""));
        Assert.Null(ReleaseInfo.Parse("""{ "tag_name": "v9.9.9", "draft": true, "assets": [] }"""));
    }

    [Fact]
    public void VerifiesTheDownloadAgainstThePublishedDigest()
    {
        var file = Path.Combine(TestUtil.TempDir(), "setup.exe");
        File.WriteAllBytes(file, "installer bytes"u8.ToArray());
        var good = Convert.ToHexStringLower(SHA256.HashData("installer bytes"u8.ToArray()));
        Assert.True(ReleaseInfo.Verify(new ReleaseAsset("setup.exe", "", 0, good), file));
        Assert.False(ReleaseInfo.Verify(new ReleaseAsset("setup.exe", "", 0, new string('0', 64)), file));
        Assert.False(ReleaseInfo.Verify(new ReleaseAsset("setup.exe", "", 0, null), file));
    }

    [Fact]
    public void RealLatestReleaseShape_IsUnderstood()
    {
        // Shape of the actual CI release (v0.1.13): tag, four assets with sha256 digests.
        var json = """{"tag_name":"v0.1.13","draft":false,"html_url":"https://github.com/ghall702/NativeWrite/releases/tag/v0.1.13","body":"x","assets":[{"name":"NativeWrite-0.1.13-x64-setup.exe","browser_download_url":"https://github.com/ghall702/NativeWrite/releases/download/v0.1.13/NativeWrite-0.1.13-x64-setup.exe","size":82447104,"digest":"sha256:301f91d8ccdf5be983cb811ff9a4d36da9b700f977ab36ab9e13a0a5f9af452f"}]}""";
        var r = ReleaseInfo.Parse(json)!;
        Assert.Equal(82447104, r.InstallerFor(Architecture.X64)!.Size);
    }
}
