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
    public void IsNewer_ComparesVersions(string candidate, string current, bool expected)
    {
        Assert.Equal(expected, WallLift.Services.UpdateChecker.IsNewer(candidate, current));
    }
}
