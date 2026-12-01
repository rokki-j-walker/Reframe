using WallLift;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// PERF-08: scrolling the progress lists must not run on every insert.
/// </summary>
public class ScrollThrottleTests
{
    [Theory]
    [InlineData(1, 25, true)]   // first item always scrolls into view
    [InlineData(2, 25, false)]
    [InlineData(24, 25, false)]
    [InlineData(25, 25, true)]
    [InlineData(50, 25, true)]
    [InlineData(51, 25, false)]
    [InlineData(1000, 25, true)] // 1000th lands on the interval
    public void ScrollHappensOnlyOnTheInterval(int count, int interval, bool expected)
    {
        Assert.Equal(expected, ProgressWindow.ShouldScroll(count, interval));
    }

    [Fact]
    public void DegenerateIntervalsAlwaysScroll()
    {
        Assert.True(ProgressWindow.ShouldScroll(7, 0));
        Assert.True(ProgressWindow.ShouldScroll(7, -1));
        Assert.True(ProgressWindow.ShouldScroll(1, 25));
    }

    [Fact]
    public void LargeBatchScrollsRarely()
    {
        // 1000 inserts → 41 scroll requests (the first + every 25th)
        // instead of 1000 (96% fewer).
        var scrolls = 0;
        for (var i = 1; i <= 1000; i++)
            if (ProgressWindow.ShouldScroll(i)) scrolls++;

        Assert.Equal(41, scrolls);
    }
}
