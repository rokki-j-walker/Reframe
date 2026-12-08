using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;
using WallLift.Models;

namespace WallLift.Services;

public sealed class ImageProcessor : IDisposable
{
    public static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".webp", ".bmp", ".tif", ".tiff",
    };

    private const int MaxStatsEntries = 2000;
    internal const long MaxPixels = 200_000_000;

    /// <summary>AI-04: minutes a single Real-ESRGAN run may take.</summary>
    internal const int AiTimeoutMinutes = 5;

    /// <summary>
    /// True when the AI output (input × scale²) fits into the pixel budget.
    /// Guards against the 200 MP × 4 = 3.2 GP blow-up (REL-11).
    /// </summary>
    internal static bool AiOutputWithinBudget(int width, int height, int scale, long maxPixels = MaxPixels)
    {
        if (width <= 0 || height <= 0 || scale <= 0) return false;
        try
        {
            checked
            {
                var projected = (long)width * scale * (long)height * scale;
                return projected <= maxPixels;
            }
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    /// <summary>
    /// Conservative size of everything written to the result folder (REL-17).
    /// AI upscales pixels by <c>scale²</c>; a plain resize may enlarge the
    /// image up to the target, so double the input as a lower bound.
    /// </summary>
    internal static long EstimateOutputBytes(long totalInputBytes, bool useAi, int scale)
    {
        if (totalInputBytes <= 0) return 0;
        try
        {
            checked
            {
                return useAi
                    ? totalInputBytes * scale * scale
                    : totalInputBytes * 2;
            }
        }
        catch (OverflowException)
        {
            return long.MaxValue;
        }
    }

    /// <summary>
    /// Peak bytes needed in %TEMP% for the AI stage (REL-17). Workers run
    /// concurrently, each holding an input PNG plus its 4× output.
    /// </summary>
    internal static long EstimateAiTempBytes(long maxSingleInputBytes, int scale, int workers)
    {
        if (maxSingleInputBytes <= 0) return 0;
        var lanes = Math.Clamp(workers, 1, 64);
        try
        {
            checked
            {
                return maxSingleInputBytes * scale * scale * lanes;
            }
        }
        catch (OverflowException)
        {
            return long.MaxValue;
        }
    }

    /// <summary>
    /// IMG-08: one input file of the free-space estimate. The header size is
    /// read from the file header (not decoded); <c>Width/Height <= 0</c>
    /// means the header could not be read and only the compressed length is
    /// known.
    /// </summary>
    internal readonly record struct EstimateInput(string Path, long CompressedBytes, int Width, int Height);

    /// <summary>
    /// IMG-08: upper bound of bytes one stored pixel of an output format can
    /// take. The lossless formats are bounded by their raw BGRA layout plus
    /// the per-row filter/padding overhead; JPG/WEBP are lossy and stay below
    /// the raw size in practice.
    /// </summary>
    internal static double OutputBytesPerPixel(string format)
        => format switch
        {
            "jpg" or "webp" => 3.0,
            _ => 4.2,
        };

    /// <summary>
    /// IMG-08: conservative size of everything one input file writes to the
    /// result folder, computed from <b>pixels</b> instead of the compressed
    /// source bytes. A small JPEG can decode to megapixels that a PNG/BMP/TIFF
    /// output stores at ~4 bytes each — the old "compressed × 2" lower bound
    /// under-estimated that by 2–10× and let a full disk fail mid-batch.
    /// </summary>
    internal static long EstimateOneOutputBytes(EstimateInput file, string? selectedFormat, int minWidth, int minHeight)
    {
        long pixels;
        if (file.Width > 0 && file.Height > 0)
        {
            var target = CalculateNewSize(file.Width, file.Height, minWidth, minHeight);
            // The output never has fewer pixels than the copy-if-unchanged
            // path writes, and never more than the projected target.
            pixels = Math.Max((long)file.Width * file.Height,
                (long)target.Width * target.Height);
        }
        else
        {
            // Header unreadable: fall back to the compressed length with the
            // worst observed JPEG→PNG expansion, still a bound and not zero.
            try
            {
                checked { return file.CompressedBytes * 4; }
            }
            catch (OverflowException)
            {
                return long.MaxValue;
            }
        }

        long pixelBytes;
        try
        {
            checked { pixelBytes = (long)Math.Ceiling(pixels * OutputBytesPerPixel(ResolveOutputFormat(file.Path, selectedFormat))); }
        }
        catch (OverflowException)
        {
            pixelBytes = long.MaxValue;
        }

        // A "keep the original" copy writes the source bytes verbatim; never
        // budget less than what would actually be copied.
        return pixelBytes >= file.CompressedBytes ? pixelBytes : file.CompressedBytes;
    }

    /// <summary>IMG-08: pixel-based batch estimate (see <see cref="EstimateOneOutputBytes"/>).</summary>
    internal static long EstimateOutputBytesFromPixels(
        IEnumerable<EstimateInput> files, string? selectedFormat, int minWidth, int minHeight)
    {
        long total = 0;
        foreach (var file in files)
        {
            var one = EstimateOneOutputBytes(file, selectedFormat, minWidth, minHeight);
            total = total >= long.MaxValue - one ? long.MaxValue : total + one;
        }

        return total;
    }

    /// <summary>
    /// IMG-08: AI temp volume from *decoded* pixels — each worker holds an
    /// input PNG and its scale² output PNG at the same time, both bounded by
    /// <see cref="OutputBytesPerPixel"/> for png.
    /// </summary>
    internal static long EstimateAiTempBytesFromPixels(long maxSinglePixels, int scale, int workers)
    {
        if (maxSinglePixels <= 0) return 0;
        var lanes = Math.Clamp(workers, 1, 64);
        try
        {
            var single = Math.Ceiling(maxSinglePixels * OutputBytesPerPixel("png"));
            var perLane = single * (1.0 + (double)scale * scale);
            checked
            {
                return (long)perLane * lanes;
            }
        }
        catch (OverflowException)
        {
            return long.MaxValue;
        }
    }

    public string SourceDir { get; }
    public AppSettings Settings { get; }
    public List<string> SelectedFiles { get; }
    public string ResultDir { get; }
    public List<string> Files { get; } = new();
    public ProcessingStats Stats { get; } = new();
    public List<string> Errors { get; } = new();
    public List<string> Warnings { get; } = new();
    public string? ErrorReportPath { get; private set; }

    private readonly CancellationTokenSource _cts = new();
    private readonly ManualResetEventSlim _pauseEvent = new(true);
    private readonly object _outputLock = new();
    /// <summary>Guards the AI parameter triple and its persistence (REL-26).</summary>
    private readonly object _settingsLock = new();
    private readonly HashSet<string> _reservedOutputs = new(StringComparer.OrdinalIgnoreCase);
    private readonly StyleAnalyzer _styleAnalyzer = new();
    private bool _disposed;

    /// <summary>
    /// IMG-07: how long a single Real-ESRGAN run may take before it is
    /// killed. An instance property (instead of the <see cref="AiTimeoutMinutes"/>
    /// constant alone) so tests can exercise the kill path without waiting
    /// the full five minutes.
    /// </summary>
    internal TimeSpan AiTimeout { get; set; } = TimeSpan.FromMinutes(AiTimeoutMinutes);

    /// <summary>
    /// IMG-07: bound for awaiting the redirected pipe readers after the
    /// process was killed. A descendant that inherited the pipe can keep it
    /// open forever, which used to hang the worker for the whole run.
    /// </summary>
    internal TimeSpan DrainTimeout { get; set; } = TimeSpan.FromSeconds(15);

    public CancellationToken Token => _cts.Token;
    public bool IsPaused => !_pauseEvent.IsSet;

    public event Action<string>? StatusChanged;
    public event Action<int, int, int>? TotalProgressChanged;
    public event Action<int, string>? CurrentProgressChanged;
    public event Action<string>? FileStarted;
    public event Action<string>? FileCopied;
    public event Action<string>? FileProcessed;
    /// <summary>(file, localized summary, raw technical detail).</summary>
    public event Action<string, string, string>? FileError;
    /// <summary>(file, localized summary, raw technical detail).</summary>
    public event Action<string, string, string>? AiFallback;
    public event Action<ProcessingStats>? StatsChanged;
    public event Action<bool, int, string>? Finished;

    public ImageProcessor(string sourceDir, AppSettings settings, IEnumerable<string>? selectedFiles = null)
    {
        SourceDir = Path.GetFullPath(sourceDir);
        Settings = settings;
        SelectedFiles = selectedFiles?.ToList() ?? new List<string>();
        ResultDir = GetResultDir();

        if (string.Equals(Path.GetFullPath(ResultDir), SourceDir, StringComparison.OrdinalIgnoreCase))
            throw new LocalizedMessageException(LocalizationService.T("processor.error.output_equals_source"));

        Directory.CreateDirectory(ResultDir);
        CleanupTempFiles();
        Files.AddRange(FindImages());
        Stats.TotalCount = Files.Count;

        // AI-06: a per-file style-analysis failure falls back to the filename
        // heuristic for that file only — and the user sees it as a warning.
        _styleAnalyzer.WarningSink = RecordStyleFallback;
    }

    private void CleanupTempFiles()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(ResultDir, "*.tmp-*", SearchOption.TopDirectoryOnly))
            {
                try { File.Delete(file); } catch { }
            }

            // A crash before the atomic move used to leave the zero-byte
            // reservation placeholder behind, and the next run then picked
            // "name_1" because the empty file existed (REL-12).
            foreach (var file in Directory.EnumerateFiles(ResultDir, "*", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    if (SupportedExtensions.Contains(Path.GetExtension(file)) &&
                        new FileInfo(file).Length == 0)
                    {
                        File.Delete(file);
                        LogService.Warning("Removed empty placeholder left by a previous run: " + file);
                    }
                }
                catch { }
            }
        }
        catch (Exception ex)
        {
            LogService.Error("Failed to clean temporary output files", ex);
        }
    }

    /// <summary>IMG-03: prefixes of the AI/style temp entries in %TEMP%.</summary>
    internal static readonly string[] StaleTempPrefixes =
    {
        "walllift_ai_",       // per-run AI work folder + walllift_ai_result_*.png
        "walllift_style_",    // per-run style analyzer *.json
    };

    /// <summary>
    /// IMG-03: a Kill()/crash of Reframe skips the <c>finally</c> that removes
    /// <c>%TEMP%\walllift_ai_<guid>\</c> and its result PNG, so a single
    /// interrupted run can leave hundreds of MB behind. Startup sweeps entries
    /// older than <paramref name="minAge"/>; younger entries are left alone —
    /// a parallel Reframe instance may be using them right now.
    /// </summary>
    /// <returns>The number of removed entries (for logging/tests).</returns>
    internal static int SweepStaleTempFiles(TimeSpan minAge)
    {
        var removed = 0;
        var cutoffUtc = DateTime.UtcNow - minAge;
        try
        {
            var temp = Path.GetTempPath();

            foreach (var dir in Directory.EnumerateDirectories(temp))
            {
                var name = Path.GetFileName(dir);
                if (!StaleTempPrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (!IsStale(dir, cutoffUtc)) continue;

                try
                {
                    Directory.Delete(dir, recursive: true);
                    removed++;
                    LogService.Info("IMG-03: removed stale temp folder " + dir);
                }
                catch (Exception ex)
                {
                    LogService.Warning($"IMG-03: cannot remove stale temp folder {dir}: {ex.Message}");
                }
            }

            foreach (var file in Directory.EnumerateFiles(temp))
            {
                var name = Path.GetFileName(file);
                if (!StaleTempPrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (!IsStale(file, cutoffUtc)) continue;

                try
                {
                    File.Delete(file);
                    removed++;
                    LogService.Info("IMG-03: removed stale temp file " + file);
                }
                catch (Exception ex)
                {
                    LogService.Warning($"IMG-03: cannot remove stale temp file {file}: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            LogService.Error("Stale %TEMP% sweep failed", ex);
        }

        return removed;
    }

    private static bool IsStale(string path, DateTime cutoffUtc)
    {
        try
        {
            var utc = Directory.Exists(path)
                ? Directory.GetLastWriteTimeUtc(path)
                : File.GetLastWriteTimeUtc(path);
            return utc <= cutoffUtc;
        }
        catch (Exception ex)
        {
            // An unreadable timestamp must not delete anything.
            LogService.Warning($"IMG-03: no timestamp for {path}: {ex.Message}");
            return false;
        }
    }

    private List<string> FindImages()
    {
        if (SelectedFiles.Count > 0)
        {
            return SelectedFiles
                .Where(file => File.Exists(file) && SupportedExtensions.Contains(Path.GetExtension(file)))
                .Select(Path.GetFullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(file => Path.GetFileName(file), StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        if (!Directory.Exists(SourceDir)) return new List<string>();
        return Directory.EnumerateFiles(SourceDir, "*", SearchOption.TopDirectoryOnly)
            .Where(file => SupportedExtensions.Contains(Path.GetExtension(file)))
            .OrderBy(file => Path.GetFileName(file), StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private string GetResultDir()
    {
        var folder = string.IsNullOrWhiteSpace(Settings.OutputFolderName)
            ? "Reframe_result"
            : Settings.OutputFolderName.Trim();

        if (folder is "." or ".." || folder.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new LocalizedMessageException(LocalizationService.T("processor.error.invalid_output"));

        var baseDir = string.IsNullOrWhiteSpace(Settings.OutputBaseDir) ? SourceDir : Settings.OutputBaseDir!;
        var basePath = Path.GetFullPath(baseDir);
        var result = Path.GetFullPath(Path.Combine(basePath, folder));
        var prefix = basePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                     + Path.DirectorySeparatorChar;
        if (!result.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new LocalizedMessageException(LocalizationService.T("processor.error.invalid_output"));
        return result;
    }

    public void Pause()
    {
        _pauseEvent.Reset();
        StatusChanged?.Invoke(LocalizationService.T("processor.state.paused"));
    }

    public void Resume()
    {
        _pauseEvent.Set();
        StatusChanged?.Invoke(LocalizationService.T("processor.state.resumed"));
    }

    public void Cancel()
    {
        StatusChanged?.Invoke(LocalizationService.T("processor.state.cancelling"));
        _cts.Cancel();
        _pauseEvent.Set();
    }

    public async Task RunAsync()
    {
        StatusChanged?.Invoke(LocalizationService.T("processor.state.started"));
        TotalProgressChanged?.Invoke(Stats.DoneCount, Stats.TotalCount, Stats.TotalPercent);
        StatsChanged?.Invoke(Stats);

        if (Files.Count == 0)
        {
            StatusChanged?.Invoke(LocalizationService.T("processor.state.no_images"));
            Finish(false, 0);
            return;
        }

        try
        {
            if (Settings.UseAi ? Math.Max(1, Settings.MaxWorkers) > 1 : Settings.UseThreads)
                await RunThreadedAsync();
            else
                await RunSingleAsync();
        }
        catch (OperationCanceledException)
        {
            // Expected when the user cancels.
        }
        finally
        {
            WriteErrorReport();

            if (Token.IsCancellationRequested)
                StatusChanged?.Invoke(LocalizationService.T("processor.state.cancelled"));
            else if (Errors.Count > 0)
                StatusChanged?.Invoke(LocalizationService.T("processor.state.finished_errors"));
            else
                StatusChanged?.Invoke(LocalizationService.T("processor.state.finished"));

            Finish(Token.IsCancellationRequested, Errors.Count);
        }
    }

    private void WriteErrorReport()
    {
        if (Errors.Count == 0 && Warnings.Count == 0) return;

        try
        {
            var lines = new List<string>(Errors);
            if (Warnings.Count > 0)
            {
                if (lines.Count > 0) lines.Add("");
                lines.Add(LocalizationService.T("processor.report_warnings"));
                lines.AddRange(Warnings);
            }

            // VIS-20: a warnings-only run must not be labelled as an error
            // report — different file name and a neutral UI label.
            var warningsOnly = Errors.Count == 0;
            var kind = warningsOnly ? "warnings" : "errors";
            var path = Path.Combine(ResultDir,
                $"processing-{kind}-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            File.WriteAllLines(path, lines);
            ErrorReportPath = path;
            ErrorReportWarningsOnly = warningsOnly;
            LogService.Info($"Processing report ({kind}): {path}");
        }
        catch (Exception ex)
        {
            LogService.Error("Failed to write the processing error report", ex);
        }
    }

    /// <summary>True when <see cref="ErrorReportPath"/> lists warnings only.</summary>
    public bool ErrorReportWarningsOnly { get; private set; }

    /// <summary>
    /// AI was skipped or failed and the file fell back to a standard resize.
    /// The file is not lost, but the user must learn about it (REL-11).
    /// </summary>
    private void RecordAiFallback(string file, string reason, string? detail = null)
    {
        var line = LocalizationService.T("processor.ai_fallback_file",
            ("filename", Path.GetFileName(file)), ("error", reason));
        LogService.Warning(line);
        if (!string.IsNullOrWhiteSpace(detail)) LogService.Info("AI fallback detail: " + detail);
        lock (Stats)
        {
            if (Warnings.Count < MaxStatsEntries) Warnings.Add(line);
        }
        AiFallback?.Invoke(Path.GetFileName(file), reason, detail ?? reason);
    }

    /// <summary>
    /// AI-06: style analysis could not run for this file — the filename
    /// heuristic picks the model instead, and the user is told (the old
    /// behaviour disabled analysis for the whole batch, silently).
    /// </summary>
    private void RecordStyleFallback(string file, string summary, string? detail)
    {
        var line = LocalizationService.T("processor.style_analysis_warning",
            ("filename", Path.GetFileName(file)), ("error", summary));
        LogService.Warning(line);
        if (!string.IsNullOrWhiteSpace(detail)) LogService.Info("Style analysis detail: " + detail);
        lock (Stats)
        {
            if (Warnings.Count < MaxStatsEntries) Warnings.Add(line);
        }
        AiFallback?.Invoke(Path.GetFileName(file), summary, detail ?? summary);
    }

    /// <summary>Header-only image size, used to budget AI output before decoding.</summary>
    internal static (int Width, int Height)? TryReadImageSize(string path)
    {
        try
        {
            using var data = SKData.Create(path);
            if (data is null) return null;
            using var codec = SKCodec.Create(data);
            if (codec is null) return null;
            return (codec.Info.Width, codec.Info.Height);
        }
        catch (Exception ex)
        {
            LogService.Error($"Failed to read image header for {path}", ex);
            return null;
        }
    }

    private async Task RunSingleAsync()
    {
        foreach (var file in Files)
        {
            if (Token.IsCancellationRequested) break;
            if (!await WaitIfPausedAsync(Token)) break;

            FileStarted?.Invoke(Path.GetFileName(file));
            var result = await SafeProcessOneAsync(file, uiEnabled: true);
            ApplyResult(file, result);
        }
    }

    private async Task RunThreadedAsync()
    {
        var workers = Math.Max(1, Settings.MaxWorkers);
        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = workers,
            CancellationToken = Token,
        };

        try
        {
            await Parallel.ForEachAsync(Files, options, async (file, ct) =>
            {
                if (!await WaitIfPausedAsync(ct)) return;
                FileStarted?.Invoke(Path.GetFileName(file));
                var result = await SafeProcessOneAsync(file, uiEnabled: true);
                ApplyResult(file, result);
            });
        }
        catch (OperationCanceledException)
        {
            // Expected when the user cancels.
        }
    }

    private async Task<bool> WaitIfPausedAsync(CancellationToken token)
    {
        if (token.IsCancellationRequested) return false;
        if (_pauseEvent.IsSet) return true;

        try
        {
            await Task.Run(() =>
            {
                while (!_pauseEvent.Wait(100))
                    token.ThrowIfCancellationRequested();
                token.ThrowIfCancellationRequested();
            }, token);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private async Task<ProcessResult> SafeProcessOneAsync(string file, bool uiEnabled)
    {
        try
        {
            if (Token.IsCancellationRequested) return new ProcessResult { Status = "cancelled" };
            if (!await WaitIfPausedAsync(Token)) return new ProcessResult { Status = "cancelled" };
            return await ProcessOneAsync(file, uiEnabled);
        }
        catch (OperationCanceledException)
        {
            return new ProcessResult { Status = "cancelled" };
        }
        catch (Exception ex)
        {
            if (Token.IsCancellationRequested) return new ProcessResult { Status = "cancelled" };
            LogService.Error($"Failed to process {file}", ex);
            // LOC-02: the list gets a localized summary; the raw text goes
            // into Detail (tooltip/report/log).
            return new ProcessResult
            {
                Status = "error",
                Error = ErrorLocalizer.Summary(ex),
                Detail = ErrorLocalizer.TechnicalDetails(ex),
            };
        }
    }

    private void ApplyResult(string file, ProcessResult result)
    {
        if (result.Status == "cancelled") return;

        string name;
        string? error = null;
        string? detail = null;
        int done, total, percent;

        lock (Stats)
        {
            Stats.DoneCount++;
            name = Path.GetFileName(file);
            if (result.Status == "copied")
            {
                Stats.CopiedCount++;
                if (Stats.CopiedFiles.Count < MaxStatsEntries) Stats.CopiedFiles.Add(name);
            }
            else if (result.Status == "processed")
            {
                Stats.ProcessedCount++;
                if (Stats.ProcessedFiles.Count < MaxStatsEntries) Stats.ProcessedFiles.Add(name);
            }
            else
            {
                Stats.ErrorCount++;
                if (Stats.ErrorFiles.Count < MaxStatsEntries) Stats.ErrorFiles.Add(name);
                error = string.IsNullOrWhiteSpace(result.Error) ? "unknown" : result.Error;
                detail = string.IsNullOrWhiteSpace(result.Detail)
                    ? result.Error
                    : result.Detail;
                if (Errors.Count < MaxStatsEntries)
                {
                    // Report keeps both: localized summary for the user and
                    // the raw technical detail for support (LOC-02).
                    Errors.Add(LocalizationService.T("processor.error.file",
                        ("filename", name), ("error", error), ("line", new string('-', 80))));
                    if (!string.IsNullOrWhiteSpace(detail) && detail != error)
                        Errors.Add("    " + detail);
                }
            }

            // PERF-09: snapshot the counters for the progress event while
            // still holding the lock — with MaxWorkers > 1 a later worker
            // must not be able to publish a *lower* value after this one.
            done = Stats.DoneCount;
            total = Stats.TotalCount;
            percent = Stats.TotalPercent;
        }

        // PERF-09: every event fires *outside* the lock. The UI handlers do a
        // synchronous Dispatcher.Invoke, so raising them under the lock would
        // couple it to the UI thread (a latent deadlock for any future
        // synchronous wait).
        if (result.Status == "copied") FileCopied?.Invoke(name);
        else if (result.Status == "processed") FileProcessed?.Invoke(name);
        else FileError?.Invoke(name, error!, detail!);

        TotalProgressChanged?.Invoke(done, total, percent);
        StatsChanged?.Invoke(Stats);
    }

    private async Task<ProcessResult> ProcessOneAsync(string file, bool uiEnabled)
    {
        if (Token.IsCancellationRequested) return new ProcessResult { Status = "cancelled" };
        if (uiEnabled) CurrentProgressChanged?.Invoke(0, LocalizationService.T("processor.opening_file"));

        using var decoded = DecodeOriented(file);
        var originalWidth = decoded.Width;
        var originalHeight = decoded.Height;
        var (newWidth, newHeight) = CalculateNewSize(originalWidth, originalHeight);

        // FUN-23: reject an over-budget target (e.g. 300×30000 scaled to
        // 2560×256000) before Resize/TIFF/BMP buffers try to allocate
        // gigabytes. The file fails with a localized reason, not an OOM.
        if ((long)newWidth * newHeight > MaxPixels)
            throw new LocalizedMessageException(LocalizationService.T("processor.error.too_large",
                ("width", newWidth), ("height", newHeight)));

        var resizeNeeded = newWidth != originalWidth || newHeight != originalHeight;
        var upscaleNeeded = newWidth > originalWidth || newHeight > originalHeight;

        if (uiEnabled)
        {
            CurrentProgressChanged?.Invoke(20, LocalizationService.T("processor.original_size",
                ("width", originalWidth), ("height", originalHeight)));
            CurrentProgressChanged?.Invoke(35, LocalizationService.T("processor.target_size",
                ("width", newWidth), ("height", newHeight)));
        }

        if (!resizeNeeded && Settings.KeepOriginalIfNoResize)
        {
            var outPath = ReserveOutputPath(file, Path.GetExtension(file));
            if (uiEnabled) CurrentProgressChanged?.Invoke(70, LocalizationService.T("processor.copying_unchanged"));
            // FUN-22: never delete the destination on failure — with
            // OverwriteFiles it still holds the previous run's file (and may
            // even be the source, FUN-25). The writer cleans up its own
            // ".tmp-*" file, so nothing partial is left behind.
            await CopyFileAtomicAsync(file, outPath);
            if (uiEnabled) CurrentProgressChanged?.Invoke(100, LocalizationService.T("processor.copied_unchanged"));
            return new ProcessResult { Status = "copied", OutputPath = outPath };
        }

        string? aiFallbackReason = null;
        string? aiFallbackDetail = null;
        var inputReleased = false;

        if (Settings.UseAi && upscaleNeeded)
        {
            string? aiPath = null;

            var scale = Math.Max(1, Settings.AiScale);
            if (!AiOutputWithinBudget(originalWidth, originalHeight, scale))
            {
                // Budget the AI output before launching the tool: a 200 MP
                // input at ×4 would ask for 3.2 billion pixels (REL-11).
                var projected = (long)originalWidth * scale * (long)originalHeight * scale;
                var megapixels = (projected / 1_000_000.0)
                    .ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
                aiFallbackReason = LocalizationService.T("processor.error.ai_too_large",
                    ("width", originalWidth), ("height", originalHeight),
                    ("scale", scale), ("mp", megapixels));
            }
            else
            {
                try
                {
                    if (uiEnabled) CurrentProgressChanged?.Invoke(45, LocalizationService.T("processor.ai_upscale"));

                    var model = Settings.AiModel;
                    if (Settings.AutoStyleAnalysis)
                    {
                        // SEC-16: deep-verify the pinned style helper once per
                        // session before the batch first launches it — a
                        // swapped binary in the tools folder must not run
                        // (AI-03: only the default install is pinned, so a
                        // custom build skips the gate). An *absent* helper
                        // stays a StyleAnalyzer "unavailable" case below and
                        // must not fail the file.
                        if (File.Exists(AiAssetsService.StyleAnalyzerExe))
                            AiLaunchGuard.EnsureVerified(AiAssetsService.StyleAnalyzerExe);

                        if (uiEnabled) CurrentProgressChanged?.Invoke(46, LocalizationService.T("processor.analyzing_style"));
                        model = await _styleAnalyzer.ChooseModelAsync(file, Settings.AiModel, Token);
                        if (uiEnabled) CurrentProgressChanged?.Invoke(47, LocalizationService.T("processor.auto_model", ("model", model)));
                    }

                    aiPath = await RunAiUpscaleAsync(file, model, decoded);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // A failed upscaler must not lose the file: fall back to
                    // the standard resize below and tell the user.
                    LogService.Error($"AI upscale failed for {file}; falling back to standard resize", ex);
                    aiFallbackReason = ErrorLocalizer.Summary(ex);
                aiFallbackDetail = ErrorLocalizer.TechnicalDetails(ex);
                }
            }

            if (aiPath is not null)
            {
                try
                {
                    SKBitmap? resized = null;
                    try
                    {
                        var aiSize = TryReadImageSize(aiPath);
                        // REL-13: fail closed — an unreadable header must not
                        // skip the budget check and reach the decoder.
                        if (aiSize is null)
                            throw new InvalidOperationException(
                                LocalizationService.T("processor.error.ai_decode"));
                        if ((long)aiSize.Value.Width * aiSize.Value.Height > MaxPixels)
                            throw new LocalizedMessageException(LocalizationService.T("processor.error.too_large",
                                ("width", aiSize.Value.Width), ("height", aiSize.Value.Height)));

                        // PERF-07: release the decoded source before
                        // allocating the (much larger) AI output — the two
                        // are never needed at the same time. `using var
                        // decoded` disposes again at the end, which SkiaSharp
                        // treats as a no-op on an already-released handle.
                        inputReleased = true;
                        decoded.Dispose();

                        using var aiBitmap = SKBitmap.Decode(aiPath)
                            ?? throw new LocalizedMessageException(LocalizationService.T("processor.error.ai_decode"));
                        resized = aiBitmap.Resize(new SKImageInfo(newWidth, newHeight),
                            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear))
                            ?? throw new LocalizedMessageException(LocalizationService.T("processor.error.ai_resize"));
                    }
                    catch (OperationCanceledException)
                    {
                        resized?.Dispose();
                        throw;
                    }
                    catch (Exception ex)
                    {
                        resized?.Dispose();
                        // REL-16: keep inputReleased as-is — the source really
                        // was disposed above, and the standard-resize path
                        // below re-reads it when the flag stays true.
                        LogService.Error($"AI output unusable for {file}; falling back to standard resize", ex);
                        aiFallbackReason = ErrorLocalizer.Summary(ex);
                        aiFallbackDetail = ErrorLocalizer.TechnicalDetails(ex);
                    }

                    if (resized is not null)
                    {
                        using (resized)
                        {
                            if (Token.IsCancellationRequested) return new ProcessResult { Status = "cancelled" };
                            if (uiEnabled) CurrentProgressChanged?.Invoke(75, LocalizationService.T("processor.final_resize",
                                ("width", newWidth), ("height", newHeight)));

                            var format = GetOutputFormat(file);
                            var extension = GetOutputExtension(file, format);
                            var outPath = ReserveOutputPath(file, extension);
                            if (uiEnabled) CurrentProgressChanged?.Invoke(90, LocalizationService.T("processor.saving_image",
                                ("format", format.ToUpperInvariant())));
                            // FUN-22: on failure keep whatever is at outPath
                            // (a previous run's file under OverwriteFiles);
                            // SaveBitmapAsync removes only its own temp file.
                            await SaveBitmapAsync(resized, outPath, format);
                            if (uiEnabled) CurrentProgressChanged?.Invoke(100, LocalizationService.T("processor.done"));
                            return new ProcessResult { Status = "processed", OutputPath = outPath };
                        }
                    }
                }
                finally
                {
                    TryDelete(aiPath);
                }
            }

            if (aiFallbackReason is not null)
                RecordAiFallback(file, aiFallbackReason, aiFallbackDetail);
        }

        if (uiEnabled)
        {
            var resizeStatus = aiFallbackReason is not null
                ? LocalizationService.T("processor.ai_fallback_short", ("error", aiFallbackReason))
                : LocalizationService.T("processor.standard_resize");
            CurrentProgressChanged?.Invoke(55, resizeStatus);
        }

        // REL-16: the source may have been released for the AI output path;
        // re-read it in that case instead of touching a disposed bitmap.
        SKBitmap? reloaded = null;
        try
        {
            var sourceForResize = decoded;
            if (inputReleased)
            {
                sourceForResize = DecodeOriented(file);
                reloaded = sourceForResize;
            }

            using var finalBitmap = sourceForResize.Resize(new SKImageInfo(newWidth, newHeight),
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear))
                ?? throw new LocalizedMessageException(LocalizationService.T("processor.error.resize"));

            var outputFormat = GetOutputFormat(file);
            var outputExtension = GetOutputExtension(file, outputFormat);
            var outputPath = ReserveOutputPath(file, outputExtension);
            if (uiEnabled) CurrentProgressChanged?.Invoke(85, LocalizationService.T("processor.saving_image",
                ("format", outputFormat.ToUpperInvariant())));
            // FUN-22: a failed save must not delete an existing destination
            // file; only the writer's temp file is removed.
            await SaveBitmapAsync(finalBitmap, outputPath, outputFormat);
            if (uiEnabled) CurrentProgressChanged?.Invoke(100, LocalizationService.T("processor.done"));
            return new ProcessResult { Status = "processed", OutputPath = outputPath };
        }
        finally
        {
            reloaded?.Dispose();
        }
    }

    private (int Width, int Height) CalculateNewSize(int width, int height)
        => CalculateNewSize(width, height, Settings.MinWidth, Settings.MinHeight);

    internal static (int Width, int Height) CalculateNewSize(int width, int height, int minWidth, int minHeight)
    {
        if (width <= 0 || height <= 0) return (Math.Max(1, width), Math.Max(1, height));

        // Minimum mode: never downscale; enlarge only as much as needed to
        // reach the requested minimum size.
        var scale = Math.Max(1.0, Math.Max(minWidth / (double)width, minHeight / (double)height));

        // FUN-23: a hand-edited min_width or a "long" image (300×30000) can
        // scale to hundreds of megapixels; (int)Math.Ceiling of an extreme
        // value even wraps to a negative size. Clamp to a sane range here and
        // let the caller reject the over-budget target with
        // processor.error.too_large *before* Resize allocates anything.
        return (ClampDimension(width * scale), ClampDimension(height * scale));
    }

    private static int ClampDimension(double value)
    {
        if (double.IsNaN(value) || value < 1) return 1;
        if (value >= int.MaxValue) return int.MaxValue;
        return (int)Math.Ceiling(value);
    }

    private string GetOutputFormat(string sourceFile) => ResolveOutputFormat(sourceFile, Settings.OutputFormat);

    /// <summary>IMG-08: extracted from the instance method so the free-space
    /// preflight can resolve the output format of a file (see
    /// <see cref="EstimateOneOutputBytes"/>).</summary>
    internal static string ResolveOutputFormat(string sourceFile, string? selectedFormat)
    {
        var selected = (selectedFormat ?? "jpg").ToLowerInvariant();
        if (selected == "keep")
        {
            var sourceFormat = Path.GetExtension(sourceFile).ToLowerInvariant().TrimStart('.');
            if (sourceFormat == "jpeg") return "jpg";
            if (sourceFormat == "tif") return "tiff";
            if (sourceFormat is "jpg" or "png" or "webp" or "bmp" or "tiff") return sourceFormat;
            return "jpg";
        }
        if (selected is "jpg" or "png" or "webp" or "bmp" or "tiff") return selected;
        return "jpg";
    }

    private static string GetOutputExtension(string sourceFile, string format)
    {
        if (format == "jpg" && Path.GetExtension(sourceFile).Equals(".jpeg", StringComparison.OrdinalIgnoreCase))
            return ".jpeg";
        if (format == "tiff" && Path.GetExtension(sourceFile).Equals(".tiff", StringComparison.OrdinalIgnoreCase))
            return ".tiff";
        return format == "tiff" ? ".tif" : $".{format}";
    }

    private string ReserveOutputPath(string sourceFile, string extension)
    {
        var baseName = Path.GetFileNameWithoutExtension(sourceFile);
        var sourcePath = Path.GetFullPath(sourceFile);
        lock (_outputLock)
        {
            var candidate = Path.Combine(ResultDir, baseName + extension);
            var counter = 1;

            // FUN-25: the source itself is never a valid destination — in
            // files mode a selected file may live inside the result folder,
            // and with OverwriteFiles the candidate can be the source path.
            bool IsSource(string path) =>
                string.Equals(Path.GetFullPath(path), sourcePath, StringComparison.OrdinalIgnoreCase);

            if (Settings.OverwriteFiles)
            {
                while (!_reservedOutputs.Add(candidate) || IsSource(candidate))
                {
                    candidate = Path.Combine(ResultDir, $"{baseName}_{counter}{extension}");
                    counter++;
                }
                return candidate;
            }

            while (File.Exists(candidate) || IsSource(candidate) || !_reservedOutputs.Add(candidate))
            {
                candidate = Path.Combine(ResultDir, $"{baseName}_{counter}{extension}");
                counter++;
            }

            // Reserve the name in memory only: creating a zero-byte file here
            // used to survive a crash and force "_1" names on the next run
            // (REL-12). The output is written to ".tmp-*" and moved in.
            return candidate;
        }
    }

    private async Task CopyFileAtomicAsync(string source, string destination)
    {
        var temp = destination + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read,
                             256 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None,
                             256 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                // REL-22: pass the token — a Cancel during a multi-GB copy
                // must abort mid-transfer, not only before the delegate runs.
                await input.CopyToAsync(output, Token);
            }

            Token.ThrowIfCancellationRequested();
            MoveIntoPlace(temp, destination);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    /// <summary>
    /// IMG-06: an atomic rename into the result folder that honours
    /// <see cref="AppSettings.OverwriteFiles"/>. The reservation in
    /// <see cref="ReserveOutputPath"/> only checked at its own moment; an
    /// external actor may create the file while the resize/encode runs. With
    /// OverwriteFiles=false that file must survive: the move fails with a
    /// localized per-file error instead of silently replacing it (TOCTOU).
    /// Inside a run the name is already guarded by _reservedOutputs, so the
    /// failure can only come from outside.
    /// </summary>
    private void MoveIntoPlace(string temp, string destination)
    {
        try
        {
            File.Move(temp, destination, Settings.OverwriteFiles);
        }
        catch (IOException ex) when (!Settings.OverwriteFiles && File.Exists(destination))
        {
            throw new LocalizedMessageException(
                LocalizationService.T("processor.error.output_conflict", ("path", destination)), ex);
        }
    }

    private async Task SaveBitmapAsync(SKBitmap bitmap, string path, string format)
    {
        if (format == "tiff")
        {
            await Task.Run(() => SaveTiff(bitmap, path), Token);
            return;
        }

        if (format == "bmp")
        {
            await Task.Run(() => SaveBmp(bitmap, path), Token);
            return;
        }

        await Task.Run(() =>
        {
            // REL-22: token checks between stages — Task.Run's token only
            // guards the start of the delegate, so a Cancel during a long
            // encode used to run to completion regardless.
            Token.ThrowIfCancellationRequested();
            using var source = format is "jpg" ? FlattenForOpaque(bitmap) : null;
            var bitmapToSave = source ?? bitmap;
            using var image = SKImage.FromBitmap(bitmapToSave);
            using var data = image.Encode(format switch
            {
                "jpg" => SKEncodedImageFormat.Jpeg,
                "png" => SKEncodedImageFormat.Png,
                "webp" => SKEncodedImageFormat.Webp,
                _ => SKEncodedImageFormat.Jpeg,
            }, format == "png" ? 100 : Settings.JpegQuality);

            if (data is null)
                throw new LocalizedMessageException(LocalizationService.T("processor.error.encode",
                    ("format", format.ToUpperInvariant())));
            Token.ThrowIfCancellationRequested();
            var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                    data.SaveTo(stream);
                Token.ThrowIfCancellationRequested();
                MoveIntoPlace(temp, path);
            }
            finally
            {
                TryDelete(temp);
            }
        }, Token);
    }

    private static SKBitmap? FlattenForOpaque(SKBitmap bitmap)
    {
        if (bitmap.AlphaType == SKAlphaType.Opaque) return null;
        var flattened = new SKBitmap(new SKImageInfo(bitmap.Width, bitmap.Height,
            SKColorType.Bgra8888, SKAlphaType.Opaque));
        using var canvas = new SKCanvas(flattened);
        canvas.Clear(SKColors.Black);
        canvas.DrawBitmap(bitmap, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest, SKMipmapMode.None), null);
        return flattened;
    }

    /// <summary>
    /// FUN-27: Skia decodes premultiplied; WPF's <c>Bgra32</c> is straight
    /// alpha. Feeding premul bytes over as Bgra32 darkens every
    /// half-transparent pixel in the saved TIFF. The data is handed to WPF as
    /// <c>Pbgra32</c> (which matches Skia's layout) and converted to
    /// <c>Bgra32</c>, which unpremultiplies correctly.
    /// </summary>
    private static BitmapSource ToStraightAlphaBitmapSource(int width, int height, byte[] pixels, int stride,
        SKAlphaType alphaType)
    {
        var source = BitmapSource.Create(width, height, 96, 96,
            alphaType == SKAlphaType.Premul ? PixelFormats.Pbgra32 : PixelFormats.Bgra32,
            null, pixels, stride);
        source.Freeze();

        if (source.Format == PixelFormats.Bgra32) return source;

        var straight = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        straight.Freeze();
        return straight;
    }

    private void SaveTiff(SKBitmap bitmap, string path)
    {
        Token.ThrowIfCancellationRequested();
        using var converted = bitmap.ColorType == SKColorType.Bgra8888
            ? null
            : bitmap.Copy(SKColorType.Bgra8888);
        var source = converted ?? bitmap;
        var width = source.Width;
        var height = source.Height;
        var stride = source.RowBytes;
        // FUN-23: keep the pixel buffer inside int range (a budgeted image
        // is ≤ 800 MB, but guard the arithmetic itself).
        var byteCount = (long)stride * height;
        if (byteCount > int.MaxValue)
            throw new LocalizedMessageException(LocalizationService.T("processor.error.too_large",
                ("width", width), ("height", height)));
        var pixels = new byte[(int)byteCount];
        Marshal.Copy(source.GetPixels(), pixels, 0, pixels.Length);

        Token.ThrowIfCancellationRequested();
        var bitmapSource = ToStraightAlphaBitmapSource(width, height, pixels, stride, source.AlphaType);

        var encoder = new TiffBitmapEncoder { Compression = TiffCompressOption.Zip };
        encoder.Frames.Add(BitmapFrame.Create(bitmapSource));

        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            Token.ThrowIfCancellationRequested();
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                encoder.Save(stream);
            Token.ThrowIfCancellationRequested();
            MoveIntoPlace(temp, path);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    private void SaveBmp(SKBitmap bitmap, string path)
    {
        Token.ThrowIfCancellationRequested();
        using var flattened = FlattenForOpaque(bitmap);
        var source = flattened ?? bitmap;
        var width = source.Width;
        var height = source.Height;
        var stride = source.RowBytes;
        // FUN-23: keep the pixel buffer inside int range.
        var byteCount = (long)stride * height;
        if (byteCount > int.MaxValue)
            throw new LocalizedMessageException(LocalizationService.T("processor.error.too_large",
                ("width", width), ("height", height)));
        var pixels = new byte[(int)byteCount];
        Marshal.Copy(source.GetPixels(), pixels, 0, pixels.Length);

        Token.ThrowIfCancellationRequested();
        var bitmapSource = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null,
            pixels, stride);
        bitmapSource.Freeze();

        var encoder = new BmpBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmapSource));

        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            Token.ThrowIfCancellationRequested();
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                encoder.Save(stream);
            Token.ThrowIfCancellationRequested();
            MoveIntoPlace(temp, path);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    private static SKBitmap DecodeOriented(string file)
    {
        SKBitmap? bitmap = null;
        var origin = SKEncodedOrigin.TopLeft;
        var originKnown = false;
        // IMG-05: header dimensions recorded by the codec path, so the
        // fallback decoders can be guarded without reading the file twice.
        (int Width, int Height)? headerSize = null;

        try
        {
            using var data = SKData.Create(file);
            using var codec = SKCodec.Create(data);
            if (codec is not null)
            {
                origin = codec.EncodedOrigin;
                originKnown = true;
                headerSize = (codec.Info.Width, codec.Info.Height);
                var info = new SKImageInfo(codec.Info.Width, codec.Info.Height,
                    SKColorType.Bgra8888, SKAlphaType.Premul);
                if ((long)info.Width * info.Height > MaxPixels)
                    throw new LocalizedMessageException(LocalizationService.T("processor.error.too_large",
                        ("width", info.Width), ("height", info.Height)));
                var candidate = new SKBitmap(info);
                var result = codec.GetPixels(info, candidate.GetPixels());
                if (result == SKCodecResult.Success)
                    bitmap = candidate;
                else
                    candidate.Dispose();
            }
        }
        catch (LocalizedMessageException)
        {
            // REL-19: the MaxPixels guard must fail closed — rethrow instead
            // of falling through to a full decode of an over-budget image.
            throw;
        }
        catch (Exception ex)
        {
            LogService.Error($"SkiaSharp codec failed for {file}", ex);
        }

        if (bitmap is null)
        {
            // IMG-05: the fallback decoders used to allocate their full
            // buffers first and only then check MaxPixels — decide from the
            // header (codec header when known, else a cheap re-read) before
            // any decoder touches a pixel.
            var probe = headerSize is { } known
                ? known
                : TryReadImageSize(file);
            if (probe is { } size && (long)size.Width * size.Height > MaxPixels)
                throw new LocalizedMessageException(LocalizationService.T("processor.error.too_large",
                    ("width", size.Width), ("height", size.Height)));

            // FUN-26: SKBitmap.Decode ignores EXIF (it re-uses the codec
            // above, whose origin we already know); only the pure WPF
            // fallback needs its orientation read from the metadata.
            try { bitmap = SKBitmap.Decode(file); }
            catch (Exception ex) { LogService.Error($"SKBitmap.Decode failed for {file}", ex); }

            if (bitmap is null)
            {
                var wpf = DecodeWithWpf(file);
                bitmap = wpf?.Bitmap;
                if (!originKnown)
                    origin = wpf?.Origin ?? SKEncodedOrigin.TopLeft;
            }

            if (bitmap is null)
                throw new LocalizedMessageException(LocalizationService.T("processor.error.decode"));

            if ((long)bitmap.Width * bitmap.Height > MaxPixels)
            {
                var width = bitmap.Width;
                var height = bitmap.Height;
                bitmap.Dispose();
                throw new LocalizedMessageException(LocalizationService.T("processor.error.too_large",
                    ("width", width), ("height", height)));
            }
        }

        return ApplyOrientation(bitmap, origin);
    }

    internal static SKBitmap ApplyOrientation(SKBitmap bitmap, SKEncodedOrigin origin)
    {
        if (origin == SKEncodedOrigin.TopLeft) return bitmap;

        var swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
            or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var width = swap ? bitmap.Height : bitmap.Width;
        var height = swap ? bitmap.Width : bitmap.Height;

        var result = new SKBitmap(new SKImageInfo(width, height,
            SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(result);
        canvas.Clear(SKColors.Transparent);

        var matrix = origin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, bitmap.Width, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, bitmap.Width, 0, -1, bitmap.Height, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, bitmap.Height, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, bitmap.Height, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, bitmap.Height, -1, 0, bitmap.Width, 0, 0, 1),
            SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, bitmap.Width, 0, 0, 1),
            _ => SKMatrix.Identity,
        };

        canvas.SetMatrix(matrix);
        canvas.DrawBitmap(bitmap, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest, SKMipmapMode.None), null);
        bitmap.Dispose();
        return result;
    }

    private static (SKBitmap Bitmap, SKEncodedOrigin Origin)? DecodeWithWpf(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            // IMG-05: BitmapCacheOption.None keeps the frame lazy (pixels are
            // decoded on demand from the still-open stream), so the MaxPixels
            // decision below runs before WPF allocates a full pixel buffer —
            // OnLoad decoded everything during Create, up to many GB.
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.None);
            var frame = decoder.Frames[0];
            // FUN-26: the WPF fallback used to drop the EXIF orientation,
            // leaving such photos in their raw (rotated) pixel layout.
            var origin = ReadWpfOrientation(frame);
            var width = frame.PixelWidth;
            var height = frame.PixelHeight;
            // IMG-05: guard from the header — before FormatConvertedBitmap,
            // before CopyPixels, before any byte[] exists.
            if ((long)width * height > MaxPixels)
                throw new LocalizedMessageException(LocalizationService.T("processor.error.too_large",
                    ("width", width), ("height", height)));

            // IMG-05: stride * height was an int multiplication that wrapped
            // negative above ~536 MP; OverflowException was then swallowed by
            // the catch below and reported as a plain "Cannot decode".
            long byteCount;
            try
            {
                checked
                {
                    var strideLong = (long)width * 4;
                    byteCount = strideLong * height;
                }
            }
            catch (OverflowException)
            {
                byteCount = long.MaxValue;
            }

            if (byteCount > int.MaxValue)
                throw new LocalizedMessageException(LocalizationService.T("processor.error.too_large",
                    ("width", width), ("height", height)));

            var stride = width * 4;
            var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            var pixels = new byte[(int)byteCount];
            converted.CopyPixels(pixels, stride, 0);

            var bitmap = new SKBitmap(new SKImageInfo(width, height,
                SKColorType.Bgra8888, SKAlphaType.Premul));
            Marshal.Copy(pixels, 0, bitmap.GetPixels(), pixels.Length);
            return (bitmap, origin);
        }
        catch (LocalizedMessageException)
        {
            // IMG-05: the MaxPixels rejection must reach the caller instead of
            // being turned into a wrong "Cannot decode the image".
            throw;
        }
        catch (Exception ex)
        {
            LogService.Error($"WPF decoder failed for {file}", ex);
            return null;
        }
    }

    /// <summary>EXIF orientation tag (IFD #274); Skia's enum shares the EXIF numbering 1–8.</summary>
    private static readonly string[] OrientationQueries =
    {
        "/app1/ifd/{ushort=274}",   // JPEG (APP1/EXIF)
        "/ifd/{ushort=274}",        // TIFF
        "/eXIf/{ushort=274}",       // PNG eXIf chunk (best effort)
    };

    private static SKEncodedOrigin ReadWpfOrientation(BitmapFrame frame)
    {
        try
        {
            if (frame.Metadata is BitmapMetadata metadata)
            {
                foreach (var query in OrientationQueries)
                {
                    var raw = metadata.GetQuery(query);
                    var value = raw switch
                    {
                        ushort u => (int)u,
                        int i => i,
                        long l => (int)l,
                        _ => 0,
                    };
                    if (value is >= 1 and <= 8)
                        return (SKEncodedOrigin)value;
                }
            }
        }
        catch (Exception ex)
        {
            // No orientation tag is normal; only a broken query is worth a line.
            LogService.Info($"No readable EXIF orientation tag: {ex.Message}");
        }

        return SKEncodedOrigin.TopLeft;
    }

    /// <param name="source">
    /// Already-decoded, orientation-applied source. Passing it in avoids a
    /// second full decode of the input (PERF-07); it is only read, never
    /// disposed here.
    /// </param>
    private async Task<string> RunAiUpscaleAsync(string file, string model, SKBitmap source)
    {
        var executable = Settings.AiExePath;
        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
        {
            // LOC-06: the path goes into FileName so Summary renders
            // "…not found: <path>" instead of nesting the localized text.
            throw new FileNotFoundException(
                LocalizationService.T("processor.realesrgan_missing", ("path", executable)),
                executable);
        }

        // SEC-16: deep-verify the pinned upscaler once per session, right
        // before its first launch — the pin used to be checked only by an
        // explicit Verify/Download, leaving a window in which the file under
        // the tools folder could be swapped (AI-03: a custom executable
        // outside the tools dir is never hashed against the pin).
        AiLaunchGuard.EnsureVerified(executable);

        var tempDir = Path.Combine(Path.GetTempPath(), "walllift_ai_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            // Always feed an oriented PNG to the external tool; this keeps
            // EXIF-rotated photos correct and avoids format support differences.
            var inputForAi = Path.Combine(tempDir, "input.png");
            using (var image = SKImage.FromBitmap(source))
            using (var data = image.Encode(SKEncodedImageFormat.Png, 100)
                              ?? throw new LocalizedMessageException(LocalizationService.T("processor.error.ai_input")))
            using (var stream = new FileStream(inputForAi, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                data.SaveTo(stream);
            }

            var outputFromAi = Path.Combine(tempDir, "ai_output.png");
            var attempts = BuildAiAttempts();
            var stdout = "";
            var stderr = "";
            var commandLine = "";

            foreach (var attempt in attempts)
            {
                Token.ThrowIfCancellationRequested();
                TryDelete(outputFromAi);

                // Log EVERY attempt, not only fallbacks: the 2026-12-09
                // machine freeze left no trace of the gpu/tile the process
                // was started with (the log just stopped mid-verification).
                LogService.Info($"AI upscale start: gpu={attempt.Gpu}, tile={attempt.Tile}, " +
                    $"threads={attempt.Threads}, model={model}");

                var result = await TryRunAiProcessAsync(executable, inputForAi, outputFromAi,
                    model, attempt.Gpu, attempt.Tile, attempt.Threads);
                stdout = result.Stdout;
                stderr = result.Stderr;
                commandLine = result.Command;

                if (result.Ok)
                {
                    // REL-26: workers update the AI triple under one lock so
                    // a concurrent BuildAiAttempts/SaveSettings can never
                    // observe (or persist) a half-updated mixture.
                    lock (_settingsLock)
                    {
                        if (attempt.Gpu != Settings.AiGpuId ||
                            attempt.Tile != Settings.AiTileSize ||
                            attempt.Threads != Settings.AiThreadConfig)
                        {
                            LogService.Info($"AI fallback: gpu={attempt.Gpu}, tile={attempt.Tile}, threads={attempt.Threads}");
                            Settings.AiGpuId = attempt.Gpu;
                            Settings.AiTileSize = attempt.Tile;
                            Settings.AiThreadConfig = attempt.Threads;
                            PersistAiFallbackSettings();
                        }
                    }

                    var finalOutput = Path.Combine(Path.GetTempPath(),
                        "walllift_ai_result_" + Guid.NewGuid().ToString("N") + ".png");
                    try
                    {
                        // Same volume: a move avoids copying a multi-MB 4x PNG.
                        try
                        {
                            File.Move(outputFromAi, finalOutput, true);
                        }
                        catch (IOException)
                        {
                            File.Copy(outputFromAi, finalOutput, true);
                        }

                        if (Settings.AiCooldownSeconds > 0)
                            await Task.Delay(TimeSpan.FromSeconds(Settings.AiCooldownSeconds), Token);
                    }
                    catch
                    {
                        // REL-23: anything that leaves this method without
                        // returning the file (a cancel during the cooldown
                        // above) must remove the %TEMP% copy — otherwise a
                        // multi-hundred-MB orphan stays forever.
                        TryDelete(finalOutput);
                        throw;
                    }

                    return finalOutput;
                }

                if (!IsGpuRelatedError(stdout + "\n" + stderr))
                    break;
            }

            if (!File.Exists(outputFromAi) || new FileInfo(outputFromAi).Length == 0)
            {
                // IMG-02: the output file is really missing/empty — that is the
                // "did not create an output file" case. LOC-06: the multi-KB
                // cmd/stdout/stderr dump is the *detail* (tooltip/report/log);
                // the summary stays one short line.
                throw new LocalizedMessageException(
                    LocalizationService.T("processor.realesrgan_no_output_short"),
                    new InvalidOperationException(LocalizationService.T("processor.realesrgan_no_output",
                        ("cmd", commandLine), ("stdout", stdout), ("stderr", stderr))));
            }

            // IMG-02: the tool produced a non-empty file yet every attempt
            // failed (exit != 0) — the run failed, not the output.
            throw new LocalizedMessageException(
                LocalizationService.T("processor.realesrgan_failed_short"),
                new InvalidOperationException(LocalizationService.T("processor.realesrgan_failed",
                    ("cmd", commandLine), ("stdout", stdout), ("stderr", stderr))));
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    /// <summary>
    /// Persist working AI fallback parameters so the next run starts with
    /// them instead of repeating the failing configuration (REL-11).
    /// </summary>
    private void PersistAiFallbackSettings()
    {
        // REG-06: the user opted out of "Save last settings" — a fallback
        // during a run must not silently rewrite the processing keys.
        if (!Settings.SaveSettings)
        {
            LogService.Info("AI fallback parameters not persisted: saving settings is disabled");
            return;
        }

        try
        {
            SettingsStorage.SaveSettings(Settings, saveProcessing: true);
        }
        catch (Exception ex)
        {
            LogService.Error("Failed to persist AI fallback parameters", ex);
        }
    }

    private List<AiAttempt> BuildAiAttempts()
    {
        var attempts = new List<AiAttempt>();
        void Add(int gpu, int tile, string threads)
        {
            if (!attempts.Any(a => a.Gpu == gpu && a.Tile == tile && a.Threads == threads))
                attempts.Add(new AiAttempt(gpu, tile, threads));
        }

        // REL-26: snapshot the triple under the same lock the writers use.
        int configuredGpu;
        int configuredTile;
        string configuredThreads;
        lock (_settingsLock)
        {
            configuredGpu = Settings.AiGpuId;
            configuredTile = Settings.AiTileSize;
            configuredThreads = Settings.AiThreadConfig;
        }

        var gpus = GpuService.GetOptions();
        var selected = GpuService.Resolve(configuredGpu);
        var preferred = gpus.FirstOrDefault(g => !g.IsIntegrated);

        if (selected.IsIntegrated && preferred is not null && preferred.Index != selected.Index)
        {
            // Integrated GPUs often fail with vkAllocateMemory; start with the
            // discrete adapter and a conservative tile.
            Add(preferred.Index, Math.Min(configuredTile, 128), "1:1:1");
            Add(preferred.Index, 64, "1:1:1");
            Add(selected.Index, Math.Min(configuredTile, 64), "1:1:1");
            return attempts;
        }

        Add(configuredGpu, configuredTile, configuredThreads);
        if (configuredGpu != 0)
        {
            Add(0, Math.Min(configuredTile, 128), "1:1:1");
            Add(0, 64, "1:1:1");
        }
        Add(configuredGpu, Math.Min(configuredTile, 128), "1:1:1");
        Add(configuredGpu, 64, "1:1:1");
        return attempts;
    }

    private static bool IsGpuRelatedError(string text)
    {
        return text.Contains("vkAllocateMemory", StringComparison.OrdinalIgnoreCase)
               || text.Contains("vulkan", StringComparison.OrdinalIgnoreCase)
               || text.Contains("out of memory", StringComparison.OrdinalIgnoreCase)
               || text.Contains("gpu", StringComparison.OrdinalIgnoreCase);
    }

    private async Task<(bool Ok, string Stdout, string Stderr, string Command)> TryRunAiProcessAsync(
        string executable, string inputForAi, string outputFromAi, string model,
        int gpuId, int tileSize, string threads)
    {
        var psi = new ProcessStartInfo(executable)
        {
            WorkingDirectory = Path.GetDirectoryName(executable) ?? Path.GetTempPath(),
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(inputForAi);
        psi.ArgumentList.Add("-o");
        psi.ArgumentList.Add(outputFromAi);
        psi.ArgumentList.Add("-n");
        psi.ArgumentList.Add(model);
        psi.ArgumentList.Add("-s");
        psi.ArgumentList.Add(Settings.AiScale.ToString(System.Globalization.CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("png");
        psi.ArgumentList.Add("-g");
        psi.ArgumentList.Add(gpuId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("-t");
        psi.ArgumentList.Add(tileSize.ToString(System.Globalization.CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("-j");
        psi.ArgumentList.Add(threads);

        var commandLine = executable + " " + string.Join(" ", psi.ArgumentList.Select(Quote));
        ProcessErrorMode.SuppressDialogs();
        using var process = Process.Start(psi)
            ?? throw new LocalizedMessageException(LocalizationService.T("processor.error.ai_start"));
        var stdoutTask = process.StandardOutput.ReadToEndAsync(Token);
        var stderrTask = process.StandardError.ReadToEndAsync(Token);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(AiTimeout);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }

            // REL-24: observe the reader tasks of the killed process so the
            // abandoned ReadToEndAsync cannot raise an unobserved exception.
            // IMG-07: ...but with a bound — a descendant that survived the
            // tree kill and inherited the pipe would hang this worker (and the
            // whole run at MaxWorkers=1) forever.
            await DrainAfterKillAsync(stdoutTask, stderrTask, DrainTimeout, Token);

            // AI-04: a real user cancel must stay a cancel (the file is
            // dropped on purpose), while the 5-minute timeout is an error —
            // it falls back to a standard resize instead of losing the file.
            if (Token.IsCancellationRequested)
                throw new OperationCanceledException(Token);

            throw new LocalizedMessageException(LocalizationService.T(
                "processor.error.ai_timeout", ("minutes", AiTimeoutMinutes)));
        }

        // IMG-07: the tool exited, but a surviving descendant may still hold
        // the write end of its pipes — never await those readers unbounded.
        var (stdout, stderr) = await ReadPipesAsync(stdoutTask, stderrTask, DrainTimeout, Token);
        if (Token.IsCancellationRequested)
            throw new OperationCanceledException(Token);

        var ok = process.ExitCode == 0 && File.Exists(outputFromAi) &&
                 new FileInfo(outputFromAi).Length > 0;
        return (ok, stdout, stderr, commandLine);
    }

    /// <summary>
    /// IMG-07: time-boxed drain of the pipe readers of a killed process (shared
    /// with <see cref="StyleAnalyzer"/>). The readers are always left observed
    /// (REL-24) even when the drain times out and the tasks are abandoned.
    /// </summary>
    internal static async Task DrainAfterKillAsync(
        Task stdoutTask, Task stderrTask, TimeSpan timeout, CancellationToken token)
    {
        var drain = Task.WhenAll(stdoutTask, stderrTask);
        try
        {
            await drain.WaitAsync(timeout, token);
        }
        catch (TimeoutException)
        {
            LogService.Warning(
                $"Pipe readers still pending {timeout.TotalSeconds:0.#}s after the process was killed; abandoning them (IMG-07)");
            ObserveLater(drain);
        }
        catch (OperationCanceledException)
        {
            // A user cancel abandons the readers too; keep them observed.
            ObserveLater(drain);
        }
        catch (Exception ex)
        {
            // A broken pipe is expected after a kill — the await observed it.
            LogService.Warning("Pipe reader drain failed: " + ex.Message);
        }
    }

    /// <summary>
    /// IMG-07: bounded await of both pipe readers of a process that already
    /// exited (shared with <see cref="StyleAnalyzer"/>). Returns empty strings
    /// when a surviving descendant keeps the pipe open past
    /// <paramref name="timeout"/> — stdout/stderr are only diagnostics, and
    /// the caller still has the exit code and the output file to judge the run.
    /// </summary>
    internal static async Task<(string Stdout, string Stderr)> ReadPipesAsync(
        Task<string> stdoutTask, Task<string> stderrTask, TimeSpan timeout, CancellationToken token)
    {
        var both = Task.WhenAll(stdoutTask, stderrTask);
        try
        {
            await both.WaitAsync(timeout, token);
            return (stdoutTask.Result, stderrTask.Result);
        }
        catch (TimeoutException)
        {
            LogService.Warning(
                $"Pipe readers still pending {timeout.TotalSeconds:0.#}s after the process exited; abandoning them (IMG-07)");
            ObserveLater(both);
            return ("", "");
        }
        catch (OperationCanceledException)
        {
            ObserveLater(both);
            throw;
        }
    }

    /// <summary>IMG-07: attach a continuation that touches
    /// <see cref="Task.Exception"/> so an abandoned reader task can never
    /// surface as an unobserved task exception.</summary>
    internal static void ObserveLater(Task task)
        => task.ContinueWith(
            static abandoned => _ = abandoned.Exception,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

    private readonly record struct AiAttempt(int Gpu, int Tile, string Threads);

    private static string Quote(string value) => value.Contains(' ') ? "\"" + value + "\"" : value;

    private void Finish(bool cancelled, int errorsCount)
    {
        Finished?.Invoke(cancelled, errorsCount, ResultDir);
    }

    /// <summary>
    /// REL-25: every run allocates a <see cref="CancellationTokenSource"/>
    /// and a <see cref="ManualResetEventSlim"/> (whose <c>Wait</c> holds a
    /// kernel handle) — release them when the owning progress window closes,
    /// otherwise a series of runs leaks handles.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        // Wake a paused worker first so it can observe the cancellation and
        // exit before the primitives go away.
        try { _pauseEvent.Set(); } catch (ObjectDisposedException) { }
        try { _cts.Cancel(); } catch (ObjectDisposedException) { }
        try { _pauseEvent.Dispose(); } catch { }
        try { _cts.Dispose(); } catch { }
        GC.SuppressFinalize(this);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { }
    }
}
