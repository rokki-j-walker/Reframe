using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// Sprint-11 P3 batch: A11Y-01/A11Y-02 (accessible names, focus order),
/// REG-11 (Start during an AI-panel operation), VIS-30/VIS-31/VIS-32
/// (progress window details) and DEAD-01 (dead x:Name declarations).
/// </summary>
public class AccessibilityAndProgressTests
{
    private static readonly XNamespace XamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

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

    private static IEnumerable<string> SourceFiles(string pattern) =>
        Directory.EnumerateFiles(ProjectRoot, pattern, SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar));

    private static IEnumerable<XElement> ElementsNamed(string xamlFile, string localName)
    {
        var doc = XDocument.Load(Path.Combine(ProjectRoot, xamlFile));
        return doc.Descendants().Where(e => e.Name.LocalName == localName);
    }

    private static string? LocKey(XElement element, string attribute) =>
        element.Attributes()
            .FirstOrDefault(a => a.Name.LocalName == attribute)
            ?.Value is { } value && value.Contains("{loc:Loc ", StringComparison.Ordinal)
            ? value["{loc:Loc ".Length..^1]
            : null;

    private static HashSet<string> LangKeys(string language)
    {
        var text = File.ReadAllText(Path.Combine(ProjectRoot, "lang", language + ".json"));
        return System.Text.Json.JsonDocument.Parse(text).RootElement
            .EnumerateObject()
            .Select(p => p.Name)
            .ToHashSet(StringComparer.Ordinal);
    }

    // ---- A11Y-01 ----

    [Fact]
    public void EveryProgressBarHasAnAccessibleName()
    {
        var bars = new[]
        {
            ("ProgressWindow.xaml", "TotalBar"),
            ("ProgressWindow.xaml", "CurrentBar"),
            ("ProgressWindow.xaml", "CompactBar"),
            ("UpdateWindow.xaml", "DownloadBar"),
            ("Views/AiSettingsPanel.xaml", "DownloadProgressBar"),
        };

        var en = LangKeys("en");
        var ru = LangKeys("ru");

        foreach (var (file, name) in bars)
        {
            var bar = ElementsNamed(file, "ProgressBar")
                .First(e => (string?)e.Attribute(XamlNamespace + "Name") == name);

            var key = LocKey(bar, "AutomationProperties.Name");
            Assert.True(key is not null,
                $"{name} in {file} has no AutomationProperties.Name (A11Y-01)");
            Assert.Contains(key!, en);
            Assert.Contains(key!, ru);
        }
    }

    // ---- A11Y-02 ----

    [Fact]
    public void StartupFocusLandsInTheContent()
    {
        var code = File.ReadAllText(Path.Combine(ProjectRoot, "MainWindow.xaml.cs"));

        // Focus is set at the end of MainWindow_Loaded, not by subscribing to
        // Loaded from inside Loaded (which would only fire next time).
        var loaded = code.IndexOf("private void MainWindow_Loaded", StringComparison.Ordinal);
        var focus = code.IndexOf("FolderBox?.Focus()", StringComparison.Ordinal);

        Assert.True(loaded >= 0, "MainWindow_Loaded not found");
        Assert.True(focus > loaded, "focus must be set while handling Loaded");
        Assert.Equal(1, code.Split("FolderBox?.Focus()").Length - 1);
    }

    [Fact]
    public void ShortcutsAreAnnouncedInTooltips()
    {
        var xaml = File.ReadAllText(Path.Combine(ProjectRoot, "MainWindow.xaml"));
        var en = File.ReadAllText(Path.Combine(ProjectRoot, "lang", "en.json"));
        var ru = File.ReadAllText(Path.Combine(ProjectRoot, "lang", "ru.json"));

        Assert.Contains("settings.buttons.start_tooltip", xaml);
        Assert.Contains("(Ctrl+Enter)", en);
        Assert.Contains("(Ctrl+Enter)", ru);
        Assert.Contains("(Ctrl+O)", en);
        Assert.Contains("(Ctrl+O)", ru);

        // F1 must still open the shortcut list.
        var code = File.ReadAllText(Path.Combine(ProjectRoot, "MainWindow.xaml.cs"));
        Assert.Contains("Key.F1", code);
    }

    // ---- REG-11 ----

    [Fact]
    public void AiPanelExposesItsBusyState()
    {
        var code = File.ReadAllText(Path.Combine(ProjectRoot, "Views", "AiSettingsPanel.xaml.cs"));

        Assert.Contains("public bool IsBusy", code);
        Assert.Contains("public event EventHandler<bool>? BusyChanged", code);
        Assert.Contains("IsBusy = busy;", code);
        Assert.Contains("BusyChanged?.Invoke(this, busy);", code);
    }

    [Fact]
    public void StartIsGuardedWhileTheAiPanelIsBusy()
    {
        var code = File.ReadAllText(Path.Combine(ProjectRoot, "MainWindow.xaml.cs"));

        // The guard must be in Start_Click, before the busy flag is claimed,
        // so Ctrl+Enter (which bypasses the disabled button) is covered too.
        var start = code.IndexOf("private async void Start_Click", StringComparison.Ordinal);
        // Match the whole statement so wrapping it in `if (false && ...)` —
        // i.e. disabling the guard — still fails this test.
        var guard = code.IndexOf("if (AiInlinePanel is { IsBusy: true }) return;", StringComparison.Ordinal);

        Assert.True(start >= 0, "Start_Click not found");
        Assert.True(guard > start, "REG-11 guard missing in Start_Click");
        Assert.Contains("AiInlinePanel.BusyChanged +=", code);
    }

    // ---- VIS-30 / VIS-31 / VIS-32 ----

    [Fact]
    public void ProgressListItemsCarryTheirFullPathAsToolTip()
    {
        var code = File.ReadAllText(Path.Combine(ProjectRoot, "ProgressWindow.xaml.cs"));
        var addItem = code.IndexOf("private static void AddItem", StringComparison.Ordinal);
        var body = code[addItem..(addItem + 600)];

        Assert.Contains("ToolTip = file", body);
    }

    [Fact]
    public void CrashPathDoesNotClaimAConflictingErrorCount()
    {
        var code = File.ReadAllText(Path.Combine(ProjectRoot, "ProgressWindow.xaml.cs"));
        var crash = code.IndexOf("Processing failed unexpectedly", StringComparison.Ordinal);
        Assert.True(crash >= 0, "crash handler not found");

        // The old text claimed "Errors: 1" while the header read 0.
        var body = code[crash..(crash + 900)];
        Assert.DoesNotContain("progress.finished_errors", body);
        Assert.Contains("progress.failed", body);
        Assert.Contains("ErrorReportText.Text = LocalizationService.T(\"progress.failed\")", body);

        var en = LangKeys("en");
        var ru = LangKeys("ru");
        Assert.Contains("progress.failed", en);
        Assert.Contains("progress.failed", ru);
    }

    [Fact]
    public void AdaptiveHeightNeverRaisesTheRelaxedMinimum()
    {
        var code = File.ReadAllText(Path.Combine(ProjectRoot, "ProgressWindow.xaml.cs"));
        var apply = code.IndexOf("private void ApplyAdaptiveHeight", StringComparison.Ordinal);
        Assert.True(apply >= 0, "ApplyAdaptiveHeight not found");

        var body = code[apply..(apply + 700)];
        Assert.Contains("_normalMinHeight = Math.Min(360, MinHeight);", body);
        Assert.DoesNotContain("_normalMinHeight = 360;", body);
    }

    // ---- DEAD-01 ----

    [Fact]
    public void NoXNameIsDeclaredAndNeverReferenced()
    {
        // An x:Name is an automation/lookup handle: it must be used from
        // code-behind, referenced by another XAML file, or picked up by the
        // test scripts (ui-matrix/ui-smoke use them as AutomationIds).
        var xamlFiles = SourceFiles("*.xaml").ToList();
        var otherFiles = SourceFiles("*.xaml")
            .Concat(SourceFiles("*.cs"))
            .Concat(SourceFiles("*.ps1"))
            .ToList();

        var dead = new List<string>();

        foreach (var file in xamlFiles)
        {
            XDocument doc;
            try { doc = XDocument.Load(file); }
            catch (Exception ex) { throw new InvalidOperationException($"Cannot parse {file}", ex); }

            var declared = doc.Descendants()
                .Attributes(XamlNamespace + "Name")
                .Select(a => a.Value)
                // WPF looks template parts up by name (TextBox needs
                // PART_ContentHost, ComboBox needs PART_Popup): they are a
                // contract, not a dead handle (DEAD-01 allowlist).
                .Where(n => !n.StartsWith("PART_", StringComparison.Ordinal))
                .Distinct(StringComparer.Ordinal)
                .ToList();

            if (declared.Count == 0) continue;

            var ownText = File.ReadAllText(file);
            foreach (var name in declared)
            {
                var elsewhere = otherFiles
                    .Where(f => !string.Equals(f, file, StringComparison.OrdinalIgnoreCase))
                    .Any(f => File.ReadAllText(f).Contains(name, StringComparison.Ordinal));

                // Occurrences in this file minus its own declaration.
                var ownCount = CountOccurrences(ownText, name) - 1;

                if (!elsewhere && ownCount <= 0)
                    dead.Add($"{Path.GetFileName(file)}: {name}");
            }
        }

        Assert.True(dead.Count == 0,
            "dead x:Name declarations (remove them or reference them):\n" +
            string.Join("\n", dead));
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = text.IndexOf(value, StringComparison.Ordinal);
        while (index >= 0)
        {
            count++;
            index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal);
        }

        return count;
    }
}
