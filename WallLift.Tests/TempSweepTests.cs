using System;
using System.IO;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// IMG-03: a Kill()/crash of WallLift skips the per-run %TEMP% cleanup, so the
/// startup sweep must remove walllift_ai_*/walllift_style_* entries older than
/// an hour — and must keep fresh ones (a parallel instance may be using them).
/// </summary>
public class TempSweepTests
{
    [Fact]
    public void StaleAiTempEntries_AreRemovedOnSweep()
    {
        var temp = Path.GetTempPath();
        var old = DateTime.UtcNow.AddHours(-2);

        var staleDir = Path.Combine(temp, "walllift_ai_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staleDir);
        File.WriteAllText(Path.Combine(staleDir, "input.png"), "leftover input");

        var staleResult = Path.Combine(temp,
            "walllift_ai_result_" + Guid.NewGuid().ToString("N") + ".png");
        File.WriteAllBytes(staleResult, new byte[] { 1, 2, 3 });

        var staleStyle = Path.Combine(temp,
            "walllift_style_" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(staleStyle, "{}");

        // Backdate: a killed run leaves entries with the *old* write time.
        Directory.SetLastWriteTimeUtc(staleDir, old);
        File.SetLastWriteTimeUtc(staleResult, old);
        File.SetLastWriteTimeUtc(staleStyle, old);

        try
        {
            var removed = WallLift.Services.ImageProcessor.SweepStaleTempFiles(TimeSpan.FromHours(1));

            Assert.True(removed >= 3, $"only {removed} stale entries removed");
            Assert.False(Directory.Exists(staleDir), "stale AI folder must be swept");
            Assert.False(File.Exists(staleResult), "stale AI result PNG must be swept");
            Assert.False(File.Exists(staleStyle), "stale style JSON must be swept");
        }
        finally
        {
            TryDelete(staleDir);
            TryDeleteFile(staleResult);
            TryDeleteFile(staleStyle);
        }
    }

    [Fact]
    public void FreshTempEntries_AndForeignNames_AreKept()
    {
        var temp = Path.GetTempPath();
        var freshToken = Guid.NewGuid().ToString("N");

        var freshDir = Path.Combine(temp, "walllift_ai_" + freshToken);
        Directory.CreateDirectory(freshDir);
        File.WriteAllText(Path.Combine(freshDir, "input.png"), "in use by a parallel run");

        var freshResult = Path.Combine(temp, "walllift_ai_result_" + freshToken + ".png");
        File.WriteAllBytes(freshResult, new byte[] { 1 });

        var foreign = Path.Combine(temp, "walllift_img03_foreign_" + freshToken);
        Directory.CreateDirectory(foreign);

        try
        {
            WallLift.Services.ImageProcessor.SweepStaleTempFiles(TimeSpan.FromHours(1));

            // AC: fresh temp entries of a parallel launch stay untouched.
            Assert.True(Directory.Exists(freshDir), "a fresh AI folder must not be swept");
            Assert.True(File.Exists(freshResult), "a fresh AI result PNG must not be swept");
            Assert.True(Directory.Exists(foreign), "an unrelated folder must not be swept");
        }
        finally
        {
            TryDelete(freshDir);
            TryDelete(foreign);
            TryDeleteFile(freshResult);
        }
    }

    [Fact]
    public void StartupSweepIsWiredIntoMainWindow()
    {
        // Wiring guard: the sweep must actually run at application start.
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "WallLift.csproj")))
            dir = Path.GetDirectoryName(dir);
        var code = File.ReadAllText(Path.Combine(dir!, "MainWindow.xaml.cs"));

        Assert.Contains("SweepStaleTempFiles(TimeSpan.FromHours(1))", code);
    }

    private static void TryDelete(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
