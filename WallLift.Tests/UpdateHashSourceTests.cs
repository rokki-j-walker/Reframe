using System;
using System.Threading;
using System.Threading.Tasks;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// UPD-04: the documented hash-source order is digest -> SHA256SUMS.txt ->
/// release notes, but the code applied the release-notes regex first and only
/// consulted SHA256SUMS.txt when <c>ExpectedSha256</c> was still null. A
/// stale or foreign 64-hex string in the notes therefore won over the checksum
/// file CI publishes, and the update was rejected forever (fail-closed DoS
/// that only a release edit could fix).
/// </summary>
public class UpdateHashSourceTests
{
    private const string NotesHash =
        "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string SumsHash =
        "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private const string DigestHash =
        "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";

    private const string Installer =
        "WallLift-9.9.9-setup-windows-x64.exe";

    /// <summary>Builds a minimal GitHub "latest release" payload.</summary>
    private static string ReleaseJson(string body, bool includeSums, string? digest = null)
    {
        var notes = System.Text.Json.JsonSerializer.Serialize(body);
        var json = "{\"tag_name\":\"v9.9.9\",\"body\":" + notes + ",\"assets\":[";
        if (includeSums)
        {
            json += "{\"name\":\"SHA256SUMS.txt\"," +
                    "\"browser_download_url\":\"https://example.invalid/SHA256SUMS.txt\"},";
        }

        json += "{\"name\":\"" + Installer + "\"," +
                "\"browser_download_url\":\"https://example.invalid/" + Installer + "\"," +
                "\"size\":12345";
        if (digest is not null) json += ",\"digest\":\"" + digest + "\"";
        json += "}]}";
        return json;
    }

    private static Func<string, string, CancellationToken, Task<string?>> FixedSums(string? hash)
        => (_, _, _) => Task.FromResult(hash);

    [Fact]
    public async Task ChecksumsFileWinsOverReleaseNotes()
    {
        // AC of UPD-04, verbatim: with a SHA256SUMS.txt asset *and* a
        // "sha256:" line in the notes present at the same time, the source
        // must be the checksums file — not the free text.
        var json = ReleaseJson("Release.\nsha256: " + NotesHash, includeSums: true);

        var info = await UpdateChecker.ParseReleaseJsonAsync(json, FixedSums(SumsHash));

        Assert.NotNull(info);
        Assert.Equal("checksums-file", info!.HashSource);
        Assert.Equal(SumsHash, info.ExpectedSha256);
        Assert.Equal(12345, info.Size);
        Assert.Equal("https://example.invalid/" + Installer, info.DownloadUrl);
    }

    [Fact]
    public async Task SumsFileIsActuallyConsultedForTheInstaller()
    {
        // The lookup must happen with the sums URL and our installer name —
        // not be skipped because the notes already produced a hash.
        string? gotSumsUrl = null;
        string? gotInstaller = null;
        var json = ReleaseJson("sha256: " + NotesHash, includeSums: true);

        Func<string, string, CancellationToken, Task<string?>> reader = (sumsUrl, installer, _) =>
        {
            gotSumsUrl = sumsUrl;
            gotInstaller = installer;
            return Task.FromResult<string?>(SumsHash);
        };

        var info = await UpdateChecker.ParseReleaseJsonAsync(json, reader);

        Assert.NotNull(info);
        Assert.Equal("checksums-file", info!.HashSource);
        Assert.Equal("https://example.invalid/SHA256SUMS.txt", gotSumsUrl);
        Assert.Equal("https://example.invalid/" + Installer, gotInstaller);
    }

    [Fact]
    public async Task AssetDigestWinsOverEverything()
    {
        var json = ReleaseJson(
            "sha256: " + NotesHash, includeSums: true,
            digest: "sha256:" + DigestHash);

        var info = await UpdateChecker.ParseReleaseJsonAsync(json, FixedSums(SumsHash));

        Assert.NotNull(info);
        Assert.Equal("asset-digest", info!.HashSource);
        Assert.Equal(DigestHash, info.ExpectedSha256);
    }

    [Fact]
    public async Task ReleaseNotesAreTheLastResort()
    {
        // No digest, no SHA256SUMS.txt: the notes are the only source left.
        var json = ReleaseJson("Fixed things. sha256: " + NotesHash, includeSums: false);

        var info = await UpdateChecker.ParseReleaseJsonAsync(json, FixedSums(SumsHash));

        Assert.NotNull(info);
        Assert.Equal("release-notes", info!.HashSource);
        Assert.Equal(NotesHash, info.ExpectedSha256);
    }

    [Fact]
    public async Task MissingSumsHashFallsBackToTheNotes()
    {
        // The file exists but carries no line for our installer — notes must
        // still be usable, otherwise a sums-file typo bricks the update.
        var json = ReleaseJson("sha256: " + NotesHash, includeSums: true);

        var info = await UpdateChecker.ParseReleaseJsonAsync(json, FixedSums(null));

        Assert.NotNull(info);
        Assert.Equal("release-notes", info!.HashSource);
        Assert.Equal(NotesHash, info.ExpectedSha256);
    }

    [Fact]
    public async Task ReleaseWithoutAnyHashSourceStaysEmpty()
    {
        var json = ReleaseJson("No checksum here.", includeSums: false);

        var info = await UpdateChecker.ParseReleaseJsonAsync(json, FixedSums(null));

        Assert.NotNull(info);
        Assert.Equal("", info!.HashSource);
        Assert.Null(info.ExpectedSha256);
    }

    [Fact]
    public async Task AnOlderOrSameVersionIsNotEvenParsed()
    {
        // IsNewer must still gate the payload: no tag match -> null, and the
        // sums reader must not be called for a non-update.
        var called = false;
        Func<string, string, CancellationToken, Task<string?>> reader = (_, _, _) =>
        {
            called = true;
            return Task.FromResult<string?>(SumsHash);
        };

        var same = ReleaseJson("sha256: " + NotesHash, includeSums: true)
            .Replace("v9.9.9", "v" + UpdateChecker.CurrentVersion);

        Assert.Null(await UpdateChecker.ParseReleaseJsonAsync(same, reader));
        Assert.False(called, "a non-update release must not trigger the sums download");
    }

    [Fact]
    public async Task NotAReleasePayloadAtAllReturnsNull()
    {
        Assert.Null(await UpdateChecker.ParseReleaseJsonAsync("{\"message\":\"rate limited\"}", null));
        Assert.Null(await UpdateChecker.ParseReleaseJsonAsync("[]", null));
        Assert.Null(await UpdateChecker.ParseReleaseJsonAsync("{\"tag_name\":\"  \"}", null));
    }
}
