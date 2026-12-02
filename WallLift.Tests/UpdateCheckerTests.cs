using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

public class UpdateCheckerTests
{
    [Theory]
    [InlineData("0.2.0", "0.1.5", true)]
    [InlineData("v0.2.0", "0.2.0", false)]
    [InlineData("0.2.1", "0.2.0", true)]
    [InlineData("0.2.0", "0.2.1", false)]
    [InlineData("1.0.0", "0.9.9", true)]
    [InlineData("1.0.0-beta", "1.0.0", false)]
    [InlineData("1.0.0", "1.0.0-beta", true)]
    [InlineData("1.0.0-beta2", "1.0.0-beta1", true)]
    // UPD-02 prerelease rules; UPD-03 policy B (numeric-tail, see below).
    [InlineData("1.0.0-beta10", "1.0.0-beta2", true)]     // counter order, not SemVer ASCII
    [InlineData("1.0.0-beta2", "1.0.0-beta10", false)]
    [InlineData("1.0.0-alpha.10", "1.0.0-alpha.2", true)]
    [InlineData("1.0.0-alpha", "1.0.0-beta", false)]      // lexical, single identifier
    [InlineData("1.0.0-beta", "1.0.0-alpha", true)]
    [InlineData("1.0.0-beta.1", "1.0.0-beta", true)]  // more identifiers wins
    [InlineData("1.0.0-rc.1", "1.0.0-beta.2", true)]  // lexical across identifiers
    [InlineData("1.0.0-1", "1.0.0-alpha", false)]     // numeric < alphanumeric
    [InlineData("1.0.0-alpha", "1.0.0-1", true)]
    [InlineData("1.0.0+build5", "1.0.0+build6", false)]  // build metadata ignored
    [InlineData("1.0.0+build5", "1.0.0", false)]
    [InlineData("1.0.0-alpha+001", "1.0.0-alpha", false)] // metadata stripped before compare
    public void IsNewer_ComparesVersions(string candidate, string current, bool expected)
    {
        Assert.Equal(expected, UpdateChecker.IsNewer(candidate, current));
    }

    [Theory]
    [InlineData("", "", 0)]
    [InlineData("beta", "", -1)]           // prerelease < release
    [InlineData("", "beta", 1)]            // release > prerelease
    // UPD-03 policy B: trailing digits compare numerically — a deliberate
    // deviation from SemVer §11 (which would order "beta10" < "beta2").
    [InlineData("beta10", "beta2", 1)]     // human-friendly counter order
    [InlineData("beta2", "beta10", -1)]
    [InlineData("beta2", "beta2", 0)]
    [InlineData("alpha", "beta", -1)]     // letters compare lexically
    [InlineData("beta", "alpha", 1)]
    [InlineData("beta.1", "beta", 1)]      // more identifiers wins
    [InlineData("beta", "beta.1", -1)]
    [InlineData("1", "alpha", -1)]        // numeric < alphanumeric
    [InlineData("alpha", "1", 1)]
    [InlineData("rc.1", "beta.2", 1)]      // lexical across identifiers
    [InlineData("alpha.beta", "alpha.1", 1)]
    [InlineData("beta1", "beta", 1)]      // digit tail beats no tail
    [InlineData("beta", "beta1", -1)]
    public void ComparePreRelease_UsesNumericTailPolicy(string candidate, string current, int expected)
    {
        Assert.Equal(expected, UpdateChecker.ComparePreRelease(candidate, current));
    }
}
