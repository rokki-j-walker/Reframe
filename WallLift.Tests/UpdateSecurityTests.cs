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
        var result = UpdateChecker.ValidateInstaller(null, Hash, true, "CN=WallLift");
        Assert.False(result.Ok);
        Assert.Equal("update.reject.no_hash", result.Key);
    }

    [Fact]
    public void EmptyHash_IsRejected()
    {
        var result = UpdateChecker.ValidateInstaller("", Hash, true, "CN=WallLift");
        Assert.False(result.Ok);
        Assert.Equal("update.reject.no_hash", result.Key);
    }

    [Fact]
    public void HashMismatch_IsRejected()
    {
        var result = UpdateChecker.ValidateInstaller(Hash, Other, true, "CN=WallLift");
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
        var result = UpdateChecker.ValidateInstaller(Hash, Hash, true, "CN=WallLift, O=WallLift, C=US");
        Assert.True(result.Ok);
        Assert.Equal("", result.Key);
    }

    [Theory]
    [InlineData("CN=WallLift", true)]
    [InlineData("cn=walllift", true)]
    [InlineData("CN=WallLift, O=WallLift, C=US", true)]
    [InlineData("CN=Some Vendor, O=WallLift", true)]
    // SEC-03: substrings and look-alikes must be rejected.
    [InlineData("CN=WallLift Project", false)]
    [InlineData("CN=NotWallLift", false)]
    [InlineData("CN=Evil WallLift", false)]
    [InlineData("CN=WallLiftish", false)]
    [InlineData("CN=AWallLift", false)]
    [InlineData("O=WallLift Project", false)]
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
        // — it must not be mistaken for a CN=WallLift attribute.
        var parts = UpdateChecker.ParseDistinguishedName(@"CN=Foo\, WallLift").ToList();
        Assert.Single(parts);
        Assert.Equal("CN", parts[0].Key);
        Assert.Equal("Foo, WallLift", parts[0].Value);
        Assert.False(UpdateChecker.IsTrustedPublisher(@"CN=Foo\, WallLift"));
    }

    [Fact]
    public void TrustedPublisherIsAccepted()
    {
        var result = UpdateChecker.ValidateInstaller(Hash, Hash, true, "CN=WallLift, O=WallLift");
        Assert.True(result.Ok);
    }

    [Fact]
    public void SubstringPublisherIsRejectedByValidateInstaller()
    {
        var result = UpdateChecker.ValidateInstaller(Hash, Hash, true, "CN=WallLift Project");
        Assert.False(result.Ok);
        Assert.Equal("update.reject.publisher", result.Key);
    }

    [Fact]
    public void HashComparisonIsCaseInsensitive()
    {
        var upper = Hash.ToUpperInvariant();
        var result = UpdateChecker.ValidateInstaller(upper, Hash, true, "CN=WallLift");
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
}
