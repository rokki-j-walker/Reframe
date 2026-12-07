using System;
using System.IO;
using System.Text;

namespace WallLift.Services;

public static class LogService
{
    private static readonly object Sync = new();

    /// <summary>
    /// REL-31: a single day file used to grow without bound on a large
    /// batch — rotate it once it passes this size (the rotated copy still
    /// matches the <c>walllift-*.log</c> cleanup pattern in <see cref="Init"/>).
    /// </summary>
    internal const long MaxLogBytes = 10 * 1024 * 1024;

    /// <summary>Consecutive write failures, used by <see cref="SignalWriteFailure"/>.</summary>
    private static int _writeFailures;

    /// <summary>
    /// PERF-14: last resolved log directory that is known to exist, so a warm
    /// log line does not call the disk creator on every write.
    /// </summary>
    private static string? _verifiedLogDir;

    /// <summary>
    /// PERF-14 test counter: calls to the disk creator
    /// (<c>Directory.CreateDirectory</c>) made by the log writer.
    /// </summary>
    internal static long LogDirCreateOps => Interlocked.Read(ref _logDirCreateOps);

    private static long _logDirCreateOps;

    public static string LogDir
    {
        get
        {
            try { return Path.Combine(SettingsStorage.SettingsDir, "logs"); }
            catch { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WallLift", "logs"); }
        }
    }

    public static void Init()
    {
        try
        {
            // PERF-14: resolved once per path, not once per call.
            EnsureLogDir(LogDir);
            // Keep the last 14 log files.
            var files = Directory.GetFiles(LogDir, "walllift-*.log");
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < files.Length - 14; i++)
            {
                try { File.Delete(files[i]); } catch { }
            }
        }
        catch { }
    }

    public static void Info(string message) => Write("INFO", message, null);
    public static void Warning(string message) => Write("WARN", message, null);
    public static void Error(string message, Exception? exception = null) => Write("ERROR", message, exception);

    private static void Write(string level, string message, Exception? exception)
    {
        try
        {
            // PERF-14: resolve the directory once per line — SettingsDir is
            // cached by APPDATA value, and the folder itself is only
            // (re)created when the resolved path is new or the folder went
            // missing meanwhile.
            var dir = LogDir;
            EnsureLogDir(dir);
            var path = Path.Combine(dir, $"walllift-{DateTime.Now:yyyyMMdd}.log");
            var text = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{level}] {message}";
            if (exception is not null) text += Environment.NewLine + exception;
            text += Environment.NewLine;
            // REL-31 (PII): strip the account profile path before it hits the
            // disk — every message may contain full local paths.
            text = Sanitize(text);

            lock (Sync)
            {
                RotateIfTooLarge(path);
                AppendLine(path, text);
                _writeFailures = 0;
            }
        }
        catch (Exception ex)
        {
            // REL-31: a silently swallowed write failure loses every later
            // line — signal it outside the log folder instead.
            SignalWriteFailure(ex);
        }
    }

    /// <summary>
    /// Replaces the user profile prefix with <c>%USERPROFILE%</c> so log
    /// lines do not leak the account name (REL-31). Never throws: a logging
    /// helper must not recurse into itself.
    /// </summary>
    private static string Sanitize(string text)
    {
        try
        {
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(profile))
                text = text.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            // Deliberately not logged: Sanitize runs inside the log writer
            // and a failure here must not cause recursion.
        }
        return text;
    }

    /// <summary>
    /// REL-34: appends one line through a <see cref="FileStream"/> that shares
    /// read <b>and</b> write with other processes. <c>File.AppendAllText</c>
    /// opens with <c>FileShare.Read</c>, so a second instance (installer,
    /// parallel run) already holding the file got a sharing violation and the
    /// line silently went to the fallback file instead of the main log. A
    /// single write call keeps the line intact under concurrent appends.
    /// </summary>
    private static void AppendLine(string path, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        stream.Write(bytes, 0, bytes.Length);
    }

    /// <summary>
    /// PERF-14: creates <paramref name="dir"/> only when the resolved path is
    /// new or the folder was deleted meanwhile — one warm log line must not
    /// call the disk creator on every write.
    /// </summary>
    private static void EnsureLogDir(string dir)
    {
        if (string.Equals(_verifiedLogDir, dir, StringComparison.OrdinalIgnoreCase) && Directory.Exists(dir))
            return;

        Interlocked.Increment(ref _logDirCreateOps);
        Directory.CreateDirectory(dir);
        _verifiedLogDir = dir;
    }

    private static void RotateIfTooLarge(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length < MaxLogBytes) return;

            // PERF-14: derive the directory from the path being written
            // instead of LogDir — LogDir resolves SettingsStorage, which must
            // never be reached while the LogService lock is held (lock order:
            // SettingsStorage.Sync is always taken first).
            var dir = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(dir)) return;

            var rotated = Path.Combine(dir, $"walllift-{DateTime.Now:yyyyMMdd-HHmmssfff}.log");
            File.Move(path, rotated, true);
        }
        catch (Exception ex)
        {
            // Rotation is best-effort; keep writing to the current file.
            RecordRotationFailure(path, ex);
        }
    }

    /// <summary>
    /// REL-33: rotation failures are best-effort, but their message may embed
    /// the full profile path (e.g. a DirectoryNotFoundException raised after
    /// the folder vanished between the size check and the move), so it goes
    /// through <see cref="SafeMessage"/> before it reaches the log.
    /// </summary>
    /// <remarks>Caller must hold <see cref="Sync"/>.</remarks>
    internal static void RecordRotationFailure(string path, Exception ex)
    {
        try
        {
            AppendLine(path, $"[rotate-failed] {SafeMessage(ex)}{Environment.NewLine}");
        }
        catch
        {
            // Deliberately not logged: this runs inside the log writer's own
            // failure path — logging here would recurse (REL-33).
        }
    }

    private static void SignalWriteFailure(Exception ex)
    {
        try
        {
            if (Interlocked.Increment(ref _writeFailures) != 1)
                return;

            // Best effort outside LogDir (which may be the broken target).
            var fallback = Path.Combine(Path.GetTempPath(), "walllift-log-fallback.txt");
            // REL-33: ex.Message may carry the full profile path — sanitize
            // it exactly like a normal log line before it hits the disk.
            AppendLine(fallback,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] log write failed: {SafeMessage(ex)}{Environment.NewLine}");
        }
        catch
        {
            // Nowhere left to report — logging must never crash the app.
        }
    }

    /// <summary>
    /// REL-33: every raw <c>Exception.Message</c> written from a log-failure
    /// path must be sanitized first — it can embed the account profile path
    /// (<c>C:\Users\...</c>) just like a regular log message.
    /// </summary>
    private static string SafeMessage(Exception ex)
    {
        try
        {
            return Sanitize(ex.Message);
        }
        catch
        {
            // Deliberately not logged: SafeMessage runs on the failure path
            // of the log writer itself — a failure here must not recurse
            // (REL-33).
            return "[exception message unavailable]";
        }
    }
}
