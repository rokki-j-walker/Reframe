using System;
using System.IO;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// DOC-12: docs/backup-restore.md used to promise "read error -> defaults +
/// .corrupt-*" and "delete settings.json -> reset", while LoadObject
/// automatically recovers from .bak, creates .corrupt-* only for a
/// JsonException, and keeps the old settings when only the main file is
/// deleted. These tests pin the behaviour the document now describes.
/// </summary>
[Collection(SandboxCollection.Name)]
public class BackupRestoreDocTests : IDisposable
{
    private static readonly string RealAppData = Environment.GetEnvironmentVariable("APPDATA") ?? "";

    private readonly string _sandbox;
    private readonly string _dir;
    private readonly string _main;
    private readonly string _backup;

    public BackupRestoreDocTests()
    {
        _sandbox = Path.Combine(Path.GetTempPath(), "walllift_bakdoc_" + Guid.NewGuid().ToString("N"));
        _dir = Path.Combine(_sandbox, "WallLift");
        Directory.CreateDirectory(_dir);
        Environment.SetEnvironmentVariable("APPDATA", _sandbox);

        _main = Path.Combine(_dir, "settings.json");
        _backup = Path.Combine(_dir, "settings.json.bak");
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

    private void WriteFiles(string? main, string? backup)
    {
        if (main is not null) File.WriteAllText(_main, main);
        else if (File.Exists(_main)) File.Delete(_main);

        if (backup is not null) File.WriteAllText(_backup, backup);
        else if (File.Exists(_backup)) File.Delete(_backup);
    }

    [Fact]
    public void DeletingBothFilesReallyResetsToDefaults()
    {
        // The documented reset: both files gone -> defaults (and the app
        // treats it as a first launch).
        WriteFiles(
            """{"language":"ru","min_width":1280,"output_format":"png"}""",
            """{"language":"ru","min_width":1280,"output_format":"png"}""");

        File.Delete(_main);
        File.Delete(_backup);

        var s = SettingsStorage.LoadSettings();

        Assert.Equal("en", s.Language);
        Assert.Equal(2560, s.MinWidth);
        Assert.Equal("jpg", s.OutputFormat);
        Assert.Equal("", s.LastFolder);
        Assert.False(File.Exists(SettingsStorage.SettingsFile),
            "a reset must not recreate the file before the first save");
    }

    [Fact]
    public void DeletingOnlyTheMainFileDoesNotReset()
    {
        // Why the document insists on deleting both files: .bak wins.
        WriteFiles(
            """{"language":"ru","min_width":1280,"output_format":"png"}""",
            """{"language":"en","min_width":640,"output_format":"webp"}""");

        File.Delete(_main);

        var s = SettingsStorage.LoadSettings();

        Assert.Equal("en", s.Language);
        Assert.Equal(640, s.MinWidth);
        Assert.Equal("webp", s.OutputFormat);
    }

    [Fact]
    public void CorruptJsonIsArchivedAndRecoveredFromBackup()
    {
        // Doc claim 1: JsonException -> .corrupt-<timestamp> + .bak recovery.
        WriteFiles(
            "{ this is not json",
            """{"language":"ru","output_format":"png"}""");

        var s = SettingsStorage.LoadSettings();

        Assert.Equal("ru", s.Language);
        Assert.Equal("png", s.OutputFormat);

        var corrupt = Directory.GetFiles(_dir, "settings.json.corrupt-*");
        Assert.NotEmpty(corrupt);
    }

    [Fact]
    public void UnreadableFileIsNotArchivedAsCorrupt()
    {
        // Doc claim 2: an IO failure is not corruption, so no .corrupt-* copy
        // is made - the file is merely locked (REG-09/REG-05).
        WriteFiles(
            """{"language":"ru"}""",
            """{"language":"en","output_format":"webp"}""");

        using (new FileStream(_main, FileMode.Open, FileAccess.Read, FileShare.Write))
        {
            var s = SettingsStorage.LoadSettings();
            // Recovered from the backup, not defaulted.
            Assert.Equal("webp", s.OutputFormat);
        }

        Assert.Empty(Directory.GetFiles(_dir, "settings.json.corrupt-*"));
    }

    [Fact]
    public void DocumentDescribesTheImplementedBehaviour()
    {
        // DOC-12: the old text promised "read error -> defaults + .corrupt-*"
        // and "delete settings.json -> reset", both of which LoadObject
        // contradicts. Keep the corrected claims from regressing.
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "WallLift.csproj")))
            dir = Path.GetDirectoryName(dir);
        var doc = File.ReadAllText(Path.Combine(dir!, "docs", "backup-restore.md"));

        Assert.Contains("Удалите **оба** файла", doc);
        Assert.Contains("запись настроек **откладывается**", doc);
        Assert.Contains("`.corrupt-*` **не** создаётся", doc);
        Assert.DoesNotContain("При ошибке чтения WallLift создаёт", doc);
        Assert.DoesNotContain("Удалите `settings.json` — при следующем запуске", doc);
    }
}
