using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// REL-36: a download took <c>Content-Length ?? info.Size ?? 0</c> at face
/// value — no cap while writing, no free-space preflight before starting, and
/// a full disk surfaced as an IOException that the retry loop retried three
/// times.
/// </summary>
public class DownloadLimitTests
{
    [Theory]
    [InlineData(100, 102)]              // +2 %
    [InlineData(1000, 1020)]
    [InlineData(50, 51)]
    [InlineData(0, 0)]                  // unknown size: no cap
    [InlineData(-1, 0)]                 // bogus size: no cap, never a negative one
    public void CapIsTheExpectedSizePlusTwoPercent(long expected, long cap)
    {
        Assert.Equal(cap, UpdateChecker.DownloadLimit(expected));
    }

    [Fact]
    public void CapSaturatesInsteadOfWrapping()
    {
        Assert.Equal(long.MaxValue, UpdateChecker.DownloadLimit(long.MaxValue));
    }

    [Fact]
    public async Task StreamBeyondTheDeclaredSizeIsAbortedWithALocalizedError()
    {
        // AC of REL-36: a peer that sends more than expected stops the copy
        // with a localized key instead of writing an unbounded file.
        using var input = new MemoryStream(new byte[64 * 1024]);
        using var output = new MemoryStream();

        var ex = await Assert.ThrowsAsync<UserMessageException>(() =>
            UpdateChecker.CopyCappedAsync(input, output, expectedBytes: 1000,
                "update.error.too_large", "update.error.download_stalled",
                TimeSpan.FromSeconds(5), null, CancellationToken.None));

        Assert.Equal("update.error.too_large", ex.Key);
        Assert.Contains(ex.Args, a => a.Key == "expected" && Equals(a.Value, 1000L));
        // Nothing beyond the cap may reach the disk.
        Assert.True(output.Length <= UpdateChecker.DownloadLimit(1000),
            $"wrote {output.Length} bytes, over the cap");
    }

    [Fact]
    public async Task AiDownloadsUseTheSameCapWithTheirOwnKey()
    {
        using var input = new MemoryStream(new byte[64 * 1024]);
        using var output = new MemoryStream();

        var ex = await Assert.ThrowsAsync<UserMessageException>(() =>
            UpdateChecker.CopyCappedAsync(input, output, expectedBytes: 1000,
                "assets.error.too_large", "assets.error.download_stalled",
                TimeSpan.FromSeconds(5), null, CancellationToken.None));

        Assert.Equal("assets.error.too_large", ex.Key);
    }

    [Fact]
    public async Task AStreamWithinTheLimitIsWrittenCompletely()
    {
        var payload = new byte[1000];
        new Random(7).NextBytes(payload);
        using var input = new MemoryStream(payload);
        using var output = new MemoryStream();
        long reported = -1;

        var done = await UpdateChecker.CopyCappedAsync(input, output, expectedBytes: 1000,
            "update.error.too_large", "update.error.download_stalled",
            TimeSpan.FromSeconds(5), bytes => reported = bytes, CancellationToken.None);

        Assert.Equal(1000, done);
        Assert.Equal(1000, output.Length);
        Assert.Equal(1000, reported);
        Assert.Equal(payload, output.ToArray());
    }

    [Fact]
    public async Task AnUnknownSizeLeavesTheStreamUnbounded()
    {
        // 0 = "nothing declared": the idle timeout stays the only bound, as
        // documented — the hash check rejects a wrong payload afterwards.
        using var input = new MemoryStream(new byte[64 * 1024]);
        using var output = new MemoryStream();

        var done = await UpdateChecker.CopyCappedAsync(input, output, expectedBytes: 0,
            "update.error.too_large", "update.error.download_stalled",
            TimeSpan.FromSeconds(5), null, CancellationToken.None);

        Assert.Equal(64 * 1024, done);
        Assert.Equal(64 * 1024, output.Length);
    }

    [Fact]
    public void BothDownloadersRouteTheirCopyThroughTheCappedRoutine()
    {
        // Source-level guard: neither service may keep its own uncapped loop.
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "WallLift.csproj")))
            root = Path.GetDirectoryName(root);
        Assert.NotNull(root);

        var update = File.ReadAllText(Path.Combine(root!, "Services", "UpdateChecker.cs"));
        var assets = File.ReadAllText(Path.Combine(root!, "Services", "AiAssetsService.cs"));

        Assert.Contains("CopyCappedAsync(input, output, expected", update);
        Assert.Contains("UpdateChecker.CopyCappedAsync(input, output, declared", assets);
        Assert.DoesNotContain("while (true)", assets);   // the copy loop lives in one place now
    }
}

/// <summary>
/// REL-36 preflight: the free-space probe runs before the first byte is
/// written (it localizes its detail, hence the localization collection).
/// </summary>
[Collection(LocalizationCollection.Name)]
public class DownloadPreflightTests : IDisposable
{
    public DownloadPreflightTests() => LocalizationService.Load("en");

    public void Dispose() => LocalizationService.Load("en");

    [Fact]
    public void ImpossibleRequirementIsRejectedWithAKey()
    {
        var target = Path.Combine(Path.GetTempPath(), "WallLift-preflight-test.exe");

        var ex = Assert.Throws<UserMessageException>(() =>
            UpdateChecker.EnsureDownloadSpace(target, long.MaxValue, "update.error.no_space"));

        Assert.Equal("update.error.no_space", ex.Key);
    }

    [Fact]
    public void AiPreflightUsesItsOwnKey()
    {
        var target = Path.Combine(Path.GetTempPath(), "ai-asset.preflight");

        var ex = Assert.Throws<UserMessageException>(() =>
            UpdateChecker.EnsureDownloadSpace(target, long.MaxValue, "assets.error.no_space"));

        Assert.Equal("assets.error.no_space", ex.Key);
    }

    [Fact]
    public void ModestRequirementPasses()
    {
        var target = Path.Combine(Path.GetTempPath(), "WallLift-preflight-test.exe");

        UpdateChecker.EnsureDownloadSpace(target, 1024, "update.error.no_space");
    }

    [Fact]
    public void UnknownSizeSkipsTheProbe()
    {
        // Nothing declared -> nothing to probe (documented for REL-36).
        UpdateChecker.EnsureDownloadSpace(
            Path.Combine(Path.GetTempPath(), "WallLift-preflight-test.exe"), 0,
            "update.error.no_space");
    }

    [Fact]
    public void BothDownloadsDeclareTheirPreflight()
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "WallLift.csproj")))
            root = Path.GetDirectoryName(root);
        Assert.NotNull(root);

        var update = File.ReadAllText(Path.Combine(root!, "Services", "UpdateChecker.cs"));
        var assets = File.ReadAllText(Path.Combine(root!, "Services", "AiAssetsService.cs"));

        Assert.Contains("EnsureDownloadSpace(destinationPath, info.Size, \"update.error.no_space\")", update);
        Assert.Contains("UpdateChecker.EnsureDownloadSpace(targetPath, declared, \"assets.error.no_space\")", assets);
        // The full-disk IOException must not be classified as transient any more.
        Assert.Contains("!IsDiskFull(io)", update);
        Assert.Contains("!UpdateChecker.IsDiskFull(io)", assets);
    }
}
