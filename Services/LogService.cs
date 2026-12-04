using System;
using System.IO;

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
            Directory.CreateDirectory(LogDir);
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
            Directory.CreateDirectory(LogDir);
            var path = Path.Combine(LogDir, $"walllift-{DateTime.Now:yyyyMMdd}.log");
            var text = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{level}] {message}";
            if (exception is not null) text += Environment.NewLine + exception;
            text += Environment.NewLine;
            // REL-31 (PII): strip the account profile path before it hits the
            // disk — every message may contain full local paths.
            text = Sanitize(text);

            lock (Sync)
            {
                RotateIfTooLarge(path);
                File.AppendAllText(path, text);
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

    private static void RotateIfTooLarge(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length < MaxLogBytes) return;

            var rotated = Path.Combine(LogDir, $"walllift-{DateTime.Now:yyyyMMdd-HHmmssfff}.log");
            File.Move(path, rotated, true);
        }
        catch (Exception ex)
        {
            // Rotation is best-effort; keep writing to the current file.
            try { File.AppendAllText(path, $"[rotate-failed] {ex.Message}{Environment.NewLine}"); } catch { }
        }
    }

    private static void SignalWriteFailure(Exception ex)
    {
        try
        {
            if (System.Threading.Interlocked.Increment(ref _writeFailures) != 1)
                return;

            // Best effort outside LogDir (which may be the broken target).
            var fallback = Path.Combine(Path.GetTempPath(), "walllift-log-fallback.txt");
            File.AppendAllText(fallback,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] log write failed: {ex.Message}{Environment.NewLine}");
        }
        catch
        {
            // Nowhere left to report — logging must never crash the app.
        }
    }
}
