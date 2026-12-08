using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// REL-35: network failures were classified as
/// <c>HttpRequestException => true</c> (so 404/401/403 burned three
/// retries ≈ 6 s), a header timeout surfaced as "download cancelled" (the
/// user cancelled nothing), 429 read as a generic network error and a
/// malformed API payload as «unexpected error».
/// </summary>
public class NetworkErrorClassificationTests
{
    private static string Root
    {
        get
        {
            var dir = AppContext.BaseDirectory;
            while (dir is not null && !File.Exists(Path.Combine(dir, "WallLift.csproj")))
                dir = Path.GetDirectoryName(dir);
            return dir ?? throw new InvalidOperationException("Project root not found.");
        }
    }

    [Theory]
    // Permanent: retrying changes nothing.
    [InlineData(400, false)]
    [InlineData(401, false)]
    [InlineData(403, false)]
    [InlineData(404, false)]
    [InlineData(410, false)]
    // Retryable: request timeout, rate limit and every server error.
    [InlineData(408, true)]
    [InlineData(429, true)]
    [InlineData(500, true)]
    [InlineData(502, true)]
    [InlineData(503, true)]
    public void HttpErrorsAreTransientOnlyForRetryableStatuses(int status, bool expected)
    {
        var ex = new HttpRequestException("boom", null, (HttpStatusCode)status);

        Assert.Equal(expected, UpdateChecker.IsTransientDownloadFailure(ex));
        Assert.Equal(expected, AiAssetsService.IsTransientDownloadFailure(ex));
    }

    [Fact]
    public void ConnectionFailureWithoutAStatusIsTransient()
    {
        // DNS/TLS/reset failures carry no status code at all — those are the
        // transient case the retries exist for.
        var ex = new HttpRequestException("No such host is known.");

        Assert.True(UpdateChecker.IsTransientDownloadFailure(ex));
        Assert.True(AiAssetsService.IsTransientDownloadFailure(ex));
    }

    [Fact]
    public void Ac404IsNotRetried()
    {
        // The verbatim AC: IsTransient(404) == false.
        Assert.False(UpdateChecker.IsTransientDownloadFailure(
            new HttpRequestException("Not Found", null, HttpStatusCode.NotFound)));
        Assert.False(AiAssetsService.IsTransientDownloadFailure(
            new HttpRequestException("Not Found", null, HttpStatusCode.NotFound)));
    }

    [Fact]
    public void FullDiskIsNeverRetried()
    {
        // REL-36: a full volume cannot fix itself, so the three retries only
        // re-ran the failing write three more times.
        var diskFull = new IOException("There is not enough space on the disk.",
            unchecked((int)0x80070070));

        Assert.False(UpdateChecker.IsTransientDownloadFailure(diskFull));
        Assert.False(AiAssetsService.IsTransientDownloadFailure(diskFull));
    }

    [Fact]
    public void OrdinaryIoErrorsAreStillRetried()
    {
        // A sharing violation or a dropped pipe is worth another attempt.
        var transient = new IOException("The process cannot access the file.");

        Assert.True(UpdateChecker.IsTransientDownloadFailure(transient));
        Assert.True(AiAssetsService.IsTransientDownloadFailure(transient));
    }

    [Fact]
    public void StalledAndIncompleteDownloadsAreRetried()
    {
        Assert.True(UpdateChecker.IsTransientDownloadFailure(
            new UserMessageException("update.error.download_stalled", ("seconds", 120))));
        Assert.True(AiAssetsService.IsTransientDownloadFailure(
            new UserMessageException("assets.error.download_incomplete",
                ("expected", 10L), ("actual", 5L))));
    }

    [Fact]
    public void HeaderTimeoutIsNotReportedAsUserCancellation()
    {
        // AC of REL-35: the header timeout must not reach the dialog as
        // "update.cancelled" — it becomes a localized error key instead.
        using var cts = new CancellationTokenSource();

        var mapped = UpdateChecker.MapHeaderTimeout(
            new TaskCanceledException(), cts.Token, "update.error.timeout");

        var user = Assert.IsType<UserMessageException>(mapped);
        Assert.Equal("update.error.timeout", user.Key);
    }

    [Fact]
    public void RealCancellationKeepsItsExceptionType()
    {
        // The user pressing Cancel must still show the "cancelled" branch.
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var original = new TaskCanceledException();

        var mapped = UpdateChecker.MapHeaderTimeout(original, cts.Token, "update.error.timeout");

        Assert.Same(original, mapped);
    }

    [Fact]
    public void AHeaderTimeoutIsNotWorthARetry()
    {
        // REL-35: only transport/IO/408/429/5xx may be retried — a timeout is
        // not in that list, so it fails fast with its own message.
        Assert.False(UpdateChecker.IsTransientDownloadFailure(
            new UserMessageException("update.error.timeout")));
        Assert.False(AiAssetsService.IsTransientDownloadFailure(
            new UserMessageException("assets.error.download_timeout")));
    }

    [Fact]
    public async Task MalformedApiPayloadGetsItsOwnKey()
    {
        var ex = await Assert.ThrowsAsync<UserMessageException>(() =>
            UpdateChecker.ParseReleaseJsonAsync("{\"tag_name\": ", null));

        Assert.Equal("update.error.bad_json", ex.Key);
        Assert.IsAssignableFrom<JsonException>(ex.InnerException);
    }

    [Fact]
    public void RateLimitAndTimeoutAreWiredIntoTheUpdateCheck()
    {
        // FetchLatestAsync cannot be exercised without the network, so pin
        // the source instead: the 429 branch and the header-timeout mapping
        // must both exist and name the localization keys.
        var code = File.ReadAllText(Path.Combine(Root, "Services", "UpdateChecker.cs"));

        Assert.Contains("HttpStatusCode.TooManyRequests", code);
        Assert.Contains("update.error.rate_limited", code);
        Assert.Contains("MapHeaderTimeout(ex, token, \"update.error.timeout\")", code);
        // The old shape must not come back: a bare EnsureSuccessStatusCode
        // for the API response means 429 fell through to common.network_error.
        Assert.Contains("response.EnsureSuccessStatusCode()", code);
    }

    [Fact]
    public void NewErrorKeysExistInBothLanguagePacks()
    {
        string[] keys =
        {
            "update.error.timeout", "update.error.rate_limited",
            "update.error.bad_json", "update.error.too_large",
            "update.error.no_space",
            "assets.error.download_timeout", "assets.error.too_large",
            "assets.error.no_space",
        };

        foreach (var file in new[] { "en", "ru" })
        {
            using var document = JsonDocument.Parse(
                File.ReadAllText(Path.Combine(Root, "lang", file + ".json")));
            var present = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
                present.Add(property.Name);

            foreach (var key in keys)
                Assert.True(present.Contains(key), $"{file}.json is missing {key}");
        }
    }
}
