using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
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

    /// <summary>
    /// SEC-18: explicit DACL for the single-instance objects — the current
    /// user and SYSTEM only, i.e. exactly the principals the OS default
    /// descriptor grants, but stated instead of inherited, so no other
    /// account can open, probe or squat the names even if the session
    /// namespace is ever bypassed. An ACL cannot stop the *same* user from
    /// squatting inside the own session; that case is handled by the
    /// conflict log in <see cref="ClaimInstanceMutex"/> and by the bounded
    /// waits around the activation pipe.
    /// </summary>
    private static MutexSecurity CurrentUserOnlyMutexSecurity()
    {
        var security = new MutexSecurity();
        var user = WindowsIdentity.GetCurrent().User;
        if (user is not null)
            security.AddAccessRule(new MutexAccessRule(
                user, MutexRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new MutexAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            MutexRights.FullControl, AccessControlType.Allow));
        return security;
    }

    /// <summary>SEC-18: the pipe counterpart of <see cref="CurrentUserOnlyMutexSecurity"/>.</summary>
    private static PipeSecurity CurrentUserOnlyPipeSecurity()
    {
        var security = new PipeSecurity();
        var user = WindowsIdentity.GetCurrent().User;
        if (user is not null)
            security.AddAccessRule(new PipeAccessRule(
                user, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        return security;
    }

    /// <summary>
    /// SEC-18: claims the single-instance mutex for this process and reports
    /// whether this process may become the primary instance. Three outcomes
    /// instead of the old binary <c>createdNew</c>:
    /// <list type="number">
    /// <item>created (nobody had the name) → primary;</item>
    /// <item>exists but nobody owns it — a squatter that only *created* the
    /// object, or a crashed predecessor → acquire immediately and continue
    /// as primary instead of telling the user "already running" forever;</item>
    /// <item>owned by another process → log a message that names the mutex
    /// and the squatting possibility (the AC of SEC-18), then return
    /// non-primary so the caller forwards its arguments and exits.</item>
    /// </list>
    /// </summary>
    public static Mutex ClaimInstanceMutex(string mutexName, out bool isPrimary)
    {
        Mutex mutex;
        var createdNew = false;
        try
        {
            mutex = MutexAcl.Create(true, mutexName, out createdNew, CurrentUserOnlyMutexSecurity());
        }
        catch (Exception ex)
        {
            // SEC-18: never fail startup because the DACL could not be
            // built — the default descriptor is still a working mutex.
            LogService.Warning(
                "Could not apply the single-instance mutex DACL; using the default descriptor: " + ex.Message);
            mutex = new Mutex(true, mutexName, out createdNew);
        }

        if (createdNew)
        {
            isPrimary = true;
            return mutex;
        }

        try
        {
            if (mutex.WaitOne(TimeSpan.Zero))
            {
                // SEC-18: the object existed but nobody owns it (see case 2
                // above) — take the ownership and run as the primary.
                isPrimary = true;
                return mutex;
            }
        }
        catch (AbandonedMutexException)
        {
            // The owner died without releasing — we own it now.
            isPrimary = true;
            return mutex;
        }

        LogService.Warning(
            $"Another process already holds the single-instance mutex '{mutexName}': WallLift is " +
            "either running elsewhere or a local process is squatting the name (SEC-18). This " +
            "launch forwards its arguments through the activation pipe (if reachable) and exits.");
        isPrimary = false;
        return mutex;
    }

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

    /// <summary>
    /// SEC-18: creates the listener with an explicit DACL (see
    /// <see cref="CurrentUserOnlyPipeSecurity"/>). Falls back to the
    /// default descriptor if the ACL cannot be built — a pipe that listens
    /// is always better than one that never starts.
    /// </summary>
    private static NamedPipeServerStream CreatePipeServer()
    {
        try
        {
            return NamedPipeServerStreamAcl.Create(
                PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, 0, 0, CurrentUserOnlyPipeSecurity());
        }
        catch (Exception ex)
        {
            LogService.Warning(
                "Could not apply the single-instance pipe DACL; using the default descriptor: " + ex.Message);
            return new NamedPipeServerStream(
                PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        }
    }

    public static async Task RunServerAsync(Action<string[]> onActivate, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            NamedPipeServerStream server;
            try
            {
                server = CreatePipeServer();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // SEC-18: the pipe name is taken by another process (all
                // instances busy, or a squatter holds the name) — say so
                // explicitly instead of a generic "listener failed", so a
                // name conflict is diagnosable from the log alone.
                LogService.Warning(
                    $"The single-instance pipe '{PipeName}' could not be created — another " +
                    $"process holds the name (SEC-18): {ex.Message.TrimEnd('.')}");
                try { await Task.Delay(500, token); } catch (OperationCanceledException) { return; }
                continue;
            }
            catch (Exception ex)
            {
                LogService.Error("Single-instance listener failed", ex);
                try { await Task.Delay(500, token); } catch (OperationCanceledException) { return; }
                continue;
            }

            await using (server)
            {
                try
                {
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
}
