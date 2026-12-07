using System;
using System.IO;
using WallLift;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// REL-17: free-space estimation must cover the output (format/scale) and the
/// AI temp volume, on the right drives. REL-18: HasFreeSpace saturates.
/// </summary>
[Collection(LocalizationCollection.Name)]
public class FreeSpaceEstimationTests
{
    [Theory]
    // Plain resize: at least double the input (upscale/no-compression headroom).
    [InlineData(100_000_000, false, 4, 200_000_000)]
    // AI: pixels grow by scale².
    [InlineData(100_000_000, true, 4, 1_600_000_000)]
    [InlineData(100_000_000, true, 2, 400_000_000)]
    [InlineData(0, true, 4, 0)]
    public void EstimateOutputBytes_MatchesTheMode(long input, bool useAi, int scale, long expected)
    {
        Assert.Equal(expected, ImageProcessor.EstimateOutputBytes(input, useAi, scale));
    }

    [Fact]
    public void EstimateOutputBytes_DoesNotOverflow()
    {
        Assert.Equal(long.MaxValue, ImageProcessor.EstimateOutputBytes(long.MaxValue, true, 4));
    }

    [Theory]
    [InlineData(10_000_000, 4, 1, 160_000_000)]
    [InlineData(10_000_000, 4, 4, 640_000_000)]
    public void EstimateAiTempBytes_ScalesWithWorkers(long singleInput, int scale, int workers, long expected)
    {
        Assert.Equal(expected, ImageProcessor.EstimateAiTempBytes(singleInput, scale, workers));
    }

    [Fact]
    public void EstimateAiTempBytes_ClampsWorkerCount()
    {
        // A bogus worker count (0 or huge) must not produce a nonsense value.
        Assert.Equal(
            ImageProcessor.EstimateAiTempBytes(10_000_000, 4, 1),
            ImageProcessor.EstimateAiTempBytes(10_000_000, 4, 0));
        Assert.Equal(
            ImageProcessor.EstimateAiTempBytes(10_000_000, 4, 64),
            ImageProcessor.EstimateAiTempBytes(10_000_000, 4, 9999));
    }

    [Fact]
    public void EstimateAiTempBytes_DoesNotOverflow()
    {
        Assert.Equal(long.MaxValue, ImageProcessor.EstimateAiTempBytes(long.MaxValue, 4, 4));
    }

    [Fact]
    public void StartPathChecksBothTheResultAndTempDrives()
    {
        // REL-17: the old code only probed the result drive.
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "WallLift.csproj")))
            dir = Path.GetDirectoryName(dir);
        var code = File.ReadAllText(Path.Combine(dir!, "MainWindow.xaml.cs"));

        Assert.Contains("settings.dialog.low_disk_details", code);
        Assert.Contains("settings.dialog.low_disk_ai", code);
        Assert.Contains("Path.GetTempPath()", code);
        Assert.Contains("EstimateAiTempBytes", code);
        Assert.Contains("EstimateOutputBytes", code);
    }

    [Fact]
    public void HasFreeSpace_SaturatesInsteadOfWrappingNegative()
    {
        // REL-18: required + margin must never overflow into a negative
        // requirement that would silently pass "available >= required".
        LocalizationService.Load("en");
        try
        {
            var ok = MainWindow.HasFreeSpace(
                Path.GetTempPath(), long.MaxValue, out var detail);

            Assert.False(ok, "an overflowing requirement must be rejected");
            Assert.NotEmpty(detail);
        }
        finally
        {
            LocalizationService.Load("en");
        }
    }

    [Fact]
    public void HasFreeSpace_AcceptsModestRequirement()
    {
        // Sanity: a normal requirement on the system drive still passes.
        LocalizationService.Load("en");
        try
        {
            Assert.True(MainWindow.HasFreeSpace(Path.GetTempPath(), 1024, out _));
        }
        finally
        {
            LocalizationService.Load("en");
        }
    }

    [Theory]
    // LOC-11: the number helper used to append the unit as well, so the
    // dialog read "Required: 5120 MB MB" / "Требуется: 5120 МБ МБ".
    [InlineData("en", " MB")]
    [InlineData("ru", " МБ")]
    public void LowDiskStatsContainExactlyOneUnitPerValue(string language, string unit)
    {
        LocalizationService.Load(language);
        try
        {
            var ok = MainWindow.HasFreeSpace(Path.GetTempPath(), long.MaxValue, out var detail);

            Assert.False(ok, "an enormous requirement must be rejected");
            // The template must resolve instead of leaking the raw key.
            Assert.DoesNotContain("settings.dialog.low_disk_stats", detail);
            // Exactly two placeholders (required + available), never four.
            Assert.Equal(2, CountOccurrences(detail, unit));
            Assert.DoesNotContain(unit + unit, detail);
            // Every unit follows a number: "5120 MB", never a bare unit.
            Assert.Matches(@"\d " + unit.Trim(), detail);
        }
        finally
        {
            LocalizationService.Load("en");
        }
    }

    [Fact]
    public void MegabytesNumber_NeverAppendsAUnit()
    {
        // Source-level backstop: the unit lives in lang/*.json only.
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "WallLift.csproj")))
            dir = Path.GetDirectoryName(dir);
        var code = File.ReadAllText(Path.Combine(dir!, "MainWindow.xaml.cs"));

        var start = code.IndexOf("private static string MegabytesNumber(", StringComparison.Ordinal);
        Assert.True(start >= 0, "MegabytesNumber not found");
        var body = code[start..Math.Min(code.Length, start + 400)];

        Assert.DoesNotContain("\" MB\"", body);
        Assert.DoesNotContain("\" МБ\"", body);
        Assert.Contains("CultureInfo.InvariantCulture", body);
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = text.IndexOf(value, StringComparison.Ordinal);
        while (index >= 0)
        {
            count++;
            index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal);
        }

        return count;
    }
}
