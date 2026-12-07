using System;
using System.IO.Pipes;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace WallLift.Services;

public static class SingleInstanceService
{
    public const string MutexName = "WallLift.SingleInstance.7D2F1B7C";
    internal const string DefaultPipeName = "WallLift.Activate.7D2F1B7C";

    /// <summary>
    /// TST-09: tests must never listen on — or connect to — the production
    /// pipe name: a running WallLift would steal the connection and two
    /// parallel test runs would collide with it. Empty means "production".
    /// </summary>
    internal static string PipeNameOverride { get; set; } = "";

    internal static string PipeName =>
        PipeNameOverride.Length > 0 ? PipeNameOverride : DefaultPipeName;

    /// <summary>
    /// REL-15: a client that connects and then says nothing must not block the
    /// listener forever — the connection is dropped after this delay so the
    /// next activation can be served.
    /// </summary>
    internal static TimeSpan ReadTimeout = TimeSpan.FromSeconds(5);

    public static async Task<bool> NotifyExistingAsync(string[] args, CancellationToken token)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.Asynchronous);
            await client.ConnectAsync(2500, token);
            await using var writer = new System.IO.StreamWriter(client) { AutoFlush = true };
            await writer.WriteLineAsync(string.Join('\n', args ?? Array.Empty<string>()));
            return true;
        }
        catch (Exception ex)
        {
            // REL-28: no listener yet (or it is busy) is an expected race
            // during a double launch — a warning, not an application error.
            LogService.Warning("Could not notify a running WallLift instance: " + ex.Message);
            return false;
        }
    }

    public static async Task RunServerAsync(Action<string[]> onActivate, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync(token);

                // REL-15: bound the read so a stalled client cannot pin this
                // listener; the pipe is closed on timeout by the using below.
                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                readCts.CancelAfter(ReadTimeout);

                using var reader = new System.IO.StreamReader(server);
                // REL-20: read the *whole* message until EOF — the client
                // joins its arguments with '\n', so a single ReadLineAsync
                // used to deliver only args[0] (drag&drop of several files
                // silently dropped all but the first).
                var text = await reader.ReadToEndAsync(readCts.Token);
                var args = string.IsNullOrWhiteSpace(text)
                    ? Array.Empty<string>()
                    : text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                        .Select(line => line.TrimEnd('\r'))
                        .Where(line => line.Length > 0)
                        .ToArray();
                onActivate(args);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (OperationCanceledException)
            {
                // REL-15: read timeout — drop this connection and listen again.
                LogService.Warning("Single-instance pipe read timed out; dropping the client connection.");
                try { await Task.Delay(100, token); } catch { return; }
            }
            catch (Exception ex)
            {
                LogService.Error("Single-instance listener failed", ex);
                try { await Task.Delay(500, token); } catch { return; }
            }
        }
    }
}
