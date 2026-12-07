using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using WallLift.Models;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// REG-10: <c>lock (Sync)</c> only serialises threads inside one process,
/// and the temp file used to be a fixed <c>settings.json.tmp</c> shared by
/// every writer — two processes saving at the same time either collided on
/// <c>FileShare.None</c> (the second save failed with an IOException) or
/// published each other's content through <c>File.Replace</c>.
///
/// A second process is simulated the only way an in-process test can: a
/// foreign handle on the shared temp name (deterministic half), and
/// <c>WriteAtomic</c> invoked without the in-process lock from two threads
/// at once — exactly what a second process does, because it has its own
/// <c>Sync</c>. The cross-process mutex is pinned by the last two tests.
///
/// The waits are done by polling <see cref="Task.IsCompleted"/> instead of
/// blocking task operations (xUnit1031), which also keeps
/// <c>ReleaseMutex</c> on the thread that acquired it — mutex ownership is
/// thread-bound.
/// </summary>
[Collection(SandboxCollection.Name)]
public class SettingsConcurrentWriteTests : IDisposable
{
    private static readonly string RealAppData = Environment.GetEnvironmentVariable("APPDATA") ?? "";

    private readonly string _sandbox;
    private readonly string _dir;
    private readonly string _main;

    public SettingsConcurrentWriteTests()
    {
        _sandbox = Path.Combine(Path.GetTempPath(), "walllift_concurrent_" + Guid.NewGuid().ToString("N"));
        _dir = Path.Combine(_sandbox, "WallLift");
        Directory.CreateDirectory(_dir);
        Environment.SetEnvironmentVariable("APPDATA", _sandbox);
        _main = Path.Combine(_dir, "settings.json");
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

    private void Write(string content) => File.WriteAllText(_main, content);

    private static JsonObject Read(string file) =>
        JsonNode.Parse(File.ReadAllText(file))!.AsObject();

    /// <summary>Polls the task for up to <paramref name="timeoutMs"/> (xUnit1031-safe).</summary>
    private static bool WaitFor(Task task, int timeoutMs)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!task.IsCompleted && Environment.TickCount64 < deadline)
            Thread.Sleep(10);
        return task.IsCompleted;
    }

    private static bool WaitForAll(Task[] tasks, int timeoutMs)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (tasks.All(t => t.IsCompleted)) return true;
            Thread.Sleep(10);
        }
        return tasks.All(t => t.IsCompleted);
    }

    [Fact]
    public void AForeignWriterHoldingTheLegacySharedTmpDoesNotBreakTheSave()
    {
        // REG-10 (deterministic half): before the fix the save wrote to
        // exactly this path, so a concurrent process holding it made the
        // whole save fail with an IOException instead of publishing.
        Write("""{"schema_version":3,"custom_key":"keep-me","language":"en"}""");
        var legacyTmp = _main + ".tmp";
        File.WriteAllText(legacyTmp, "written-by-another-process");

        using (new FileStream(legacyTmp, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            // Must not throw — the save has its own temp file now.
            SettingsStorage.SaveSettings(new AppSettings { Language = "ru" }, saveProcessing: false);
        }

        var root = Read(_main);
        Assert.Equal("ru", root["language"]!.GetValue<string>());
        Assert.Equal("keep-me", root["custom_key"]!.GetValue<string>());
        // The foreign temp content was neither published nor overwritten.
        Assert.Equal("written-by-another-process", File.ReadAllText(legacyTmp));
        // Our own temp files are gone again — nothing is left behind.
        Assert.Empty(Directory.GetFiles(_dir, "settings.json.tmp-*"));
    }

    [Fact]
    public void TwoWritersWithoutAnInProcessLockAlwaysLeaveAValidFile()
    {
        // REG-10 (stress half): a second process has its own Sync, so the
        // in-process lock never serialises the two writers. Invoking the
        // private WriteAtomic from two threads at once reproduces that —
        // the final file must always parse, with no writer's keys lost and
        // no temp file surviving, no matter who wins the race.
        Write("""{"schema_version":3,"custom_key":"keep-me"}""");

        var writeAtomic = typeof(SettingsStorage).GetMethod(
            "WriteAtomic", BindingFlags.NonPublic | BindingFlags.Static)!;
        var errors = new ConcurrentQueue<Exception>();

        void Writer(int writerId)
        {
            for (var i = 0; i < 15; i++)
            {
                var root = new JsonObject
                {
                    ["schema_version"] = 3,
                    ["custom_key"] = "keep-me",
                    ["writer"] = writerId,
                    ["iteration"] = i,
                };
                try
                {
                    writeAtomic.Invoke(null, new object[] { root });
                }
                catch (TargetInvocationException tie) when (tie.InnerException is not null)
                {
                    errors.Enqueue(tie.InnerException);
                }
            }
        }

        var first = Task.Run(() => Writer(1));
        var second = Task.Run(() => Writer(2));
        Assert.True(WaitForAll(new[] { first, second }, 30_000),
            "the concurrent writers did not finish in time");

        Assert.True(errors.IsEmpty,
            "a concurrent save failed: " + string.Join(" | ", errors));

        var final = Read(_main); // throws if the file is not valid JSON
        Assert.Equal(3, final["schema_version"]!.GetValue<int>());
        Assert.Equal("keep-me", final["custom_key"]!.GetValue<string>());
        Assert.Empty(Directory.GetFiles(_dir, "settings.json.tmp-*"));
    }

    [Fact]
    public void EverySaveTakesTheCrossProcessWriteLock()
    {
        // REG-10: SaveSettings must serialise its whole read-merge-write
        // across processes. The test owns the named mutex the way a second
        // process would — without the cross-process lock the save finishes
        // immediately and the first assertion fails.
        Write("""{"schema_version":3}""");

        using var foreign = new Mutex(false, SettingsStorage.WriteLockName);
        Assert.True(foreign.WaitOne(TimeSpan.Zero), "the test must own the write lock");

        var save = Task.Run(() =>
            SettingsStorage.SaveSettings(new AppSettings { Language = "ru" }, saveProcessing: false));

        Assert.False(WaitFor(save, 400),
            "SaveSettings did not wait for the cross-process write lock");

        foreign.ReleaseMutex();
        Assert.True(WaitFor(save, 10_000),
            "the save did not finish after the cross-process lock was released");
        Assert.False(save.IsFaulted, "the save failed: " + save.Exception);

        Assert.Equal("ru", Read(_main)["language"]!.GetValue<string>());
    }

    [Fact]
    public void SetValueAlsoTakesTheCrossProcessWriteLock()
    {
        // The same contract for the single-key writer (first-launch
        // language, theme changes) — it is a separate code path.
        Write("""{"schema_version":3,"language":"en"}""");

        using var foreign = new Mutex(false, SettingsStorage.WriteLockName);
        Assert.True(foreign.WaitOne(TimeSpan.Zero), "the test must own the write lock");

        var write = Task.Run(() => SettingsStorage.SetValue("language", "ru"));

        Assert.False(WaitFor(write, 400),
            "SetValue did not wait for the cross-process write lock");

        foreign.ReleaseMutex();
        Assert.True(WaitFor(write, 10_000),
            "the write did not finish after the cross-process lock was released");
        Assert.False(write.IsFaulted, "the write failed: " + write.Exception);

        Assert.Equal("ru", Read(_main)["language"]!.GetValue<string>());
    }
}
