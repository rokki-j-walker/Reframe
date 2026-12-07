using System;
using System.IO;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// SEC-15: the installer was re-hashed *before* the modal confirmation
/// dialog and then started without any further check, so a file swapped
/// while the dialog sat open was launched with the publisher shown in it
/// (CHANGELOG claimed "re-hashed right before launch").
/// </summary>
public class UpdateLaunchValidationTests
{
    private static string ProjectRoot
    {
        get
        {
            var dir = AppContext.BaseDirectory;
            while (dir is not null && !File.Exists(Path.Combine(dir, "WallLift.csproj")))
                dir = Path.GetDirectoryName(dir);
            return dir ?? throw new InvalidOperationException("Project root not found.");
        }
    }

    /// <summary>The body of <c>Launch_Click</c>, from its declaration to the next member.</summary>
    private static string LaunchClickBody()
    {
        var code = File.ReadAllText(Path.Combine(ProjectRoot, "UpdateWindow.xaml.cs"));
        var start = code.IndexOf("private void Launch_Click", StringComparison.Ordinal);
        var end = code.IndexOf("private void Close_Click", StringComparison.Ordinal);

        Assert.True(start >= 0, "Launch_Click not found");
        Assert.True(end > start, "Close_Click not found after Launch_Click");
        return code[start..end];
    }

    [Fact]
    public void LastReValidationSitsBetweenTheDialogAndProcessStart()
    {
        var body = LaunchClickBody();

        var dialog = body.IndexOf("AppDialog.Show", StringComparison.Ordinal);
        // Match the real call, not the explanatory comment above it.
        var processStart = body.IndexOf("System.Diagnostics.Process.Start", StringComparison.Ordinal);

        Assert.True(dialog >= 0, "confirmation dialog not found in Launch_Click");
        Assert.True(processStart > dialog, "Process.Start must come after the dialog");

        // The last re-validation must be after the dialog and before the
        // launch - that is the whole point of SEC-15.
        var revalidate = body.LastIndexOf("TryRevalidateInstaller(", StringComparison.Ordinal);
        Assert.True(revalidate > dialog,
            "the installer is re-validated only before the dialog, so a swap " +
            "during the confirmation would be launched unchecked");
        Assert.True(revalidate < processStart,
            "the re-validation must happen immediately before Process.Start");
    }

    [Fact]
    public void ReValidationRunsBothBeforeAndAfterTheDialog()
    {
        var body = LaunchClickBody();

        var calls = 0;
        var index = body.IndexOf("TryRevalidateInstaller(", StringComparison.Ordinal);
        while (index >= 0)
        {
            calls++;
            index = body.IndexOf("TryRevalidateInstaller(", index + 1, StringComparison.Ordinal);
        }

        // Fail-fast before asking, authoritative check after the answer.
        Assert.Equal(2, calls);
    }

    [Fact]
    public void InstallerSwappedBetweenDownloadAndLaunchIsRejected()
    {
        // The mechanism the ordering protects: the hash computed at download
        // time no longer matches a mutated file, so the gate refuses it.
        var dir = Path.Combine(Path.GetTempPath(), "walllift_sec15_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "WallLift-setup.exe");
            File.WriteAllBytes(file, new byte[] { 0x4D, 0x5A, 1, 2, 3, 4 });

            var expected = UpdateChecker.ComputeSha256(file);
            var fresh = UpdateChecker.ValidateInstaller(
                expected, expected, true, "CN=WallLift, O=WallLift");
            Assert.True(fresh.Ok, "an untouched installer must validate");

            // "swap" the file while the confirmation dialog is open
            File.AppendAllText(file, "tampered");

            var current = UpdateChecker.ComputeSha256(file);
            Assert.NotEqual(expected, current);
            var swapped = UpdateChecker.ValidateInstaller(
                expected, current, true, "CN=WallLift, O=WallLift");
            Assert.False(swapped.Ok, "a mutated installer must be rejected");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
