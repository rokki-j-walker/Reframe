using System;
using System.IO;
using System.Linq;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// LOC-12 (hardcoded English fragments), LOC-13 (AI panel statuses after a
/// language switch) and DEAD-02 (dead public members).
/// </summary>
[Collection(LocalizationCollection.Name)]
public class LocalizationHardeningTests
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

    private static string[] ProductionSources()
    {
        var root = ProjectRoot;
        return Directory
            .EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "WallLift.Tests" + Path.DirectorySeparatorChar))
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "installer" + Path.DirectorySeparatorChar))
            .ToArray();
    }

    // ---- LOC-12 ----

    [Fact]
    public void ProductionCodeHasNoHardcodedSizeUnits()
    {
        var offenders = ProductionSources()
            .SelectMany(file => File.ReadAllLines(file)
                .Select((line, index) => (file, line, index)))
            .Where(x => x.line.Contains("\" MB\"", StringComparison.Ordinal) ||
                        x.line.Contains("\" GB\"", StringComparison.Ordinal))
            .Select(x => $"{Path.GetFileName(x.file)}:{x.index + 1}: {x.line.Trim()}")
            .ToList();

        Assert.True(offenders.Count == 0,
            "size units must come from lang/*.json (LOC-12):\n" + string.Join("\n", offenders));
    }

    [Theory]
    [InlineData("en", "45 MB")]
    [InlineData("ru", "45 МБ")]
    public void SizeFormatterUsesTheLanguagePack(string language, string expected)
    {
        LocalizationService.Load(language);
        try
        {
            Assert.Equal(expected, SizeFormatter.Format(45L * 1024 * 1024));
            // Gigabytes keep the one-decimal form in both locales.
            var gb = SizeFormatter.Format(2L * 1024 * 1024 * 1024);
            Assert.Contains(language == "ru" ? "ГБ" : "GB", gb, StringComparison.Ordinal);
            Assert.DoesNotContain(" MB", gb, StringComparison.Ordinal);
        }
        finally
        {
            LocalizationService.Load("en");
        }
    }

    [Fact]
    public void ExeFilterCategoryIsLocalized()
    {
        var code = File.ReadAllText(Path.Combine(ProjectRoot, "Views", "AiSettingsPanel.xaml.cs"));

        Assert.Contains("settings.dialog.exe_files", code);
        // The old English category baked into the Filter string.
        Assert.DoesNotContain("|EXE|*.exe", code);
    }

    // ---- LOC-13 ----

    [Fact]
    public void AiPanelHooksAndUnhooksTheLanguageChangedEvent()
    {
        var code = File.ReadAllText(Path.Combine(ProjectRoot, "Views", "AiSettingsPanel.xaml.cs"));

        Assert.Contains("LocalizationService.Instance.LanguageChanged += OnLanguageChanged", code);
        Assert.Contains("LocalizationService.Instance.LanguageChanged -= OnLanguageChanged", code);
        Assert.Contains("private void OnLanguageChanged()", code);
    }

    [Fact]
    public void AiPanelStatusesGoThroughTheStoredKeyHelper()
    {
        // Every status assignment must remember its key, otherwise a language
        // switch cannot re-render it (LOC-13).
        var code = File.ReadAllText(Path.Combine(ProjectRoot, "Views", "AiSettingsPanel.xaml.cs"));

        var direct = code.Split("DownloadStatusText.Text = LocalizationService.T(\"")
            .Length - 1;
        Assert.Equal(0, direct);
        Assert.Contains("SetDownloadStatus(", code);
    }

    [Fact]
    public void LanguageChangedHasAtLeastOneSubscriber()
    {
        // DEAD-02: the event used to be raised with zero subscribers.
        var subscribers = ProductionSources()
            .Count(file => File.ReadAllText(file).Contains("LanguageChanged +=", StringComparison.Ordinal));

        Assert.True(subscribers >= 1, "no component subscribes to LanguageChanged");
    }

    // ---- DEAD-02 ----

    [Fact]
    public void ThemeManagerReportsTheModeItApplied()
    {
        // CurrentMode/ActualMode were write-only; reading them here keeps them
        // meaningful and pins what Apply records.
        ThemeManager.Apply("Dark");
        Assert.Equal("Dark", ThemeManager.CurrentMode);
        Assert.Equal("Dark", ThemeManager.ActualMode);

        ThemeManager.Apply("Light");
        Assert.Equal("Light", ThemeManager.CurrentMode);
        Assert.Equal("Light", ThemeManager.ActualMode);

        // An unknown mode falls back to System (documented behaviour).
        ThemeManager.Apply("nope");
        Assert.Equal("System", ThemeManager.CurrentMode);
    }
}
