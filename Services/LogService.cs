using System;
using System.IO;

namespace WallLift.Services;

public static class LogService
{
    private static readonly object Sync = new();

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
            lock (Sync) File.AppendAllText(path, text);
        }
        catch
        {
            // Logging must never crash the application.
        }
    }
}
