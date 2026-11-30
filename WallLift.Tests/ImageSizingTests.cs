using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

public class ImageSizingTests
{
    [Theory]
    [InlineData(5120, 1440, 2560, 1080, 5120, 1440)]
    [InlineData(800, 600, 2560, 1080, 2560, 1920)]
    [InlineData(4000, 3000, 2560, 1080, 4000, 3000)]
    [InlineData(100, 100, 200, 100, 200, 200)]
    [InlineData(2560, 1080, 2560, 1080, 2560, 1080)]
    public void CalculateNewSize_NeverDownscales(int width, int height, int minWidth, int minHeight,
        int expectedWidth, int expectedHeight)
    {
        var result = ImageProcessor.CalculateNewSize(width, height, minWidth, minHeight);
        Assert.Equal(expectedWidth, result.Width);
        Assert.Equal(expectedHeight, result.Height);
    }
}
