using System;
using System.IO;
using System.Text.Json.Nodes;
using WallLift.Models;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// TST-06: the branches of SettingsStorage that were covered by nothing —
/// the _mainFileHealthy invariant (REG-05), .tmp cleanup, the validation
/// clamps of LoadSettings and a schema_version from the future.
/// REG-09 (locked file) lives in SettingsReadFailureTests, .corrupt-*
/// recovery in BackupRestoreDocTests.
/// </summary>
[Collection(SandboxCollection.Name)]
public class SettingsStorageBranchTests : IDisposable
{
    private static readonly string RealAppData = Environment.GetEnvironmentVariable("APPDATA") ?? "";

    private readonly string _sandbox;
    private readonly string _dir;
    private readonly string _main;
    private readonly string _backup;
    private readonly string _tmp;

    public SettingsStorageBranchTests()
    {
        _sandbox = Path.Combine(Path.GetTempPath(), "walllift_branches_" + Guid.NewGuid().ToString("N"));
        _dir = Path.Combine(_sandbox, "WallLift");
        Directory.CreateDirectory(_dir);
        Environment.SetEnvironmentVariable("APPDATA", _sandbox);

        _main = Path.Combine(_dir, "settings.json");
        _backup = _main + ".bak";
        _tmp = _main + ".tmp";
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("APPDATA", RealAppData);
        try
        {
            if (Directory.Exists(_sandbox)) Directory.Delete(_sandbox, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void Write(string file, string content) => File.WriteAllText(file, content);

    private static JsonObject Read(string file) =>
        JsonNode.Parse(File.ReadAllText(file))!.AsObject();

    // ---- REG-05: the _mainFileHealthy invariant ----

    [Fact]
    public void CorruptMainFileIsRecoveredWithoutClobberingTheBackup()
    {
        Write(_main, "{ this is not json");
        Write(_backup, """{"custom_key":"keep-me","language":"en"}""");

        SettingsStorage.SaveSettings(new AppSettings { Language = "ru" }, saveProcessing: false);

        var main = Read(_main);
        Assert.Equal("ru", main["language"]!.GetValue<string>());
        // The merge base was the backup, so unknown keys survive.
        Assert.Equal("keep-me", main["custom_key"]!.GetValue<string>());

        // The backup must be left alone: it still holds the last good copy,
        // not the corrupt content it was supposed to replace.
        Assert.Equal("""{"custom_key":"keep-me","language":"en"}""", File.ReadAllText(_backup));
        Assert.NotEmpty(Directory.GetFiles(_dir, "settings.json.corrupt-*"));
    }

    [Fact]
    public void HealthyMainFileDoesRotateTheBackup()
    {
        // The inverse invariant: a successful save on a healthy file must
        // refresh .bak, otherwise REG-05 recovery would resurrect stale data.
        Write(_main, """{"custom_key":"first","language":"en"}""");

        SettingsStorage.SaveSettings(new AppSettings { Language = "ru" }, saveProcessing: false);

        var backup = Read(_backup);
        Assert.Equal("first", backup["custom_key"]!.GetValue<string>());
        Assert.Equal("en", backup["language"]!.GetValue<string>());
    }

    // ---- WriteAtomic cleanup ----

    [Fact]
    public void SuccessfulSaveLeavesNoTempFile()
    {
        Write(_main, "{}");
        SettingsStorage.SaveSettings(new AppSettings { Language = "ru" }, saveProcessing: false);

        Assert.False(File.Exists(_tmp), "the atomic write must clean up its .tmp");
        Assert.True(File.Exists(_main));
    }

    [Fact]
    public void BlockedSaveLeavesNoTempFileBehind()
    {
        Write(_main, """{"language":"en"}""");
        Write(_backup, """{"language":"en"}""");

        using (new FileStream(_main, FileMode.Open, FileAccess.Read, FileShare.Write))
        {
            // REG-09: the write is skipped (no trustworthy base) or goes
            // through File.Copy — either way no .tmp may survive.
            SettingsStorage.SaveSettings(new AppSettings { Language = "ru" }, saveProcessing: false);
        }

        Assert.False(File.Exists(_tmp), "a failed/skipped save must not leave .tmp behind");
    }

    // ---- LoadSettings validation clamps ----

    [Theory]
    [InlineData("""{"min_width":0}""", 2560, 1080)]
    [InlineData("""{"min_width":-5}""", 2560, 1080)]
    // FUN-23: a legal-looking but absurd target (25600x1080 is under the
    // budget, 50000x50000 is not) must be reset instead of failing every file.
    [InlineData("""{"min_width":50000,"min_height":50000}""", 2560, 1080)]
    public void AbsurdSizeTargetsFallBackToDefaults(string json, int width, int height)
    {
        Write(_main, json);

        var s = SettingsStorage.LoadSettings();

        Assert.Equal(width, s.MinWidth);
        Assert.Equal(height, s.MinHeight);
    }

    [Theory]
    [InlineData("""{"jpeg_quality":0}""", 100)]
    [InlineData("""{"jpeg_quality":101}""", 100)]
    [InlineData("""{"jpeg_quality":42}""", 42)]
    public void QualityIsClampedToOneHundred(string json, int expected)
    {
        Write(_main, json);
        Assert.Equal(expected, SettingsStorage.LoadSettings().JpegQuality);
    }

    [Theory]
    [InlineData("""{"max_workers":0}""", 1)]
    [InlineData("""{"max_workers":999}""", 64)]
    [InlineData("""{"max_workers":8}""", 8)]
    public void WorkerCountIsClamped(string json, int expected)
    {
        Write(_main, json);
        Assert.Equal(expected, SettingsStorage.LoadSettings().MaxWorkers);
    }

    [Theory]
    [InlineData("""{"output_format":"bogus"}""", "jpg")]
    [InlineData("""{"output_format":"png"}""", "png")]
    [InlineData("""{"appearance_mode":"Pink"}""", "System")]
    [InlineData("""{"source_mode":"somewhere"}""", "folder")]
    public void HandEditedTextValuesAreNormalized(string json, string expected)
    {
        Write(_main, json);

        var s = SettingsStorage.LoadSettings();
        var actual = json.Contains("output_format", StringComparison.Ordinal) ? s.OutputFormat
            : json.Contains("appearance_mode", StringComparison.Ordinal) ? s.AppearanceMode
            : s.SourceMode;

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("""{"ai_scale":9}""", 4)]
    [InlineData("""{"ai_scale":3}""", 3)]
    [InlineData("""{"window_width":100}""", 920)]
    [InlineData("""{"window_height":10}""", 580)]
    public void HandEditedNumericValuesAreNormalized(string json, int expected)
    {
        Write(_main, json);

        var s = SettingsStorage.LoadSettings();
        // Compared as double: WindowWidth/WindowHeight are doubles by design.
        double actual = json.Contains("ai_scale", StringComparison.Ordinal) ? s.AiScale
            : json.Contains("window_width", StringComparison.Ordinal) ? s.WindowWidth
            : s.WindowHeight;

        Assert.Equal(expected, actual, 3);
    }

    [Fact]
    public void MissingFileYieldsTheDocumentedDefaults()
    {
        // Nothing on disk at all (no .bak either) — the documented defaults.
        var s = SettingsStorage.LoadSettings();

        Assert.Equal(2560, s.MinWidth);
        Assert.Equal(1080, s.MinHeight);
        Assert.Equal(100, s.JpegQuality);
        Assert.Equal("jpg", s.OutputFormat);
        Assert.Equal("en", s.Language);
        Assert.Equal(4, s.MaxWorkers);
        Assert.Equal("System", s.AppearanceMode);
        Assert.False(File.Exists(_main), "reading must not create the file");
    }

    // ---- schema_version from the future ----

    [Fact]
    public void FutureSchemaVersionIsNeitherDowngradedNorRewritten()
    {
        Write(_main, """{"schema_version":99,"language":"en"}""");

        var loaded = SettingsStorage.LoadSettings();
        Assert.Equal(99, loaded.SchemaVersion);

        SettingsStorage.SaveSettings(new AppSettings { Language = "ru" }, saveProcessing: false);

        // RaiseSchemaVersion only ever raises, so a newer file stays newer —
        // an older client must not claim it understands schema 99.
        Assert.Equal(99, Read(_main)["schema_version"]!.GetValue<int>());
    }
}
