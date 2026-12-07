using System;
using System.Collections.Generic;
using System.IO;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// PERF-14: <c>SettingsDir</c> must resolve the path once per APPDATA value
/// (no filesystem work per access, no disk creator per log line) while
/// staying fully reactive to the APPDATA swaps performed by the test
/// sandboxes — the cache key is the APPDATA value itself (TST-08).
/// </summary>
[Collection(SandboxCollection.Name)]
public sealed class SettingsDirCacheTests : IDisposable
{
    private static readonly string RealAppData = Environment.GetEnvironmentVariable("APPDATA") ?? "";

    private readonly List<string> _sandboxes = new();

    public void Dispose()
    {
        // Restore first, then delete — a sandbox must never be the active
        // APPDATA while it disappears (TST-08 house pattern).
        Environment.SetEnvironmentVariable("APPDATA", RealAppData);
        foreach (var dir in _sandboxes)
        {
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Creates a fresh sandbox and points APPDATA at it.</summary>
    private string UseNewSandbox()
    {
        var dir = Path.Combine(Path.GetTempPath(), "walllift_dircache_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _sandboxes.Add(dir);
        Environment.SetEnvironmentVariable("APPDATA", dir);
        return dir;
    }

    [Fact]
    public void RepeatedResolutionAndWarmLogLinesDoNoDiskWork()
    {
        UseNewSandbox();

        // Warm both paths: the first access migrates/creates the settings
        // directory, the first line creates the log folder.
        _ = SettingsStorage.SettingsDir;
        LogService.Info("perf14-warmup");

        var resolveOps = SettingsStorage.SettingsDirDiskOps;
        var createOps = LogService.LogDirCreateOps;

        for (var i = 0; i < 50; i++)
            _ = SettingsStorage.SettingsDir;
        LogService.Info("perf14-probe-line");

        // AC PERF-14: a repeat access and one warm log line must not touch
        // the resolver or the disk creator at all.
        Assert.Equal(resolveOps, SettingsStorage.SettingsDirDiskOps);
        Assert.Equal(createOps, LogService.LogDirCreateOps);
    }

    [Fact]
    public void ChangingAppDataReResolvesTheDirectory()
    {
        var first = UseNewSandbox();
        var firstDir = SettingsStorage.SettingsDir;

        var second = UseNewSandbox();
        var secondDir = SettingsStorage.SettingsDir;

        Assert.Equal(Path.Combine(second, "WallLift"), secondDir);
        Assert.NotEqual(firstDir, secondDir);

        // The cache key is the APPDATA value itself: switching back must
        // return the first directory again — TestProfileSandbox and the
        // per-test redirectors rely on exactly this behaviour.
        Environment.SetEnvironmentVariable("APPDATA", first);
        Assert.Equal(firstDir, SettingsStorage.SettingsDir);
    }

    [Fact]
    public void LegacyImageSizerFolderIsMigratedOnFirstResolution()
    {
        var sandbox = UseNewSandbox();
        var legacy = Path.Combine(sandbox, "ImageSizer");
        Directory.CreateDirectory(legacy);
        File.WriteAllText(Path.Combine(legacy, "settings.json"), """{"language":"ru"}""");

        var dir = SettingsStorage.SettingsDir;

        Assert.Equal(Path.Combine(sandbox, "WallLift"), dir);
        Assert.True(File.Exists(Path.Combine(dir, "settings.json")),
            "the legacy settings.json must be moved by the first resolution");
        Assert.False(Directory.Exists(legacy));
    }
}
