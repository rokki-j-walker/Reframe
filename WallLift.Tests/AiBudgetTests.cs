using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

public class AiBudgetTests
{
    [Fact]
    public void FourKAtX4FitsBudget()
    {
        // 3840×2160 at ×4 = 132.7 MP — allowed.
        Assert.True(ImageProcessor.AiOutputWithinBudget(3840, 2160, 4));
    }

    [Fact]
    public void TwoHundredMpAtX4ExceedsBudget()
    {
        // 200 MP at ×4 = 3.2 billion pixels — must be rejected (REL-11).
        Assert.False(ImageProcessor.AiOutputWithinBudget(20000, 10000, 4));
    }

    [Fact]
    public void EightKAtX4ExceedsBudget()
    {
        // 7680×4320 = 33 MP; ×4 = 530 MP — rejected.
        Assert.False(ImageProcessor.AiOutputWithinBudget(7680, 4320, 4));
    }

    [Fact]
    public void TwoHundredMpAtX1FitsExactly()
    {
        Assert.True(ImageProcessor.AiOutputWithinBudget(20000, 10000, 1));
        Assert.False(ImageProcessor.AiOutputWithinBudget(20001, 10000, 1));
    }

    [Theory]
    [InlineData(0, 100, 4)]
    [InlineData(100, -1, 4)]
    [InlineData(100, 100, 0)]
    [InlineData(-10, 100, 4)]
    public void InvalidInputIsRejected(int width, int height, int scale)
    {
        Assert.False(ImageProcessor.AiOutputWithinBudget(width, height, scale));
    }

    [Fact]
    public void OverflowIsRejected()
    {
        // Would overflow a 32-bit multiply; must stay false, not wrap.
        Assert.False(ImageProcessor.AiOutputWithinBudget(int.MaxValue, int.MaxValue, 4));
    }
}
