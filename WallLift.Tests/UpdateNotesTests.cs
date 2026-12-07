using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// VIS-28: release notes used to be clipped twice - a MaxHeight of 120 px on
/// the TextBlock (about seven lines, no tooltip, no trimming) on top of a
/// 1200-character cut in code-behind, while the window itself is NoResize.
/// </summary>
public class UpdateNotesTests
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

    private static XElement NotesElement()
    {
        var doc = XDocument.Load(Path.Combine(ProjectRoot, "UpdateWindow.xaml"));
        var notes = doc.Descendants().FirstOrDefault(e =>
            e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "NotesText"));

        return notes ?? throw new InvalidOperationException("NotesText not found in UpdateWindow.xaml");
    }

    [Fact]
    public void NotesTextIsNotHeightCapped()
    {
        var notes = NotesElement();

        Assert.Null(notes.Attribute("MaxHeight"));
        Assert.Equal("Wrap", (string?)notes.Attribute("TextWrapping"));
    }

    [Fact]
    public void NotesTextScrollsWithTheWindowContent()
    {
        // The notes must be readable by scrolling: they live inside the
        // window's ScrollViewer, which is the reason removing MaxHeight is
        // enough (the dialog itself cannot be resized).
        var scroller = NotesElement().Ancestors()
            .FirstOrDefault(e => e.Name.LocalName == "ScrollViewer");

        Assert.NotNull(scroller);
        Assert.Equal("Auto", (string?)scroller!.Attribute("VerticalScrollBarVisibility"));
    }

    [Fact]
    public void ReleaseNotesAreNotTruncatedInCode()
    {
        // A 1200-character cut hid the rest of the note with no way to read it.
        var code = File.ReadAllText(Path.Combine(ProjectRoot, "UpdateWindow.xaml.cs"));

        Assert.DoesNotContain("[..1200]", code);
        Assert.DoesNotContain("ReleaseNotes.Length > 1200", code);
        Assert.Contains("NotesText.Text = _update.ReleaseNotes;", code);
    }
}
