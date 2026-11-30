using System;
using System.IO.Pipes;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace WallLift.Services;

public static class SingleInstanceService
{
    public const string MutexName = "WallLift.SingleInstance.7D2F1B7C";
    private const string PipeName = "WallLift.Activate.7D2F1B7C";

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
            LogService.Error("Failed to notify the running WallLift instance", ex);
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
                using var reader = new System.IO.StreamReader(server);
                var text = await reader.ReadLineAsync();
                var args = string.IsNullOrWhiteSpace(text)
                    ? Array.Empty<string>()
                    : text.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToArray();
                onActivate(args);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                LogService.Error("Single-instance listener failed", ex);
                try { await Task.Delay(500, token); } catch { return; }
            }
        }
    }
}
