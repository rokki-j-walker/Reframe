using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// VIS-29: every dialog must clamp itself to the monitor's work area.
/// AiSettings/Progress/MessageDialog already do; Design, Update and
/// FirstLaunch are fixed-size (NoResize), so on a small work area
/// (1366x768 @200% ~= 683x360 DIP) their button rows fall off-screen and the
/// user cannot resize the window to recover them.
/// </summary>
public class WindowFitTests
{
    private static string ProjectRoot
    {
        get
        {
            var dir = AppContext.BaseDirectory;
            while (dir is not null && !File.Exists(Path.Combine(dir, "WallLift.csproj")))
                dir = Path.GetDirectoryName(dir);
            return dir ?? throw new InvalidOperationException("Project root not found.");
        }
    }

    [Theory]
    [InlineData("DesignWindow.xaml.cs")]
    [InlineData("UpdateWindow.xaml.cs")]
    [InlineData("FirstLaunchWindow.xaml.cs")]
    public void FixedSizeDialogClampsItselfToTheWorkArea(string file)
    {
        var code = File.ReadAllText(Path.Combine(ProjectRoot, file));

        Assert.Contains("WindowPlacement.FitToWorkArea(this)", code);
        // Must run before the window is shown, otherwise the user sees the
        // window jump (or never see the clamp at all).
        Assert.Contains("SourceInitialized +=", code);
    }

    [Theory]
    [InlineData("AiSettingsWindow.xaml.cs")]
    [InlineData("ProgressWindow.xaml.cs")]
    public void AlreadyFittingWindowsKeepTheClamp(string file)
    {
        var code = File.ReadAllText(Path.Combine(ProjectRoot, file));

        Assert.Contains("WindowPlacement.FitToWorkArea", code);
    }

    [Fact]
    public void MessageDialogIsBoundedByDesign()
    {
        // MessageDialog does not use FitToWorkArea (SizeToContent=Height):
        // its width is fixed, the height is capped and the body is limited
        // by VIS-16's ApplyBodyHeightLimit.
        var doc = XDocument.Load(Path.Combine(ProjectRoot, "Views/MessageDialogWindow.xaml"));
        var window = doc.Descendants().First(e => e.Name.LocalName == "Window");

        Assert.NotNull(window.Attribute("Width"));
        Assert.NotNull(window.Attribute("MaxHeight"));

        var code = File.ReadAllText(Path.Combine(ProjectRoot, "Views/MessageDialogWindow.xaml.cs"));
        Assert.Contains("ApplyBodyHeightLimit", code);
    }

    [Fact]
    public void EveryWindowClampIsWiredExactlyOnce()
    {
        // A duplicated subscription would clamp twice; a missing one is the
        // original defect. Count them per file.
        foreach (var file in new[] { "DesignWindow.xaml.cs", "UpdateWindow.xaml.cs", "FirstLaunchWindow.xaml.cs" })
        {
            var code = File.ReadAllText(Path.Combine(ProjectRoot, file));
            var count = code.Split("WindowPlacement.FitToWorkArea(this)").Length - 1;

            Assert.Equal(1, count);
        }
    }
}
