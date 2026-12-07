using System;
using System.IO;
using System.Linq;
using System.Text;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// REL-31/REL-33/REL-34: log rotation, profile-path sanitization on the
/// failure paths and cross-process appends. Every test redirects APPDATA to
/// its own sandbox — the real profile is never touched (TST-08).
/// </summary>
[Collection(SandboxCollection.Name)]
public sealed class LogServiceTests : IDisposable
{
    private static readonly string RealAppData = Environment.GetEnvironmentVariable("APPDATA") ?? "";

    private string _sandbox = "";
    private string _logDir = "";

    public void Dispose()
    {
        // Restore first, then delete — the sandbox must never be the active
        // APPDATA while it disappears (TST-08 house pattern).
        Environment.SetEnvironmentVariable("APPDATA", RealAppData);
        try
        {
            if (!string.IsNullOrEmpty(_sandbox) && Directory.Exists(_sandbox))
                Directory.Delete(_sandbox, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void Arrange()
    {
        _sandbox = Path.Combine(Path.GetTempPath(), "walllift_logtest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_sandbox);
        Environment.SetEnvironmentVariable("APPDATA", _sandbox);
        _logDir = Path.Combine(_sandbox, "WallLift", "logs");
        Directory.CreateDirectory(_logDir);
    }

    private static string DailyLogPath =>
        Path.Combine(LogService.LogDir, $"walllift-{DateTime.Now:yyyyMMdd}.log");

    private static string Profile =>
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private static string FallbackFile =>
        Path.Combine(Path.GetTempPath(), "walllift-log-fallback.txt");

    /// <summary>
    /// Environment precondition for the REL-33 assertions: the log paths are
    /// built from TEMP, so they only carry the profile prefix when TEMP lives
    /// inside the profile (the default on Windows).
    /// </summary>
    private static void RequireTempInsideProfile()
    {
        Assert.True(
            Path.GetTempPath().StartsWith(Profile, StringComparison.OrdinalIgnoreCase),
            $"This test needs TEMP inside the profile so log paths carry the profile prefix " +
            $"(TEMP={Path.GetTempPath()}, profile={Profile})");
    }

    [Fact]
    public void DailyFileRotatesOnceItExceedsTheSizeLimit()
    {
        Arrange();
        var daily = DailyLogPath;

        // Fill today's file past the limit without writing 10 MB of text.
        using (var fs = new FileStream(daily, FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
            fs.SetLength(LogService.MaxLogBytes + 1);

        LogService.Info("post-rotation-marker");

        var files = Directory.GetFiles(_logDir, "walllift-*.log");
        Assert.Equal(2, files.Length);

        var rotated = files.Single(f => !string.Equals(f, daily, StringComparison.OrdinalIgnoreCase));
        Assert.Matches(@"^walllift-\d{8}-\d{9}\.log$", Path.GetFileName(rotated));
        Assert.True(new FileInfo(rotated).Length >= LogService.MaxLogBytes,
            "the rotated copy must keep the oversized content");

        // The current day file starts over and receives the new line.
        Assert.Contains("post-rotation-marker", File.ReadAllText(daily));
    }

    [Fact]
    public void SanitizeStripsTheProfilePathFromMessagesAndExceptions()
    {
        Arrange();
        var profile = Profile;

        LogService.Error(
            $"cannot read {Path.Combine(profile, "Pictures", "wall.png")}",
            new IOException($"denied: {Path.Combine(profile, "AppData", "Roaming", "WallLift", "settings.json")}"));

        var content = File.ReadAllText(DailyLogPath);
        Assert.Contains("IOException", content);
        Assert.Contains("%USERPROFILE%", content);
        Assert.DoesNotContain(profile, content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("C:\\Users\\", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RotationFailureMessageIsSanitizedInTheLogFile()
    {
        Arrange();
        var daily = DailyLogPath;

        // REL-33 (spot 1): rotation failures are best-effort and their
        // message can embed the full profile path — the realistic source is
        // a DirectoryNotFoundException raised after the folder vanished
        // between the size check and the move.
        LogService.RecordRotationFailure(daily,
            new DirectoryNotFoundException(
                $"Could not find a part of the path '{Path.Combine(Profile, "AppData", "Roaming", "WallLift", "logs")}'."));

        var content = File.ReadAllText(daily);
        Assert.Contains("[rotate-failed]", content);
        Assert.Contains("%USERPROFILE%", content);
        Assert.DoesNotContain(Profile, content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("C:\\Users\\", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WriteFailureExceptionIsSanitizedInTheFallbackFile()
    {
        RequireTempInsideProfile();
        Arrange();
        var profile = Profile;
        var marker = Path.GetFileName(_sandbox);

        // Make the very next write fail with an exception whose message
        // carries the full log path (which starts with the profile prefix):
        // a directory squatting on the daily file name makes the append throw
        // UnauthorizedAccessException ("Access to the path '...' is denied").
        var daily = DailyLogPath;
        File.WriteAllText(daily, "");
        LogService.Info($"warmup-{marker}");   // success: resets the "report once" gate
        File.Delete(daily);
        Directory.CreateDirectory(daily);

        try
        {
            LogService.Info($"trigger-{marker}");
        }
        finally
        {
            Directory.Delete(daily);           // remove the blocking directory
        }

        // REL-33 (spot 2): the fallback file is written outside LogDir and
        // must receive the sanitized message, never the raw profile path.
        var lines = File.Exists(FallbackFile) ? File.ReadAllLines(FallbackFile) : Array.Empty<string>();
        var line = lines.FirstOrDefault(l => l.Contains(marker, StringComparison.Ordinal));

        Assert.True(line is not null,
            "the log write failure was not reported to the fallback file");
        Assert.Contains("log write failed", line!, StringComparison.Ordinal);
        Assert.Contains("%USERPROFILE%", line!, StringComparison.Ordinal);
        Assert.DoesNotContain(profile, line!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("C:\\Users\\", line!, StringComparison.OrdinalIgnoreCase);

        // And nothing in the main log carries the profile path either (AC).
        foreach (var file in Directory.GetFiles(_logDir))
            Assert.DoesNotContain(profile, File.ReadAllText(file), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ASecondWriterHoldingTheFileDoesNotLoseTheLine()
    {
        Arrange();
        var daily = DailyLogPath;
        var marker = "rel34-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(daily, "");

        // A second process keeps the file open for writing (the sharing mode
        // the REL-34 fix uses). File.AppendAllText opened with
        // FileShare.Read here, threw a sharing violation, and the line was
        // silently diverted to the fallback file instead of the main log.
        using (var other = new FileStream(daily, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            LogService.Info(marker);
        }

        Assert.Contains(marker, File.ReadAllText(daily));
    }

    [Fact]
    public void TwoAppendStreamsWriteIntoOneFileWithoutExceptions()
    {
        Arrange();
        var path = Path.Combine(_logDir, "shared-writers.log");
        var lineA = "writer-A-" + Guid.NewGuid().ToString("N");
        var lineB = "writer-B-" + Guid.NewGuid().ToString("N");

        // Both writers own the file at the same time — the exact sharing
        // combination the REL-34 append uses (FileMode.Append +
        // FileShare.ReadWrite). Neither open nor write may throw, and no
        // line may be lost: A writes first, B appends while A is still open.
        using (var a = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
        {
            WriteUtf8(a, lineA);

            using var b = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            WriteUtf8(b, lineB);
        }

        var lines = File.ReadAllLines(path);
        Assert.Contains(lineA, lines);
        Assert.Contains(lineB, lines);
    }

    private static void WriteUtf8(FileStream stream, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text + "\n");
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush();
    }
}
