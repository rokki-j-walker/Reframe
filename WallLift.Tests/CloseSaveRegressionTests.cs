using System;
using System.IO;
using System.Text.Json.Nodes;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// Regression tests for REG-01: closing MainWindow must save settings and
/// window placement. The original bug was a missing Closing subscription in
/// MainWindow.xaml, which no logic-level test could catch — hence the XAML
/// assertion below.
/// </summary>
[Collection(SandboxCollection.Name)]
public class CloseSaveRegressionTests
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

    [Fact]
    public void MainWindowSubscribesToClosing()
    {
        // REG-01: without this attribute Window_Closing never runs and the
        // window placement / processing settings are silently lost.
        var xaml = File.ReadAllText(Path.Combine(ProjectRoot, "MainWindow.xaml"));
        Assert.Contains("Closing=\"Window_Closing\"", xaml);
    }

    [Fact]
    public void WindowClosingHandlerExists()
    {
        var code = File.ReadAllText(Path.Combine(ProjectRoot, "MainWindow.xaml.cs"));
        Assert.Contains("private void Window_Closing(", code);
        // Placement must be captured even when collecting settings fails.
        Assert.Contains("_settings.WindowLeft", code);
        Assert.Contains("_settings.WindowMaximized", code);
    }

    [Fact]
    public void ProgressIsShownBeforeMainWindowHides()
    {
        // REL-14: Hide() must never precede progress.Show(), otherwise a
        // failing Show() leaves an invisible application behind.
        var code = File.ReadAllText(Path.Combine(ProjectRoot, "MainWindow.xaml.cs"));
        var showIndex = code.IndexOf("progress.Show();", StringComparison.Ordinal);
        var hideIndex = code.IndexOf("Hide();", StringComparison.Ordinal);

        Assert.True(showIndex >= 0, "progress.Show() not found");
        Assert.True(hideIndex >= 0, "Hide() not found");
        Assert.True(showIndex < hideIndex,
            "Hide() must come after progress.Show() so the main window stays reachable on failure");

        // And the recovery path must bring the main window back.
        Assert.Contains("if (!IsVisible)", code);
    }

    [Fact]
    public void SaveSettingsPersistsWindowPlacementWithoutProcessing()
    {
        // SaveSettingsCheck=false must still keep program settings (FUN-02).
        var file = WriteTempSettings("{}");
        try
        {
            var s = new WallLift.Models.AppSettings
            {
                Language = "ru",
                AppearanceMode = "Dark",
                WindowLeft = -2520,
                WindowTop = 40,
                WindowWidth = 1150,
                WindowHeight = 725,
                WindowMaximized = true,
                SaveSettings = false,
            };

            SettingsStorage.SaveSettings(s, saveProcessing: false);

            var root = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            Assert.Equal(-2520, root["window_left"]!.GetValue<double>());
            Assert.Equal(40, root["window_top"]!.GetValue<double>());
            Assert.Equal(1150, root["window_width"]!.GetValue<double>());
            Assert.Equal(725, root["window_height"]!.GetValue<double>());
            Assert.True(root["window_maximized"]!.GetValue<bool>());
            Assert.Equal("ru", root["language"]!.GetValue<string>());
            Assert.Equal("Dark", root["appearance_mode"]!.GetValue<string>());
            // Processing keys must NOT be written when saveProcessing=false.
            Assert.False(root.ContainsKey("jpeg_quality"));
            Assert.False(root.ContainsKey("min_width"));
            // TST-05/REG-04: the opt-out itself is a program preference and
            // must be persisted even when processing keys are skipped —
            // otherwise "Save last settings" = false never survives a restart.
            Assert.True(root.ContainsKey("save_settings"),
                "REG-04: save_settings must always be written");
            Assert.False(root["save_settings"]!.GetValue<bool>());
        }
        finally
        {
            TryDelete(file);
        }
    }

    [Fact]
    public void SaveSettingsOptInIsPersistedToo()
    {
        // TST-05: mirror case — the flag must not be written only as false,
        // and a regression that drops the line fails both directions.
        var file = WriteTempSettings("{}");
        try
        {
            var s = new WallLift.Models.AppSettings { Language = "en", SaveSettings = true };
            SettingsStorage.SaveSettings(s, saveProcessing: false);

            var root = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            Assert.True(root.ContainsKey("save_settings"),
                "REG-04: save_settings must always be written");
            Assert.True(root["save_settings"]!.GetValue<bool>());
        }
        finally
        {
            TryDelete(file);
        }
    }

    [Fact]
    public void SaveSettingsKeepsUnknownKeysAndIgnoresLegacyOnes()
    {
        var file = WriteTempSettings(
            """{"theme_mode":"folder","custom_key":"keep-me","language":"en"}""");
        try
        {
            var s = new WallLift.Models.AppSettings { Language = "ru" };
            SettingsStorage.SaveSettings(s, saveProcessing: false);

            var root = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            Assert.Equal("keep-me", root["custom_key"]!.GetValue<string>());
            Assert.Equal("ru", root["language"]!.GetValue<string>());
            // No legacy migration anymore (2026-12-09): unknown/legacy keys
            // stay in the file untouched - they are simply never read.
            Assert.True(root.ContainsKey("theme_mode"));
            Assert.Equal(3, root["schema_version"]!.GetValue<int>());
        }
        finally
        {
            TryDelete(file);
        }
    }

    [Fact]
    public void CorruptSettingsFileDoesNotThrow()
    {
        var file = WriteTempSettings("{ this is not json");
        try
        {
            // LoadSettings must fall back to defaults instead of crashing.
            var s = SettingsStorage.LoadSettings();
            Assert.True(s.MinWidth > 0);
            Assert.Equal("jpg", s.OutputFormat);
        }
        finally
        {
            TryDelete(file);
        }
    }

    private static string WriteTempSettings(string content)
    {
        // SettingsStorage resolves the path from APPDATA, so point it at a
        // sandbox for the duration of the test.
        var dir = Path.Combine(Path.GetTempPath(), "walllift_settings_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _sandbox = dir;
        Environment.SetEnvironmentVariable("APPDATA", dir);
        var file = Path.Combine(dir, "Reframe", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
        return file;
    }

    private static string? _sandbox;

    private static void TryDelete(string file)
    {
        try
        {
            Environment.SetEnvironmentVariable("APPDATA", _realAppData);
            var dir = Path.GetDirectoryName(Path.GetDirectoryName(file)!);
            if (dir is not null && Directory.Exists(dir)) Directory.Delete(dir, true);
        }
        catch { }
    }

    private static readonly string? _realAppData = Environment.GetEnvironmentVariable("APPDATA");
}
