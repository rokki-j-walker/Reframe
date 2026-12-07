using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// TST-10: activation and argument buffering had no end-to-end coverage —
/// REL-20 (multi-argument delivery), REL-28/FUN-28 (pending until Loaded)
/// and REL-30 (Shutdown(1) before the window exists) could all regress while
/// every test stayed green.
/// </summary>
[Collection(SingleInstanceCollection.Name)]
public class SingleInstanceActivationTests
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
    public async Task EveryArgumentIsDeliveredEndToEnd()
    {
        // REL-20: the client joins the arguments with '\n' and the listener
        // must read the whole message, not just the first line.
        var originalPipe = SingleInstanceService.PipeNameOverride;
        SingleInstanceService.PipeNameOverride =
            "WallLift.Tests.Activate." + Guid.NewGuid().ToString("N");
        try
        {
            var activations = new ConcurrentQueue<string[]>();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var server = SingleInstanceService.RunServerAsync(
                args => activations.Enqueue(args), cts.Token);

            var expected = new[]
            {
                @"C:\one\photo.jpg",
                @"C:\two\other.png",
                @"C:\three\third.webp",
            };

            var notified = await SingleInstanceService.NotifyExistingAsync(
                expected, CancellationToken.None);
            Assert.True(notified, "the client could not reach the listener");

            for (var i = 0; i < 50 && activations.IsEmpty; i++)
                await Task.Delay(100);

            Assert.False(activations.IsEmpty, "no activation was delivered");
            Assert.Equal(expected, activations.First());

            cts.Cancel();
            try { await server; } catch (OperationCanceledException) { /* expected */ }
        }
        finally
        {
            SingleInstanceService.PipeNameOverride = originalPipe;
        }
    }

    [Fact]
    public void ShutdownHappensWhileThereIsStillNoMainWindow()
    {
        // REL-30: before the main window exists the app runs with
        // OnExplicitShutdown — swallowing an exception there would leave an
        // invisible process with no window and no way out.
        var code = File.ReadAllText(Path.Combine(ProjectRoot, "App.xaml.cs"));

        var guard = code.IndexOf("if (!_mainWindowReady)", StringComparison.Ordinal);
        Assert.True(guard >= 0, "the no-main-window guard is missing");

        var shutdown = code.IndexOf("Shutdown(1);", guard, StringComparison.Ordinal);
        Assert.True(shutdown > guard,
            "REL-30: an exception before the window exists must terminate the process");
    }

    [Fact]
    public void BufferedActivationIsAppliedAfterTheSavedState()
    {
        // FUN-28/REL-28: MainWindow_Loaded restores the saved folder and mode,
        // so an activation that arrived earlier has to be applied *after* that
        // restore, otherwise the arguments are overwritten by the settings.
        var code = File.ReadAllText(Path.Combine(ProjectRoot, "MainWindow.xaml.cs"));

        var restore = code.IndexOf("FolderBox.Text = _settings.LastFolder;", StringComparison.Ordinal);
        Assert.True(restore >= 0, "the saved-folder restore is missing");

        var pending = code.IndexOf("_pendingExternalArguments is { } pending", StringComparison.Ordinal);
        Assert.True(pending > restore,
            "FUN-28: buffered activation arguments must be applied after the saved state");
    }

    [Fact]
    public void SecondInstanceForwardsItsArgumentsThroughThePipe()
    {
        // The cold-start path and the pipe path must share one entry point
        // (FUN-29); this guards the pipe side of that contract.
        var code = File.ReadAllText(Path.Combine(ProjectRoot, "App.xaml.cs"));

        Assert.Contains("SingleInstanceService.NotifyExistingAsync(e.Args", code);
        Assert.Contains("main.ApplyExternalArguments(args)", code);
    }
}
