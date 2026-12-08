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
        var result = UpdateChecker.ValidateInstaller(null, Hash, true, "CN=Reframe");
        Assert.False(result.Ok);
        Assert.Equal("update.reject.no_hash", result.Key);
    }

    [Fact]
    public void EmptyHash_IsRejected()
    {
        var result = UpdateChecker.ValidateInstaller("", Hash, true, "CN=Reframe");
        Assert.False(result.Ok);
        Assert.Equal("update.reject.no_hash", result.Key);
    }

    [Fact]
    public void HashMismatch_IsRejected()
    {
        var result = UpdateChecker.ValidateInstaller(Hash, Other, true, "CN=Reframe");
        Assert.False(result.Ok);
        Assert.Equal("update.reject.hash_mismatch", result.Key);
    }

    [Fact]
    public void Unsigned_IsRejected()
    {
        var result = UpdateChecker.ValidateInstaller(Hash, Hash, false, "");
        Assert.False(result.Ok);
        Assert.Equal("update.reject.unsigned", result.Key);
    }

    [Fact]
    public void ForeignPublisher_IsRejected()
    {
        var result = UpdateChecker.ValidateInstaller(Hash, Hash, true, "CN=SomeOtherVendor Inc");
        Assert.False(result.Ok);
        Assert.Equal("update.reject.publisher", result.Key);
    }

    [Fact]
    public void TrustedPublisher_IsAccepted()
    {
        var result = UpdateChecker.ValidateInstaller(Hash, Hash, true, "CN=Reframe, O=Reframe, C=US");
        Assert.True(result.Ok);
        Assert.Equal("", result.Key);
    }

    [Theory]
    [InlineData("CN=Reframe", true)]
    [InlineData("cn=reframe", true)]     // the pin compares case-insensitively
    [InlineData("CN=Reframe, O=Reframe, C=US", true)]
    [InlineData("CN=Some Vendor, O=Reframe", true)]
    // SEC-03: substrings and look-alikes must be rejected.
    [InlineData("CN=Reframe Project", false)]
    [InlineData("CN=NotReframe", false)]
    [InlineData("CN=Evil WallLift", false)]
    [InlineData("CN=Reframeish", false)]
    [InlineData("CN=AWallLift", false)]
    [InlineData("O=Reframe Project", false)]
    [InlineData("OU=WallLift, CN=Other", false)]
    [InlineData("CN=abc\\, WallLift", false)]
    [InlineData("CN=", false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("garbage", false)]
    public void PublisherPin(string subject, bool expected)
    {
        Assert.Equal(expected, UpdateChecker.IsTrustedPublisher(subject));
    }

    [Fact]
    public void EscapedCommaDoesNotSplitAttributes()
    {
        // "CN=Foo\, WallLift" is a single CN whose value is "Foo, WallLift"
        // — it must not be mistaken for a CN=Reframe attribute.
        var parts = UpdateChecker.ParseDistinguishedName(@"CN=Foo\, WallLift").ToList();
        Assert.Single(parts);
        Assert.Equal("CN", parts[0].Key);
        Assert.Equal("Foo, WallLift", parts[0].Value);
        Assert.False(UpdateChecker.IsTrustedPublisher(@"CN=Foo\, WallLift"));
    }

    [Fact]
    public void TrustedPublisherIsAccepted()
    {
        var result = UpdateChecker.ValidateInstaller(Hash, Hash, true, "CN=Reframe, O=Reframe");
        Assert.True(result.Ok);
    }

    [Fact]
    public void SubstringPublisherIsRejectedByValidateInstaller()
    {
        var result = UpdateChecker.ValidateInstaller(Hash, Hash, true, "CN=Reframe Project");
        Assert.False(result.Ok);
        Assert.Equal("update.reject.publisher", result.Key);
    }

    [Fact]
    public void HashComparisonIsCaseInsensitive()
    {
        var upper = Hash.ToUpperInvariant();
        var result = UpdateChecker.ValidateInstaller(upper, Hash, true, "CN=Reframe");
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

    // ---- SEC-05: revocation checking ----

    [Fact]
    public void UnsignedFileIsRejectedByAuthenticode()
    {
        var path = Path.Combine(Path.GetTempPath(), "walllift_unsigned_" + Guid.NewGuid().ToString("N") + ".exe");
        File.WriteAllBytes(path, new byte[] { 0x4D, 0x5A, 0x90, 0x00 });
        try
        {
            var result = AuthenticodeService.Verify(path);
            Assert.False(result.Ok);
            Assert.False(string.IsNullOrEmpty(result.Error));
            Assert.False(result.RevocationOffline);
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    [Fact]
    public void MissingFileIsReported()
    {
        var result = AuthenticodeService.Verify(
            Path.Combine(Path.GetTempPath(), "walllift_absent_" + Guid.NewGuid().ToString("N") + ".exe"));
        Assert.False(result.Ok);
        Assert.Equal("File was not found.", result.Error);
    }

    [Fact]
    public void RevocationCheckingIsEnabledAndOfflineDegradesToWarning()
    {
        var code = File.ReadAllText(Path.Combine(FindProjectRoot(), "Services", "AuthenticodeService.cs"));

        // Whole-chain revocation, not WTD_REVOKE_NONE.
        Assert.Contains("RevocationChecks = WtdRevokeWholeChain", code);
        Assert.DoesNotContain("RevocationChecks = 0", code);

        // Offline status must be a warning, a revoked cert must still fail.
        Assert.Contains("CryptERevocationOffline", code);
        Assert.Contains("RevocationOffline: true", code);
        Assert.Contains("return new AuthenticodeResult(false", code);

        // The UI surfaces the warning to the user.
        var update = File.ReadAllText(Path.Combine(FindProjectRoot(), "UpdateWindow.xaml.cs"));
        Assert.Contains("_revocationOffline", update);
        Assert.Contains("update.revocation_offline", update);
    }
}
