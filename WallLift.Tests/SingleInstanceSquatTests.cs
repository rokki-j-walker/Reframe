using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// SEC-18: a local process squatting the single-instance names used to make
/// the app show "already running" (or silently lose activation) with
/// nothing in the log but that generic fact. These tests pin the fix: the
/// conflict log for an owned mutex, the reclaim of a merely-created one,
/// the explicit pipe-name conflict message and the presence of the
/// explicit DACLs.
///
/// The class lives in <see cref="SingleInstanceCollection"/> (globally
/// serialised), so redirecting APPDATA to read the log is safe — the same
/// house pattern as LogServiceTests.
/// </summary>
[Collection(SingleInstanceCollection.Name)]
public class SingleInstanceSquatTests : IDisposable
{
    private static readonly string RealAppData = Environment.GetEnvironmentVariable("APPDATA") ?? "";

    private string _sandbox = "";

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("APPDATA", RealAppData);
        try
        {
            if (!string.IsNullOrEmpty(_sandbox) && Directory.Exists(_sandbox))
                Directory.Delete(_sandbox, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void ArrangeSandbox()
    {
        _sandbox = Path.Combine(Path.GetTempPath(), "walllift_squat_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_sandbox);
        Environment.SetEnvironmentVariable("APPDATA", _sandbox);
    }

    private static string DailyLogPath =>
        Path.Combine(LogService.LogDir, $"walllift-{DateTime.Now:yyyyMMdd}.log");

    [Fact]
    public void ForeignMutexHoldIsLoggedAsAConflictNotJustAlreadyRunning()
    {
        // AC of SEC-18: when another process holds the mutex, the log must
        // say what happened (name + squatting possibility), not just the
        // generic "already running" the user sees.
        //
        // The squatter must live on a *dedicated* thread: Windows mutexes
        // are reentrant per thread, and xUnit runs tests on threadpool
        // threads — a Task.Run claim could end up on the very thread that
        // owns the mutex (after the first await parks the test) and would
        // then "succeed" reentrantly.
        ArrangeSandbox();
        var mutexName = "WallLift.Tests.Squat." + Guid.NewGuid().ToString("N");
        using var squatterOwns = new ManualResetEventSlim(false);
        using var squatterRelease = new ManualResetEventSlim(false);
        var squatter = new Thread(() =>
        {
            using var held = new Mutex(true, mutexName, out var owned);
            if (owned) squatterOwns.Set();
            squatterRelease.Wait();
        }) { IsBackground = true };
        squatter.Start();
        Assert.True(squatterOwns.Wait(TimeSpan.FromSeconds(5)),
            "precondition: the squatter owns the name");

        Mutex? claimed = null;
        try
        {
            claimed = SingleInstanceService.ClaimInstanceMutex(mutexName, out var isPrimary);

            Assert.False(isPrimary, "a mutex owned by another process must not be claimed");

            var log = File.ReadAllText(DailyLogPath);
            Assert.Contains(mutexName, log);
            Assert.Contains("SEC-18", log);
            Assert.Contains("squatting", log, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            // Never owned by the claimer — disposing closes the handle only.
            claimed?.Dispose();
            squatterRelease.Set();
            squatter.Join(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public void AnExistingButUnownedMutexIsReclaimedInsteadOfBlockingStartup()
    {
        // SEC-18 case 2: a squatter that only *creates* the object (the
        // classic squat) must not leave the app saying "already running"
        // forever — the claim takes the free ownership and continues.
        ArrangeSandbox();
        var mutexName = "WallLift.Tests.CreationOnly." + Guid.NewGuid().ToString("N");
        using var squatter = new Mutex(false, mutexName, out var created);
        Assert.True(created, "precondition: the squatter created the name");

        var claimed = SingleInstanceService.ClaimInstanceMutex(mutexName, out var isPrimary);

        Assert.True(isPrimary, "an existing but unowned mutex must be reclaimable");
        // Ownership is thread-bound: release on the same thread that claimed.
        claimed.ReleaseMutex();
        claimed.Dispose();
    }

    [Fact]
    public async Task PipeNameConflictIsLoggedExplicitly()
    {
        // A foreign listener owns the only server instance of the name —
        // activation forwarding is dead while it lives, and the log must
        // point at the name conflict instead of a generic listener error.
        ArrangeSandbox();
        var originalPipe = SingleInstanceService.PipeNameOverride;
        SingleInstanceService.PipeNameOverride =
            "WallLift.Tests.SquatPipe." + Guid.NewGuid().ToString("N");
        try
        {
            using var squatter = new NamedPipeServerStream(
                SingleInstanceService.PipeName, PipeDirection.In, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var server = SingleInstanceService.RunServerAsync(_ => { }, cts.Token);

            var log = DailyLogPath;
            var reported = false;
            for (var i = 0; i < 50 && !reported; i++)
            {
                await Task.Delay(100);
                reported = File.Exists(log) &&
                    File.ReadAllText(log).Contains("SEC-18", StringComparison.Ordinal);
            }

            cts.Cancel();
            try { await server; } catch (OperationCanceledException) { /* expected */ }

            Assert.True(reported, "a taken pipe name must be reported with the SEC-18 message");
            Assert.Contains(SingleInstanceService.PipeName, File.ReadAllText(log));
        }
        finally
        {
            SingleInstanceService.PipeNameOverride = originalPipe;
        }
    }

    [Fact]
    public void TheSingleInstanceObjectsUseExplicitDescriptors()
    {
        // The DACL half of SEC-18 must not silently disappear — the log
        // messages are pinned by the tests above, the descriptors here.
        var code = File.ReadAllText(Path.Combine(ProjectRoot, "Services", "SingleInstanceService.cs"));

        Assert.Contains("MutexAcl.Create", code);
        Assert.Contains("NamedPipeServerStreamAcl.Create", code);
        Assert.Contains("WellKnownSidType.LocalSystemSid", code);
    }

    [Fact]
    public void AppStartupClaimsTheMutexThroughTheTestedHelper()
    {
        // Wiring: App.OnStartup must go through the helper these tests
        // cover instead of constructing the mutex inline again.
        var code = File.ReadAllText(Path.Combine(ProjectRoot, "App.xaml.cs"));

        Assert.Contains("SingleInstanceService.ClaimInstanceMutex(", code);
        Assert.Contains("_ownsSingleInstanceMutex", code);
    }

    [Fact]
    public void AFreshNameYieldsAPrimaryMutex()
    {
        // Case 1 of ClaimInstanceMutex: nobody had the name — the ordinary
        // startup path. It had no coverage at all, which is what dragged the
        // class from 100% to 81% after the SEC-18 rewrite.
        var name = "WallLift.Tests.Fresh." + Guid.NewGuid().ToString("N");
        var mutex = SingleInstanceService.ClaimInstanceMutex(name, out var isPrimary);
        try
        {
            Assert.True(isPrimary, "a brand-new mutex must make this instance primary");
            // initiallyOwned: true — the creator owns it immediately.
            Assert.True(mutex.WaitOne(TimeSpan.Zero), "the creator must own the mutex");
        }
        finally
        {
            mutex.Dispose();
        }
    }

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
}
