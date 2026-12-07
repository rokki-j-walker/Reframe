using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using WallLift.Models;

namespace WallLift.Services;

/// <summary>
/// Reads and writes settings.json. The file is shared with the old Python
/// version, therefore the JSON keys stay snake_case and unknown keys are
/// preserved on every save.
/// </summary>
public static class SettingsStorage
{
    private const int CurrentSchemaVersion = 3;
    private static readonly object Sync = new();

    /// <summary>
    /// Python-era keys that are no longer read by the app. They are archived
    /// once (schema 2 → 3) and then dropped, never rewritten (REG-03).
    /// </summary>
    private static readonly string[] LegacyKeys =
        { "theme_mode", "theme_id", "color_theme", "size_preset" };

    /// <summary>
    /// PERF-14: the resolved settings directory for one <c>APPDATA</c> value.
    /// The getter used to run 2× <c>Directory.Exists</c> plus a possible
    /// legacy <c>Directory.Move</c>/<c>File.Copy</c> and a
    /// <c>Directory.CreateDirectory</c> on every access (~6 accesses per
    /// save, 2 per log line), and the legacy migration ran outside
    /// <c>Sync</c>, so it could race a concurrent read (REG-09). The disk
    /// work now happens once per distinct APPDATA value, under <c>Sync</c>.
    ///
    /// The key IS the APPDATA value: TestProfileSandbox and the per-test
    /// redirectors (CloseSaveRegressionTests, ClipRepairTests,
    /// PinnedInstallRepairTests, VerifyAsyncAndCustomPathTests,
    /// SettingsReadFailureTests) swap APPDATA at runtime, so the cache
    /// invalidates itself the moment the value changes — a permanent cache
    /// would break the sandbox isolation (TST-08).
    /// </summary>
    private sealed record ResolvedSettingsDir(string AppDataKey, string Dir);

    private static volatile ResolvedSettingsDir? _resolvedDir;

    /// <summary>
    /// PERF-14 test counter: filesystem operations performed while resolving
    /// <see cref="SettingsDir"/> (zero on a cache hit).
    /// </summary>
    internal static long SettingsDirDiskOps => Interlocked.Read(ref _settingsDirDiskOps);

    private static long _settingsDirDiskOps;

    public static string SettingsDir
    {
        get
        {
            var appdata = Environment.GetEnvironmentVariable("APPDATA") ?? string.Empty;

            // Fast path: same APPDATA → the directory is already resolved and
            // created; no lock and no disk access (PERF-14).
            var cached = _resolvedDir;
            if (cached is not null && cached.AppDataKey == appdata)
                return cached.Dir;

            lock (Sync)
            {
                cached = _resolvedDir;
                if (cached is not null && cached.AppDataKey == appdata)
                    return cached.Dir;

                var dir = ResolveSettingsDir(appdata);
                _resolvedDir = new ResolvedSettingsDir(appdata, dir);
                return dir;
            }
        }
    }

    /// <summary>
    /// PERF-14: the actual disk work of <see cref="SettingsDir"/> — the
    /// legacy <c>ImageSizer</c> migration (once per resolved APPDATA value)
    /// and directory creation.
    /// </summary>
    /// <remarks>Caller must hold <see cref="Sync"/>.</remarks>
    private static string ResolveSettingsDir(string appdata)
    {
        var dir = string.IsNullOrEmpty(appdata)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".WallLift")
            : Path.Combine(appdata, "WallLift");
        var oldDir = string.IsNullOrEmpty(appdata)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ImageSizer")
            : Path.Combine(appdata, "ImageSizer");

        // PERF-14: migrate from the old application name exactly once per
        // resolved APPDATA value (previously: on every access and outside
        // Sync, racing concurrent reads).
        if (CountedDirectoryExists(oldDir) && !CountedDirectoryExists(dir))
        {
            try
            {
                Interlocked.Increment(ref _settingsDirDiskOps);
                Directory.Move(oldDir, dir);
            }
            catch
            {
                // Best effort: a failed legacy migration must not break
                // resolution — and logging here would recurse into
                // SettingsDir through LogService (no log on purpose).
            }
        }
        else if (CountedDirectoryExists(oldDir) && CountedDirectoryExists(dir))
        {
            var oldFile = Path.Combine(oldDir, "settings.json");
            var newFile = Path.Combine(dir, "settings.json");
            if (CountedFileExists(oldFile) && !CountedFileExists(newFile))
            {
                try
                {
                    Interlocked.Increment(ref _settingsDirDiskOps);
                    File.Copy(oldFile, newFile);
                }
                catch
                {
                    // Best effort, same rule as the move above.
                }
            }
        }

        Interlocked.Increment(ref _settingsDirDiskOps);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static bool CountedDirectoryExists(string path)
    {
        Interlocked.Increment(ref _settingsDirDiskOps);
        return Directory.Exists(path);
    }

    private static bool CountedFileExists(string path)
    {
        Interlocked.Increment(ref _settingsDirDiskOps);
        return File.Exists(path);
    }

    public static string SettingsFile => Path.Combine(SettingsDir, "settings.json");
    public static string BackupFile => SettingsFile + ".bak";
    public static string LegacyArchiveFile => SettingsFile + ".legacy.json";

    /// <summary>
    /// Schema 2 → 3: archive the Python-era keys into
    /// <c>settings.json.legacy.json</c> and drop them from the live file.
    /// Returns the keys that were archived (empty when nothing to do).
    /// </summary>
    /// <remarks>Caller must hold <see cref="Sync"/>.</remarks>
    internal static List<string> MigrateLegacyKeys(JsonObject root, string? archiveFile = null)
    {
        archiveFile ??= LegacyArchiveFile;
        var version = GetInt(root, "schema_version", 1);
        var present = LegacyKeys.Where(root.ContainsKey).ToList();
        if (version >= CurrentSchemaVersion && present.Count == 0)
            return new List<string>();

        if (present.Count > 0)
        {
            try
            {
                var archive = new JsonObject
                {
                    ["archived_at"] = DateTime.Now.ToString("o", CultureInfo.InvariantCulture),
                    ["from_schema"] = version,
                };
                foreach (var key in present)
                {
                    archive[key] = root[key]?.DeepClone();
                    root.Remove(key);
                }

                var existing = new JsonObject();
                if (File.Exists(archiveFile))
                {
                    var parsed = JsonNode.Parse(File.ReadAllText(archiveFile)) as JsonObject;
                    if (parsed is not null) existing = parsed;
                }

                existing[DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)] = archive;
                File.WriteAllText(archiveFile,
                    existing.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                LogService.Info("Archived legacy settings keys: " + string.Join(", ", present));
            }
            catch (Exception ex)
            {
                // Never block a save on the archive; the keys are still dropped
                // so they cannot be resurrected by the merge.
                LogService.Error("Failed to archive legacy settings keys", ex);
            }
        }

        RaiseSchemaVersion(root);
        return present;
    }

    /// <summary>
    /// REG-08: the schema version only ever moves forward — a downgrade of
    /// the application must not mark a newer file as an older schema.
    /// </summary>
    /// <remarks>Caller must hold <see cref="Sync"/>.</remarks>
    private static void RaiseSchemaVersion(JsonObject root)
    {
        if (GetInt(root, "schema_version", 1) < CurrentSchemaVersion)
            root["schema_version"] = CurrentSchemaVersion;
    }

    /// <summary>True when the JSON still carries Python-era keys (REG-03).</summary>
    internal static bool HasLegacyKeys(JsonObject root)
        => LegacyKeys.Any(root.ContainsKey);

    public static AppSettings LoadSettings()
    {
        var root = LoadObject();
        var s = new AppSettings
        {
            SchemaVersion = GetInt(root, "schema_version", 1),
            LastFolder = GetString(root, "last_folder", ""),
            MinWidth = GetInt(root, "min_width", 2560),
            MinHeight = GetInt(root, "min_height", 1080),
            JpegQuality = GetInt(root, "jpeg_quality", 100),
            OutputFormat = GetString(root, "output_format", "jpg"),
            OutputFolderName = GetString(root, "output_folder_name", "WallLift_result"),
            OutputBaseDir = GetStringOrNull(root, "output_base_dir"),
            UseAi = GetString(root, "process_mode", "threads") == "ai",
            UseThreads = GetString(root, "process_mode", "threads") != "normal",
            MaxWorkers = GetInt(root, "max_workers", 4),
            KeepOriginalIfNoResize = GetBool(root, "keep_original_if_no_resize", true),
            OverwriteFiles = GetBool(root, "overwrite_files", false),
            AdvancedMonitoring = GetBool(root, "advanced_monitoring", true),
            SaveSettings = GetBool(root, "save_settings", true),
            Language = GetString(root, "language", "en"),
            AiModel = GetString(root, "ai_model", "realesrgan-x4plus"),
            AutoStyleAnalysis = GetBool(root, "auto_style_analysis", false),
            AiScale = GetInt(root, "ai_scale", 4),
            AiGpuId = GetInt(root, "ai_gpu_id", 0),
            AiTileSize = GetInt(root, "ai_tile_size", 128),
            AiThreadConfig = GetString(root, "ai_thread_config", "1:1:1"),
            AiCooldownSeconds = GetDouble(root, "ai_cooldown_seconds", 0.5),
            AiExePath = GetString(root, "ai_exe_path", ""),
            AppearanceMode = GetString(root, "appearance_mode", "System"),
            SourceMode = GetString(root, "source_mode", "folder"),
            SizePresetId = GetString(root, "size_preset_id", "wfhd"),
            WindowMaximized = GetBool(root, "window_maximized", false),
            WindowLeft = GetDouble(root, "window_left", double.NaN),
            WindowTop = GetDouble(root, "window_top", double.NaN),
            WindowWidth = GetDouble(root, "window_width", 920),
            WindowHeight = GetDouble(root, "window_height", 580),
        };

        // Validated defaults for values that can come from older/hand-edited files.
        if (s.MinWidth <= 0) s.MinWidth = 2560;
        if (s.MinHeight <= 0) s.MinHeight = 1080;
        // FUN-23: an absurd hand-edited target (min_width: 50000) would scale
        // every small image far beyond the pixel budget.
        if ((long)s.MinWidth * s.MinHeight > ImageProcessor.MaxPixels)
        {
            LogService.Warning(
                $"min_width×min_height ({s.MinWidth}×{s.MinHeight}) exceeds the pixel budget; resetting to 2560×1080");
            s.MinWidth = 2560;
            s.MinHeight = 1080;
        }
        if (s.JpegQuality < 1 || s.JpegQuality > 100) s.JpegQuality = 100;
        if (s.MaxWorkers < 1) s.MaxWorkers = 1;
        if (s.MaxWorkers > 64) s.MaxWorkers = 64;
        if (s.AiScale is < 2 or > 4) s.AiScale = 4;
        if (s.AiGpuId < 0) s.AiGpuId = 0;
        if (s.AiTileSize < 0) s.AiTileSize = 128;
        if (s.AiCooldownSeconds < 0) s.AiCooldownSeconds = 0;
        if (s.WindowWidth is < 640 or > 10000) s.WindowWidth = 920;
        if (s.WindowHeight is < 480 or > 10000) s.WindowHeight = 580;
        s.OutputFormat = NormalizeFormat(s.OutputFormat);
        if (string.IsNullOrWhiteSpace(s.OutputFolderName)) s.OutputFolderName = "WallLift_result";
        if (s.AppearanceMode is not ("System" or "Light" or "Dark")) s.AppearanceMode = "System";
        if (s.SourceMode is not ("folder" or "files")) s.SourceMode = "folder";

        return s;
    }

    /// <summary>
    /// REG-10: bound on how long a save waits for the cross-process write
    /// lock. The wait must stay short: a process squatting the mutex name
    /// (SEC-18) may hold it indefinitely, and saving must degrade to
    /// "no cross-process lock" instead of freezing the UI for good.
    /// </summary>
    private static readonly TimeSpan WriteLockTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// REG-10: name of the cross-process write mutex for the current
    /// settings file. The path contains <c>\</c>, which is illegal in a
    /// kernel object name, so it is hashed (SHA-256, lowercased — object
    /// names are case-insensitive and two processes must derive the same
    /// name from the same APPDATA). No <c>Global\</c>/<c>Local\</c> prefix:
    /// the name lives in the session namespace, and the path is per-user
    /// anyway, so no other user can ever collide with it.
    /// </summary>
    internal static string WriteLockName
    {
        get
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            var hash = Convert.ToHexString(sha.ComputeHash(
                System.Text.Encoding.UTF8.GetBytes(SettingsFile.ToLowerInvariant())));
            return "WallLift.SettingsWrite." + hash;
        }
    }

    /// <summary>
    /// REG-10: <c>lock (Sync)</c> only serialises threads inside this
    /// process. A second WallLift process performed the same
    /// read-merge-write on the same <c>settings.json</c> with no
    /// coordination at all: the later writer merged onto a stale base and
    /// discarded the earlier writer's keys (lost update), and the two
    /// <c>File.Replace</c> calls raced. This named mutex serialises the
    /// whole operation across processes.
    /// </summary>
    /// <remarks>
    /// Caller must hold <see cref="Sync"/> (lock order: Sync first, then
    /// this mutex — never the other way round). The wait is bounded by
    /// <see cref="WriteLockTimeout"/>: on timeout the write proceeds
    /// without the cross-process lock and a warning is logged, because a
    /// squatter must not be able to freeze saving forever; the unique temp
    /// file in <see cref="WriteAtomic"/> still keeps the file valid.
    /// </remarks>
    private static WriteLockScope EnterCrossProcessWriteLock()
    {
        Mutex? mutex = null;
        var acquired = false;
        try
        {
            mutex = new Mutex(false, WriteLockName);
            try
            {
                acquired = mutex.WaitOne(WriteLockTimeout);
            }
            catch (AbandonedMutexException)
            {
                // REG-10: the previous writer died mid-save — we own the
                // lock now, which is exactly what we asked for.
                acquired = true;
            }
        }
        catch (Exception ex)
        {
            // Never fail a save because the lock object could not be used.
            LogService.Warning(
                "Could not acquire the cross-process settings lock; saving without it: " + ex.Message);
        }

        if (!acquired && mutex is not null)
            LogService.Warning(
                "The cross-process settings lock was still held after 2 s " +
                "(another writer or a squatted name, SEC-18); saving without it.");

        return new WriteLockScope(mutex, acquired);
    }

    /// <summary>Releases the cross-process mutex only if this thread owns it.</summary>
    private sealed class WriteLockScope : IDisposable
    {
        private readonly Mutex? _mutex;
        private readonly bool _acquired;

        public WriteLockScope(Mutex? mutex, bool acquired)
        {
            _mutex = mutex;
            _acquired = acquired;
        }

        public void Dispose()
        {
            if (_mutex is null) return;
            if (_acquired)
            {
                try { _mutex.ReleaseMutex(); }
                catch (Exception ex)
                {
                    LogService.Warning("Failed to release the cross-process settings lock: " + ex.Message);
                }
            }
            _mutex.Dispose();
        }
    }

    /// <summary>
    /// Merge-save. Processing keys are only written when <paramref name="saveProcessing"/>
    /// is true so program settings (language, theme, window) are never lost.
    /// </summary>
    public static void SaveSettings(AppSettings s, bool saveProcessing = true)
    {
        lock (Sync)
        {
            // REG-10: hold the cross-process lock around the whole
            // read-merge-write — a lock taken only around the file write
            // would still let two processes merge onto the same stale base.
            using var writeLock = EnterCrossProcessWriteLock();
            var root = LoadObject();
            if (_writeBlocked)
            {
                // REG-09: nothing trustworthy to merge onto — keep the file.
                LogService.Error("Settings save skipped: settings.json is unreadable and no backup exists");
                return;
            }
            MigrateLegacyKeys(root);
            RaiseSchemaVersion(root);

            // Program settings are always persisted.
            root["language"] = s.Language;
            root["appearance_mode"] = s.AppearanceMode;
            root["source_mode"] = s.SourceMode;
            root["size_preset_id"] = s.SizePresetId;
            root["last_folder"] = s.LastFolder;
            root["window_maximized"] = s.WindowMaximized;
            root["window_left"] = double.IsFinite(s.WindowLeft) ? s.WindowLeft : null;
            root["window_top"] = double.IsFinite(s.WindowTop) ? s.WindowTop : null;
            root["window_width"] = s.WindowWidth;
            root["window_height"] = s.WindowHeight;
            // REG-04: the opt-out itself is a program preference and must be
            // persisted even when processing keys are skipped — otherwise
            // "Save last settings" = false never survives a restart.
            root["save_settings"] = s.SaveSettings;

            if (saveProcessing)
            {
                root["min_width"] = s.MinWidth;
                root["min_height"] = s.MinHeight;
                root["jpeg_quality"] = s.JpegQuality;
                root["output_format"] = s.OutputFormat;
                root["output_folder_name"] = s.OutputFolderName;
                root["process_mode"] = s.UseAi ? "ai" : (s.UseThreads ? "threads" : "normal");
                root["max_workers"] = s.MaxWorkers;
                root["keep_original_if_no_resize"] = s.KeepOriginalIfNoResize;
                root["overwrite_files"] = s.OverwriteFiles;
                root["advanced_monitoring"] = s.AdvancedMonitoring;
                root["ai_model"] = s.AiModel;
                root["auto_style_analysis"] = s.AutoStyleAnalysis;
                root["ai_scale"] = s.AiScale;
                root["ai_gpu_id"] = s.AiGpuId;
                root["ai_tile_size"] = s.AiTileSize;
                root["ai_thread_config"] = s.AiThreadConfig;
                root["ai_cooldown_seconds"] = s.AiCooldownSeconds;
                root["ai_exe_path"] = s.AiExePath;
            }

            // Keep an explicitly chosen per-run output base out of the file.
            root.Remove("output_base_dir");
            WriteAtomic(root);
        }
    }

    public static void SetValue(string key, object? value)
    {
        lock (Sync)
        {
            // REG-10: same cross-process read-merge-write as SaveSettings.
            using var writeLock = EnterCrossProcessWriteLock();
            var root = LoadObject();
            if (_writeBlocked)
            {
                // REG-09: same rule as SaveSettings — never overwrite a file
                // that could not be read and has no backup.
                LogService.Error($"SetValue({key}) skipped: settings.json is unreadable and no backup exists");
                return;
            }
            MigrateLegacyKeys(root);
            root[key] = ToNode(value);
            WriteAtomic(root);
        }
    }

    /// <summary>
    /// True when the main settings file was absent or parsed successfully
    /// during the last <see cref="LoadObject"/>. When it is false the disk
    /// content was corrupt/empty and the values came from the backup (or are
    /// defaults) — the next write must not turn that corrupt content into
    /// <c>.bak</c> (REG-05). Read/written under <see cref="Sync"/> only.
    /// </summary>
    private static bool _mainFileHealthy = true;

    /// <summary>
    /// REG-09: set when the main file was unreadable <b>and</b> no backup
    /// could serve as a merge base. The next write is then skipped, so an
    /// unreadable file is never replaced with invented content. Read/written
    /// under <see cref="Sync"/> only.
    /// </summary>
    private static bool _writeBlocked;

    public static JsonObject LoadObject()
    {
        lock (Sync)
        {
            _mainFileHealthy = true;
            _writeBlocked = false;
            string? json = null;
            var readFailed = false;

            if (File.Exists(SettingsFile))
            {
                // REG-05: distinguish a transient IO failure (file briefly
                // locked by an AV) from actual corruption: retry first, and
                // never stamp a locked file as ".corrupt-*".
                for (var attempt = 0; attempt < 3 && json is null; attempt++)
                {
                    try
                    {
                        json = File.ReadAllText(SettingsFile);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        readFailed = true;
                        if (attempt == 2)
                            LogService.Error("Failed to read settings.json after retries", ex);
                        else
                            System.Threading.Thread.Sleep(50);
                    }
                    catch (Exception ex)
                    {
                        readFailed = true;
                        LogService.Error("Failed to read settings.json", ex);
                        break;
                    }
                }
            }

            if (json is not null)
            {
                if (string.IsNullOrWhiteSpace(json))
                {
                    // An empty file holds nothing worth keeping; the backup
                    // (if any) still has the last good settings.
                    _mainFileHealthy = false;
                }
                else
                {
                    try
                    {
                        if (JsonNode.Parse(json) is JsonObject parsed)
                            return parsed;
                        throw new JsonException("settings.json root is not a JSON object");
                    }
                    catch (JsonException ex)
                    {
                        _mainFileHealthy = false;
                        LogService.Error("settings.json is corrupt", ex);
                        try
                        {
                            var corrupt = SettingsFile + ".corrupt-" +
                                DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                            File.Copy(SettingsFile, corrupt, true);
                        }
                        catch { }
                    }
                }
            }

            if (readFailed)
            {
                // REG-09: the main file could not be read (AV lock, transient
                // IO error). Building the next save on an invented empty root
                // is exactly how unknown and processing keys used to get
                // wiped, so prefer the backup — the same recovery the corrupt
                // path uses.
                _mainFileHealthy = false;
                if (TryLoadBackup(out var lockedBase))
                {
                    LogService.Warning(
                        "settings.json was unreadable; the backup is used as the base for the next save");
                    return lockedBase;
                }

                // No trustworthy merge base: block the write instead of
                // replacing a file we could not even read (REG-09).
                _writeBlocked = true;
                LogService.Error(
                    "settings.json is unreadable and no backup exists; the next save is skipped");
                return new JsonObject();
            }

            // REG-05: recover from the backup instead of silently starting
            // over — docs/backup-restore.md promises this recovery.
            if (TryLoadBackup(out var recovered))
            {
                LogService.Warning("settings.json was corrupt or empty; settings recovered from the backup");
                return recovered;
            }

            return new JsonObject();
        }
    }

    /// <summary>
    /// REG-05/REG-09: read <see cref="BackupFile"/> when it holds a JSON
    /// object. Split out so the corrupt path and the unreadable path share
    /// exactly one recovery implementation.
    /// </summary>
    private static bool TryLoadBackup(out JsonObject root)
    {
        root = new JsonObject();
        try
        {
            if (!File.Exists(BackupFile)) return false;

            var backupJson = File.ReadAllText(BackupFile);
            if (string.IsNullOrWhiteSpace(backupJson)) return false;
            if (JsonNode.Parse(backupJson) is not JsonObject parsed) return false;

            root = parsed;
            return true;
        }
        catch (Exception ex)
        {
            LogService.Error("Failed to read the settings backup", ex);
            return false;
        }
    }

    /// <summary>
    /// REG-10: publishes <paramref name="root"/> through a temp file. The
    /// name carries a <see cref="Guid"/> — a fixed <c>settings.json.tmp</c>
    /// is shared by every writer, so two processes saving at the same time
    /// either collided on <c>FileShare.None</c> (the second save failed
    /// with an IOException) or one overwrote the other's temp content and
    /// the loser's <c>File.Replace</c> published foreign data. The
    /// cross-process lock in <see cref="SaveSettings"/> serialises WallLift
    /// writers, but the unique name keeps the file valid even when that
    /// lock times out (a squatted name, SEC-18) or a foreign process writes
    /// the file directly.
    /// </summary>
    private static void WriteAtomic(JsonObject root)
    {
        var json = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        var tmp = SettingsFile + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(SettingsDir);
            File.WriteAllText(tmp, json);
            if (File.Exists(SettingsFile))
            {
                if (!_mainFileHealthy)
                {
                    // REG-05: the on-disk main file is corrupt (or was
                    // unreadable) — .bak holds the last good settings, so
                    // replace the main file without touching the backup.
                    CommitWithRetry(() =>
                    {
                        File.Copy(tmp, SettingsFile, true);
                        File.Delete(tmp);
                    });
                }
                else
                {
                    CommitWithRetry(() =>
                    {
                        try
                        {
                            File.Replace(tmp, SettingsFile, BackupFile, true);
                        }
                        catch
                        {
                            // REG-05: fall back to copy+delete (the backup
                            // keeps the last good settings). REG-10: this
                            // also catches a Replace that lost a race with
                            // a concurrent writer — the unique temp name
                            // guarantees the copy below still carries our
                            // own content. If the temp file is gone the
                            // copy throws and the save fails loudly, as
                            // before.
                            File.Copy(tmp, SettingsFile, true);
                            File.Delete(tmp);
                        }
                    });
                }
            }
            else
            {
                CommitWithRetry(() =>
                {
                    try
                    {
                        File.Move(tmp, SettingsFile);
                    }
                    catch (IOException) when (File.Exists(SettingsFile))
                    {
                        // REG-10: a concurrent writer created the file
                        // between our existence check and the move —
                        // publish over it instead of failing the save.
                        File.Copy(tmp, SettingsFile, true);
                        File.Delete(tmp);
                    }
                });
            }
        }
        catch (Exception ex)
        {
            LogService.Error("Failed to save settings.json", ex);
            try { if (File.Exists(tmp)) File.Delete(tmp); }
            catch (Exception cleanup)
            {
                LogService.Warning("Failed to clean up the settings temp file: " + cleanup.Message);
            }
            throw;
        }
    }

    /// <summary>
    /// REG-10: retries a transient commit failure (an antivirus or a
    /// concurrent writer briefly holding the destination) a few times
    /// before the save is given up on. Only IO sharing problems are
    /// retried; anything else propagates to the caller of
    /// <see cref="WriteAtomic"/>, which logs and rethrows.
    /// </summary>
    private static void CommitWithRetry(Action commit)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                commit();
                return;
            }
            catch (Exception ex) when (attempt < 4 && ex is IOException or UnauthorizedAccessException)
            {
                LogService.Warning(
                    $"settings.json commit attempt {attempt} failed ({ex.Message.TrimEnd('.')}); retrying");
                Thread.Sleep(15);
            }
        }
    }

    private static JsonNode? ToNode(object? value) => value switch
    {
        null => null,
        bool b => JsonValue.Create(b),
        int i => JsonValue.Create(i),
        long l => JsonValue.Create(l),
        double d => JsonValue.Create(d),
        float f => JsonValue.Create((double)f),
        string s => JsonValue.Create(s),
        _ => JsonSerializer.SerializeToNode(value),
    };

    private static bool GetBool(JsonObject root, string key, bool fallback)
    {
        if (!root.TryGetPropertyValue(key, out var node) || node is null) return fallback;
        try
        {
            if (node is JsonValue value)
            {
                if (value.TryGetValue<bool>(out var b)) return b;
                if (value.TryGetValue<string>(out var s))
                {
                    if (bool.TryParse(s, out var parsed)) return parsed;
                    if (s == "1") return true;
                    if (s == "0") return false;
                }
                if (value.TryGetValue<int>(out var i)) return i != 0;
            }
        }
        catch { }
        return fallback;
    }

    private static int GetInt(JsonObject root, string key, int fallback)
    {
        if (!root.TryGetPropertyValue(key, out var node) || node is null) return fallback;
        try
        {
            if (node is JsonValue value)
            {
                if (value.TryGetValue<int>(out var i)) return i;
                if (value.TryGetValue<long>(out var l)) return (int)Math.Clamp(l, int.MinValue, int.MaxValue);
                if (value.TryGetValue<double>(out var d)) return (int)Math.Round(d);
                if (value.TryGetValue<string>(out var s) &&
                    int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)) return parsed;
            }
        }
        catch { }
        return fallback;
    }

    private static double GetDouble(JsonObject root, string key, double fallback)
    {
        if (!root.TryGetPropertyValue(key, out var node) || node is null) return fallback;
        try
        {
            if (node is JsonValue value)
            {
                if (value.TryGetValue<double>(out var d)) return d;
                if (value.TryGetValue<int>(out var i)) return i;
                if (value.TryGetValue<string>(out var s) &&
                    double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)) return parsed;
            }
        }
        catch { }
        return fallback;
    }

    private static string GetString(JsonObject root, string key, string fallback)
        => GetStringOrNull(root, key) ?? fallback;

    private static string? GetStringOrNull(JsonObject root, string key)
    {
        if (!root.TryGetPropertyValue(key, out var node) || node is null) return null;
        try
        {
            if (node is JsonValue value)
            {
                if (value.TryGetValue<string>(out var s)) return s;
                return value.ToJsonString().Trim('"');
            }
        }
        catch { }
        return null;
    }

    private static string NormalizeFormat(string? value)
    {
        var format = (value ?? "jpg").Trim().ToLowerInvariant();
        return format switch
        {
            "jpeg" => "jpg",
            "tif" => "tiff",
            "keep" or "jpg" or "png" or "webp" or "bmp" or "tiff" => format,
            _ => "jpg",
        };
    }

    public static void OpenFolder()
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(SettingsDir) { UseShellExecute = true }); }
        catch (Exception ex) { LogService.Error("Failed to open settings folder", ex); }
    }
}
