using System;
using System.IO;
using System.Text.Json.Nodes;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

public class SettingsMigrationTests : IDisposable
{
    private readonly string _dir;

    public SettingsMigrationTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "walllift_migrate_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private string ArchivePath => Path.Combine(_dir, "legacy.json");

    [Fact]
    public void LegacyKeysAreRemovedAndArchived()
    {
        var root = new JsonObject
        {
            ["schema_version"] = 2,
            ["theme_mode"] = "folder",
            ["theme_id"] = "default",
            ["color_theme"] = "default",
            ["size_preset"] = "Указать вручную",
            ["appearance_mode"] = "Dark",
            ["size_preset_id"] = "wfhd",
        };

        var removed = SettingsStorage.MigrateLegacyKeys(root, ArchivePath);

        Assert.Equal(4, removed.Count);
        Assert.False(root.ContainsKey("theme_mode"));
        Assert.False(root.ContainsKey("theme_id"));
        Assert.False(root.ContainsKey("color_theme"));
        Assert.False(root.ContainsKey("size_preset"));
        // Current keys must survive untouched.
        Assert.Equal("Dark", root["appearance_mode"]!.GetValue<string>());
        Assert.Equal("wfhd", root["size_preset_id"]!.GetValue<string>());
        Assert.Equal(3, root["schema_version"]!.GetValue<int>());
    }

    [Fact]
    public void ArchiveKeepsOriginalValues()
    {
        var root = new JsonObject
        {
            ["schema_version"] = 2,
            ["theme_mode"] = "folder",
            ["size_preset"] = "Указать вручную",
        };

        SettingsStorage.MigrateLegacyKeys(root, ArchivePath);

        var archive = JsonNode.Parse(File.ReadAllText(ArchivePath))!.AsObject();
        Assert.Single(archive);
        var entry = archive.First().Value!.AsObject();
        Assert.Equal("folder", entry["theme_mode"]!.GetValue<string>());
        Assert.Equal("Указать вручную", entry["size_preset"]!.GetValue<string>());
        Assert.Equal(2, entry["from_schema"]!.GetValue<int>());
    }

    [Fact]
    public void MigrationIsIdempotent()
    {
        var root = new JsonObject { ["schema_version"] = 2, ["theme_id"] = "default" };

        Assert.Single(SettingsStorage.MigrateLegacyKeys(root, ArchivePath));
        var second = SettingsStorage.MigrateLegacyKeys(root, ArchivePath);

        Assert.Empty(second);
        Assert.False(SettingsStorage.HasLegacyKeys(root));
        // Only one archive entry on the second run.
        var archive = JsonNode.Parse(File.ReadAllText(ArchivePath))!.AsObject();
        Assert.Single(archive);
    }

    [Fact]
    public void AlreadyMigratedFileIsLeftAlone()
    {
        var root = new JsonObject
        {
            ["schema_version"] = 3,
            ["appearance_mode"] = "Light",
        };

        Assert.Empty(SettingsStorage.MigrateLegacyKeys(root, ArchivePath));
        Assert.False(File.Exists(ArchivePath));
        Assert.Equal("Light", root["appearance_mode"]!.GetValue<string>());
    }

    [Fact]
    public void FileWithoutSchemaVersionIsTreatedAsLegacy()
    {
        // Python-era files had no schema_version at all.
        var root = new JsonObject { ["theme_mode"] = "folder", ["language"] = "ru" };

        var removed = SettingsStorage.MigrateLegacyKeys(root, ArchivePath);

        Assert.Contains("theme_mode", removed);
        Assert.False(root.ContainsKey("theme_mode"));
        Assert.Equal("ru", root["language"]!.GetValue<string>());
        Assert.Equal(3, root["schema_version"]!.GetValue<int>());
    }

    [Fact]
    public void UnknownKeysSurviveMigration()
    {
        // Merge-save must keep keys we do not know about (REG-03 rule 4).
        var root = new JsonObject
        {
            ["schema_version"] = 2,
            ["theme_mode"] = "folder",
            ["some_future_key"] = 42,
        };

        SettingsStorage.MigrateLegacyKeys(root, ArchivePath);

        Assert.Equal(42, root["some_future_key"]!.GetValue<int>());
        Assert.False(root.ContainsKey("theme_mode"));
    }

    [Fact]
    public void HasLegacyKeysDetectsEachKey()
    {
        Assert.True(SettingsStorage.HasLegacyKeys(new JsonObject { ["theme_mode"] = "x" }));
        Assert.True(SettingsStorage.HasLegacyKeys(new JsonObject { ["theme_id"] = "x" }));
        Assert.True(SettingsStorage.HasLegacyKeys(new JsonObject { ["color_theme"] = "x" }));
        Assert.True(SettingsStorage.HasLegacyKeys(new JsonObject { ["size_preset"] = "x" }));
        Assert.False(SettingsStorage.HasLegacyKeys(new JsonObject { ["language"] = "ru" }));
    }

    [Fact]
    public void CorruptArchiveDoesNotBlockMigration()
    {
        File.WriteAllText(ArchivePath, "{ not valid json");
        var root = new JsonObject { ["schema_version"] = 2, ["theme_mode"] = "folder" };

        // Must not throw; the key still has to be dropped from the live file.
        var removed = SettingsStorage.MigrateLegacyKeys(root, ArchivePath);

        Assert.Contains("theme_mode", removed);
        Assert.False(root.ContainsKey("theme_mode"));
    }
}
