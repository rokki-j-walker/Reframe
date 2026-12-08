using System;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// PERF-13: the pre-check in <c>Download_Click</c> was wrapped in Task.Run
/// (PERF-10) but the actual <c>DownloadMissingAsync</c> was awaited directly
/// on the UI thread — inside it run <c>PreparePinnedInstall</c> (deep hashes
/// of hundreds of MB), two <c>EnsureVerified</c> calls, a full
/// <c>VerifyZipArchive</c> decompression and <c>ExtractZipSafe</c>, all
/// synchronously before the first real await. The panel froze for seconds
/// while showing "Downloading/repairing".
/// </summary>
public class AiDownloadThreadingTests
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

    private static string DownloadClickBody
    {
        get
        {
            var code = File.ReadAllText(Path.Combine(Root, "Views", "AiSettingsPanel.xaml.cs"));
            var start = code.IndexOf("private async void Download_Click", StringComparison.Ordinal);
            Assert.True(start >= 0, "Download_Click not found");
            var end = code.IndexOf("private void ShowInfo(", start, StringComparison.Ordinal);
            Assert.True(end > start, "the end of Download_Click was not found");
            return code[start..end].Replace("\r\n", "\n");
        }
    }

    [Fact]
    public void DownloadMissingRunsInTheBackground()
    {
        var body = DownloadClickBody;

        Assert.Matches(
            @"await Task\.Run\(\s*\(\)\s*=>\s*AiAssetsService\.DownloadMissingAsync\(",
            body);
        // The regression this guards: a direct await would put the deep
        // hashes and the unzip back on the UI thread.
        Assert.DoesNotContain("await AiAssetsService.DownloadMissingAsync(", body);
    }

    [Fact]
    public void DeepChecksAndTheDownloadAreBothOffTheUiThread()
    {
        var body = DownloadClickBody;

        // PERF-10 pre-check and PERF-13 download — two separate background hops.
        Assert.Equal(2, Regex.Matches(body, @"await Task\.Run\(").Count);
        Assert.Contains("IsRealEsrganAvailable(deep: true)", body);
        Assert.Contains("DownloadMissingAsync(includeStyle, progress, downloadToken)", body);
    }

    [Fact]
    public void TheCancellationTokenIsCapturedBeforeTheBackgroundHop()
    {
        // Reading the nullable field inside the lambda would re-introduce a
        // possible-null dereference warning (Release builds fail on warnings).
        var body = DownloadClickBody;

        Assert.Contains("var downloadToken = _downloadCts.Token;", body);
        Assert.DoesNotContain("_downloadCts.Token)", body.Replace("var downloadToken = _downloadCts.Token;", ""));
    }
}
