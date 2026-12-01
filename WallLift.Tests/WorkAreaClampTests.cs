using System;
using System.IO;
using WallLift;
using WallLift.Services;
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

    // ---- VIS-16: generic window fitting ----

    [Fact]
    public void FitSize_ShrinksTallWindowToWorkArea()
    {
        // 1366×768 @150% → work area 910×485 DIP; AI Settings is 560×580.
        var (width, height) = WindowPlacement.FitSize(910, 485, 560, 580, 12);
        Assert.Equal(560, width);
        Assert.Equal(473, height);
    }

    [Fact]
    public void FitSize_ShrinksWideWindowToo()
    {
        // A 1400-wide dialog on a 910-wide work area must be narrowed.
        var (width, height) = WindowPlacement.FitSize(910, 485, 1400, 400, 12);
        Assert.Equal(898, width);
        Assert.Equal(400, height);
    }

    [Fact]
    public void FitSize_KeepsDesignSizeOnBigScreen()
    {
        var (width, height) = WindowPlacement.FitSize(2560, 1400, 560, 580, 12);
        Assert.Equal(560, width);
        Assert.Equal(580, height);
    }

    [Theory]
    [InlineData(910, 485, 100, 50)]   // degenerate work area
    [InlineData(0, 0, 560, 580)]
    [InlineData(-10, -10, 560, 580)]
    public void FitSize_NeverGoesNegative(double workW, double workH, double designW, double designH)
    {
        var (width, height) = WindowPlacement.FitSize(workW, workH, designW, designH, 12);
        Assert.True(width >= 0, $"width {width}");
        Assert.True(height >= 0, $"height {height}");
    }

    [Fact]
    public void FitSize_AlwaysLeavesAMargin()
    {
        // Exact-fit work area still leaves the requested margin.
        var (width, height) = WindowPlacement.FitSize(572, 592, 560, 580, 12);
        Assert.Equal(560, width);
        Assert.Equal(580, height);

        var tight = WindowPlacement.FitSize(572, 592, 560, 580, 40);
        Assert.Equal(532, tight.Width);
        Assert.Equal(552, tight.Height);
    }

    // ---- VIS-17: mixed-DPI work-area conversion ----

    [Fact]
    public void WorkAreaToDip_UsesTheWindowScale()
    {
        // A secondary monitor occupying physical [-2560..0] x [0..1440].
        // The window running at 150% must see that range divided by 1.5,
        // not by the monitor's own (100%) scale.
        var dip = WindowPlacement.WorkAreaToDip(-2560, 0, 0, 1440, scale: 1.5);

        Assert.Equal(-1706.67, dip.Left, 1);
        Assert.Equal(960, dip.Height, 1);
        Assert.Equal(1706.67, dip.Width, 1);
    }

    [Fact]
    public void WorkAreaToDip_HandlesZeroAndNegativeScale()
    {
        var zero = WindowPlacement.WorkAreaToDip(0, 0, 1920, 1080, scale: 0);
        Assert.Equal(1920, zero.Width, 3);

        var negative = WindowPlacement.WorkAreaToDip(0, 0, 1920, 1080, scale: -2);
        Assert.Equal(1920, negative.Width, 3);
    }

    [Fact]
    public void MainWindowReclampsOnMonitorChange()
    {
        // VIS-17: moving the window to a smaller same-DPI monitor must
        // re-trigger the clamp — a LocationChanged subscription guarantees it.
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "WallLift.csproj")))
            dir = Path.GetDirectoryName(dir);
        var code = File.ReadAllText(Path.Combine(dir!, "MainWindow.xaml.cs"));

        Assert.Contains("LocationChanged += (_, _) => ApplyWorkAreaLimits()", code);
        Assert.Contains("_limitsMonitor = IntPtr.Zero;", code); // DPI reset
    }
}
