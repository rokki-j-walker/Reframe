using System;
using System.IO;
using System.Text.Json.Nodes;
using WallLift.Models;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// REG-09: when reading settings.json failed transiently (an antivirus
/// briefly locks the file), LoadObject returned an empty root *before* the
/// .bak recovery, so the next save merged onto nothing and overwrote the
/// file — losing every unknown key and, with saveProcessing=false, every
/// processing key.
///
/// The lock used below is FileAccess.Read + FileShare.Write: it makes
/// File.ReadAllText throw while File.Copy(tmp, main, true) still succeeds,
/// i.e. it reproduces exactly the dangerous "read fails, write works"
/// combination that the old code fell into.
/// </summary>
[Collection(SandboxCollection.Name)]
public class SettingsReadFailureTests : IDisposable
{
    private static readonly string RealAppData = Environment.GetEnvironmentVariable("APPDATA") ?? "";

    private string _sandbox = "";
    private string _mainFile = "";
    private FileStream? _readLock;

    public void Dispose()
    {
        ReleaseLock();
        Environment.SetEnvironmentVariable("APPDATA", RealAppData);
        try
        {
            if (!string.IsNullOrEmpty(_sandbox) && Directory.Exists(_sandbox))
                Directory.Delete(_sandbox, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void Arrange(string? backupJson)
    {
        _sandbox = Path.Combine(Path.GetTempPath(), "walllift_readfail_" + Guid.NewGuid().ToString("N"));
        var dir = Path.Combine(_sandbox, "WallLift");
        Directory.CreateDirectory(dir);
        Environment.SetEnvironmentVariable("APPDATA", _sandbox);

        _mainFile = Path.Combine(dir, "settings.json");
        File.WriteAllText(_mainFile,
            """{"schema_version":3,"custom_key":"keep-me","jpeg_quality":42,"language":"en"}""");

        if (backupJson is not null)
            File.WriteAllText(_mainFile + ".bak", backupJson);
    }

    private void LockMainFileForReading()
    {
        // Deny reads to everybody else (File.ReadAllText fails), allow writes
        // (the save itself still goes through) - verified empirically.
        _readLock = new FileStream(
            _mainFile, FileMode.Open, FileAccess.Read, FileShare.Write);
    }

    private void ReleaseLock()
    {
        _readLock?.Dispose();
        _readLock = null;
    }

    private static JsonObject ReadMain(string file) =>
        JsonNode.Parse(File.ReadAllText(file))!.AsObject();

    [Fact]
    public void UnreadableFileWithBackupMergesOntoTheBackup()
    {
        Arrange("""{"schema_version":3,"custom_key":"keep-me","jpeg_quality":42,"language":"en","appearance_mode":"Dark"}""");
        LockMainFileForReading();

        try
        {
            // saveProcessing=false: only program keys are written, so any
            // surviving processing/unknown key must come from the merge base.
            SettingsStorage.SaveSettings(
                new AppSettings { Language = "ru" }, saveProcessing: false);
        }
        finally
        {
            ReleaseLock();
        }

        var root = ReadMain(_mainFile);

        // The bug: the base was an empty root, so both keys disappeared.
        Assert.Equal("keep-me", root["custom_key"]?.GetValue<string>());
        Assert.Equal(42, root["jpeg_quality"]?.GetValue<int>());
        // The current save is still applied on top of the recovered base.
        Assert.Equal("ru", root["language"]?.GetValue<string>());
    }

    [Fact]
    public void UnreadableFileWithoutBackupIsLeftUntouched()
    {
        Arrange(backupJson: null);
        var before = File.ReadAllText(_mainFile);
        LockMainFileForReading();

        try
        {
            // Must not throw: there is simply nothing trustworthy to write.
            SettingsStorage.SaveSettings(
                new AppSettings { Language = "ru" }, saveProcessing: false);
        }
        finally
        {
            ReleaseLock();
        }

        var after = File.ReadAllText(_mainFile);

        // The bug: the file was replaced with a program-keys-only root and
        // the unknown/processing keys were gone.
        Assert.Equal(before, after);
        Assert.Contains("custom_key", after, StringComparison.Ordinal);
        Assert.Contains("jpeg_quality", after, StringComparison.Ordinal);
    }

    [Fact]
    public void SetValueAlsoSkipsWhileTheFileIsUnreadable()
    {
        Arrange(backupJson: null);
        var before = File.ReadAllText(_mainFile);
        LockMainFileForReading();

        try
        {
            SettingsStorage.SetValue("language", "ru");
        }
        finally
        {
            ReleaseLock();
        }

        Assert.Equal(before, File.ReadAllText(_mainFile));
    }

    [Fact]
    public void ALaterSaveWorksAgainOnceTheFileIsReadable()
    {
        Arrange("""{"schema_version":3,"custom_key":"keep-me"}""");
        LockMainFileForReading();
        try
        {
            SettingsStorage.SaveSettings(new AppSettings { Language = "ru" }, saveProcessing: false);
        }
        finally
        {
            ReleaseLock();
        }

        // The blocked/deferred state must not stick: the next save after the
        // lock is gone persists normally.
        SettingsStorage.SaveSettings(new AppSettings { Language = "en" }, saveProcessing: false);

        var root = ReadMain(_mainFile);
        Assert.Equal("en", root["language"]?.GetValue<string>());
        Assert.Equal("keep-me", root["custom_key"]?.GetValue<string>());
    }
}
