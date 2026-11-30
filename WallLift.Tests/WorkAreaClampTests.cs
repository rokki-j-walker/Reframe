using WallLift;
using Xunit;

namespace WallLift.Tests;

public class WorkAreaClampTests
{
    // 1366×768 @ 150%: work area ≈ 1366×728 px = 910×485 DIP.
    private const double WorkLeft = 0;
    private const double WorkTop = 0;
    private const double WorkWidth = 910;
    private const double WorkHeight = 485;

    [Fact]
    public void MinSizeNeverExceedsWorkArea()
    {
        var result = MainWindow.ClampToWorkArea(
            WorkLeft, WorkTop, WorkWidth, WorkHeight,
            minWidth: 920, minHeight: 580,
            width: 920, height: 580, left: 0, top: 0);

        Assert.True(result.MinWidth <= WorkWidth,
            $"MinWidth {result.MinWidth} exceeds work width {WorkWidth}");
        Assert.True(result.MinHeight <= WorkHeight,
            $"MinHeight {result.MinHeight} exceeds work height {WorkHeight}");
    }

    [Fact]
    public void OversizedWindowIsShrunkToFit()
    {
        var result = MainWindow.ClampToWorkArea(
            WorkLeft, WorkTop, WorkWidth, WorkHeight,
            minWidth: 920, minHeight: 580,
            width: 1400, height: 900, left: 0, top: 0);

        Assert.True(result.Width <= WorkWidth, $"width {result.Width}");
        Assert.True(result.Height <= WorkHeight, $"height {result.Height}");
    }

    [Fact]
    public void WindowIsClampedIntoWorkArea()
    {
        var result = MainWindow.ClampToWorkArea(
            WorkLeft, WorkTop, WorkWidth, WorkHeight,
            minWidth: 920, minHeight: 580,
            width: 900, height: 480, left: -500, top: -300);

        Assert.True(result.Left >= WorkLeft, $"left {result.Left}");
        Assert.True(result.Top >= WorkTop, $"top {result.Top}");
        Assert.True(result.Left + result.Width <= WorkLeft + WorkWidth + 0.5,
            $"right edge {result.Left + result.Width}");
        Assert.True(result.Top + result.Height <= WorkTop + WorkHeight + 0.5,
            $"bottom edge {result.Top + result.Height}");
    }

    [Fact]
    public void LargeWorkAreaKeepsDesignMinimum()
    {
        // 2560×1440 @ 100%: nothing to shrink.
        var result = MainWindow.ClampToWorkArea(
            0, 0, 2560, 1400,
            minWidth: 920, minHeight: 580,
            width: 920, height: 580, left: 100, top: 100);

        Assert.Equal(920, result.MinWidth);
        Assert.Equal(580, result.MinHeight);
        Assert.Equal(920, result.Width);
        Assert.Equal(580, result.Height);
        Assert.Equal(100, result.Left);
        Assert.Equal(100, result.Top);
    }

    [Fact]
    public void InvalidWorkAreaIsIgnored()
    {
        var result = MainWindow.ClampToWorkArea(
            0, 0, 0, 0,
            minWidth: 920, minHeight: 580,
            width: 920, height: 580, left: 10, top: 20);

        Assert.Equal(920, result.MinWidth);
        Assert.Equal(580, result.MinHeight);
        Assert.Equal(920, result.Width);
        Assert.Equal(10, result.Left);
    }

    [Fact]
    public void SecondaryMonitorNegativeOriginIsRespected()
    {
        // Second monitor to the left: work area starts at -1366.
        var result = MainWindow.ClampToWorkArea(
            -1366, 0, 1366, 728,
            minWidth: 920, minHeight: 580,
            width: 920, height: 580, left: -3000, top: 40);

        Assert.True(result.Left >= -1366, $"left {result.Left}");
        Assert.True(result.Left + result.Width <= 0 + 0.5,
            $"right edge {result.Left + result.Width}");
        Assert.Equal(40, result.Top);
    }
}
