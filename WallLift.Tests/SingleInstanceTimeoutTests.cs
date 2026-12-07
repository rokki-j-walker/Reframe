using System;
using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// REL-15: a client that connects but never sends a line must not block the
/// single-instance listener — the connection times out and the next
/// activation is still served.
/// </summary>
[Collection(SingleInstanceCollection.Name)]
public class SingleInstanceTimeoutTests
{
    [Fact]
    public async Task StalledClientDoesNotBlockTheNextActivation()
    {
        // TST-09: never touch the production pipe (a running WallLift or a
        // second test run would steal the connection) and keep the mutated
        // ReadTimeout inside this non-parallel collection.
        var originalTimeout = SingleInstanceService.ReadTimeout;
        var originalPipe = SingleInstanceService.PipeNameOverride;
        SingleInstanceService.PipeNameOverride =
            "WallLift.Tests.Stalled." + Guid.NewGuid().ToString("N");
        SingleInstanceService.ReadTimeout = TimeSpan.FromMilliseconds(500);
        try
        {
            var activations = new ConcurrentQueue<string[]>();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var server = SingleInstanceService.RunServerAsync(args => activations.Enqueue(args), cts.Token);

            // Client A: connects and stays silent.
            using (var stalled = new NamedPipeClientStream(
                       ".", SingleInstanceService.PipeName, PipeDirection.Out, PipeOptions.Asynchronous))
            {
                await stalled.ConnectAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
                await Task.Delay(1200); // well past the 500 ms read timeout
            }

            // Client B: connects and sends its arguments as the app does.
            using (var good = new NamedPipeClientStream(
                       ".", SingleInstanceService.PipeName, PipeDirection.Out, PipeOptions.Asynchronous))
            {
                await good.ConnectAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
                await using var writer = new System.IO.StreamWriter(good) { AutoFlush = true };
                await writer.WriteLineAsync("second");
            }

            for (var i = 0; i < 50 && activations.IsEmpty; i++)
                await Task.Delay(100);

            Assert.False(activations.IsEmpty, "the stalled client blocked later activations");
            var args = activations.First();
            Assert.Equal(new[] { "second" }, args);

            cts.Cancel();
            try { await server; } catch (OperationCanceledException) { /* expected */ }
        }
        finally
        {
            SingleInstanceService.ReadTimeout = originalTimeout;
            SingleInstanceService.PipeNameOverride = originalPipe;
        }
    }
}
