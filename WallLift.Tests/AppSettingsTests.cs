using WallLift.Models;
using Xunit;

namespace WallLift.Tests;

public class AppSettingsTests
{
    [Fact]
    public void DefaultsAreSane()
    {
        var settings = new AppSettings();
        Assert.Equal(2560, settings.MinWidth);
        Assert.Equal(1080, settings.MinHeight);
        Assert.Equal(100, settings.JpegQuality);
        Assert.Equal("jpg", settings.OutputFormat);
        Assert.True(settings.KeepOriginalIfNoResize);
        Assert.True(settings.UseThreads);
        Assert.Equal(4, settings.MaxWorkers);
        Assert.Equal("en", settings.Language);
        Assert.Equal("System", settings.AppearanceMode);
    }

    [Fact]
    public void CloneIsIndependent()
    {
        var settings = new AppSettings { MinWidth = 123, AiGpuId = 2 };
        var clone = settings.Clone();
        clone.MinWidth = 456;
        clone.AiGpuId = 0;
        Assert.Equal(123, settings.MinWidth);
        Assert.Equal(2, settings.AiGpuId);
    }
}
