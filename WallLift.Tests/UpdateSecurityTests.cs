using System;
using System.IO;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

public class UpdateSecurityTests
{
    private const string Hash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string Other = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    [Fact]
    public void MissingHash_IsRejected()
    {
        var result = UpdateChecker.ValidateInstaller(null, Hash);
        Assert.False(result.Ok);
        Assert.Equal("update.reject.no_hash", result.Key);
    }

    [Fact]
    public void EmptyHash_IsRejected()
    {
        var result = UpdateChecker.ValidateInstaller("", Hash);
        Assert.False(result.Ok);
        Assert.Equal("update.reject.no_hash", result.Key);
    }

    [Fact]
    public void HashMismatch_IsRejected()
    {
        var result = UpdateChecker.ValidateInstaller(Hash, Other);
        Assert.False(result.Ok);
        Assert.Equal("update.reject.hash_mismatch", result.Key);
    }

    [Fact]
    public void MatchingHash_IsAccepted()
    {
        // No code signing (decision 2026-12-12): the SHA256 pinned by the
        // release is the whole integrity check.
        var result = UpdateChecker.ValidateInstaller(Hash, Hash);
        Assert.True(result.Ok);
        Assert.Equal("", result.Key);
    }

    [Fact]
    public void HashComparisonIsCaseInsensitive()
    {
        var upper = Hash.ToUpperInvariant();
        var result = UpdateChecker.ValidateInstaller(upper, Hash);
        Assert.True(result.Ok);
    }

    private const string Installer = "WallLift-0.3.0-setup-windows-x64.exe";

    [Fact]
    public void ParseSums_GnuStyle()
    {
        var text = $"# comment\n{Hash}  {Installer}\n";
        Assert.Equal(Hash, UpdateChecker.ParseSumsForInstaller(text, Installer));
    }

    [Fact]
    public void ParseSums_BsdStarStyle()
    {
        var text = $"{Hash} *{Installer}";
        Assert.Equal(Hash, UpdateChecker.ParseSumsForInstaller(text, Installer));
    }

    [Fact]
    public void ParseSums_NameFirst()
    {
        var text = $"{Installer}  {Hash}";
        Assert.Equal(Hash, UpdateChecker.ParseSumsForInstaller(text, Installer));
    }

    [Fact]
    public void ParseSums_UppercaseIsLowercased()
    {
        var text = $"{Hash.ToUpperInvariant()}  {Installer}";
        Assert.Equal(Hash, UpdateChecker.ParseSumsForInstaller(text, Installer));
    }

    [Fact]
    public void ParseSums_IgnoresOtherFiles()
    {
        var text = $"{Other}  some-other-file.zip\n{Hash}  {Installer}";
        Assert.Equal(Hash, UpdateChecker.ParseSumsForInstaller(text, Installer));
    }

    [Fact]
    public void ParseSums_NoMatchReturnsNull()
    {
        Assert.Null(UpdateChecker.ParseSumsForInstaller($"{Other}  other.zip", Installer));
        Assert.Null(UpdateChecker.ParseSumsForInstaller("", Installer));
        Assert.Null(UpdateChecker.ParseSumsForInstaller("# only comments", Installer));
        Assert.Null(UpdateChecker.ParseSumsForInstaller(null!, Installer));
    }

    [Fact]
    public void ParseSums_AcceptsShortHashLinesWithoutCrashing()
    {
        // A malformed line must not throw and must not be accepted as a hash.
        Assert.Null(UpdateChecker.ParseSumsForInstaller("deadbeef  file.exe", Installer));
    }

    // ---- UPD-01: the installer must not fight a running WallLift ----

    [Fact]
    public void UpdateWindowShutsDownAfterLaunchingInstaller()
    {
        var projectDir = FindProjectRoot();
        var code = File.ReadAllText(Path.Combine(projectDir, "UpdateWindow.xaml.cs"));

        var start = code.IndexOf("Process.Start(", StringComparison.Ordinal);
        var shutdown = code.IndexOf("Application.Current.Shutdown()", StringComparison.Ordinal);

        Assert.True(start >= 0, "installer launch not found");
        Assert.True(shutdown > start,
            "the app must shut down only after the installer started successfully");
    }

    [Fact]
    public void InstallerDeclaresAppMutex()
    {
        var projectDir = FindProjectRoot();
        var iss = File.ReadAllText(Path.Combine(projectDir, "installer", "WallLift.iss"));

        Assert.Contains("AppMutex=", iss);
        Assert.Contains("CloseApplications=", iss);

        // The mutex must match the one the app actually creates.
        var mutex = WallLift.Services.SingleInstanceService.MutexName;
        Assert.Contains("AppMutex=" + mutex, iss);
    }

    private static string FindProjectRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "WallLift.csproj")))
            dir = Path.GetDirectoryName(dir);
        return dir ?? throw new InvalidOperationException("Project root not found.");
    }
}
