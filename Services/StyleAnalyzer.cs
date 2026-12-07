using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace WallLift.Services;

/// <summary>
/// Chooses a Real-ESRGAN model for an image. When the optional CLIP helper is
/// installed, it is called as a separate process; otherwise a conservative
/// filename fallback is used.
/// </summary>
public sealed class StyleAnalyzer
{
    /// <summary>AI-04: minutes a single helper run may take.</summary>
    internal const int StyleTimeoutMinutes = 3;

    /// <summary>
    /// IMG-07: bound for awaiting the redirected pipe readers after the
    /// helper was killed (see ImageProcessor.DrainAfterKillAsync) — a
    /// descendant that inherited the pipe must not hang the style stage.
    /// </summary>
    internal TimeSpan DrainTimeout { get; set; } = TimeSpan.FromSeconds(15);

    private readonly ConcurrentDictionary<string, string> _cache = new(StringComparer.OrdinalIgnoreCase);
    private int _helperFailed;
    private int _reportedUnavailable;

    /// <summary>
    /// AI-06: raised when analysis falls back to the filename heuristic —
    /// (image path, localized summary, raw detail). The "helper unavailable"
    /// state is reported only once per batch; per-file failures always warn.
    /// </summary>
    public Action<string, string, string?>? WarningSink { get; set; }

    public async Task<string> ChooseModelAsync(string imagePath, string fallbackModel, CancellationToken token)
    {
        if (_cache.TryGetValue(imagePath, out var cached)) return cached;

        string model;
        try
        {
            model = await DetectModelAsync(imagePath, fallbackModel, token);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogService.Error("Style analysis failed; using filename fallback", ex);
            var unavailable = Volatile.Read(ref _helperFailed) != 0;
            if (!unavailable || Interlocked.Exchange(ref _reportedUnavailable, 1) == 0)
                WarningSink?.Invoke(imagePath, ErrorLocalizer.Summary(ex), ErrorLocalizer.TechnicalDetails(ex));
            model = ChooseModelByFilename(imagePath, fallbackModel);
        }

        _cache[imagePath] = model;
        return model;
    }

    private async Task<string> DetectModelAsync(string imagePath, string fallbackModel, CancellationToken token)
    {
        if (Volatile.Read(ref _helperFailed) != 0)
        {
            // IMG-01: this is a helper-level problem (start failure/timeout
            // earlier in the batch). Flagging it here makes the
            // once-per-batch guard in ChooseModelAsync apply, so the remaining
            // files do not each produce a warning line.
            Interlocked.Exchange(ref _helperFailed, 1);
            throw new LocalizedMessageException(LocalizationService.T("processor.style_unavailable"));
        }

        if (!AiAssetsService.IsClipModelAvailable() || !AiAssetsService.IsStyleAnalyzerAvailable())
        {
            // IMG-01: missing CLIP/style assets fail for *every* file of the
            // batch — disable the helper up-front and report one concrete
            // localized reason instead of a per-file "Unexpected error".
            Interlocked.Exchange(ref _helperFailed, 1);
            throw new LocalizedMessageException(LocalizationService.T("processor.style_unavailable"));
        }

        // SEC-16: verify the pinned helper once per session immediately
        // before the first Process.Start. The pipeline gate in
        // ImageProcessor blocks a swapped binary for a whole batch; this
        // second line covers direct helper launches, still hashes before
        // every first launch of the session, and only logs a mismatch
        // here so an installed helper keeps its established fallback
        // behaviour.
        AiLaunchGuard.VerifyAndLog(AiAssetsService.StyleAnalyzerExe);

        var outputPath = Path.Combine(Path.GetTempPath(), "walllift_style_" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var psi = new ProcessStartInfo(AiAssetsService.StyleAnalyzerExe)
            {
                WorkingDirectory = AiAssetsService.StyleAnalyzerDir,
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("--image");
            psi.ArgumentList.Add(imagePath);
            psi.ArgumentList.Add("--model-dir");
            psi.ArgumentList.Add(AiAssetsService.ClipModelDir);
            psi.ArgumentList.Add("--fallback-model");
            psi.ArgumentList.Add(fallbackModel);
            psi.ArgumentList.Add("--output");
            psi.ArgumentList.Add(outputPath);
            psi.ArgumentList.Add("--headless");

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeoutCts.CancelAfter(TimeSpan.FromMinutes(StyleTimeoutMinutes));

            Process? process;
            try
            {
                process = Process.Start(psi);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // IMG-01: a launch failure (missing/corrupt helper binary) is
                // a helper-level problem — it fails for every remaining file,
                // so it disables the helper and reports one localized reason.
                Interlocked.Exchange(ref _helperFailed, 1);
                throw new LocalizedMessageException(
                    LocalizationService.T("processor.style_unavailable"), ex);
            }

            if (process is null)
            {
                // AI-06: a launch failure is a helper-level problem — it will
                // fail for every remaining file, so it disables the helper.
                Interlocked.Exchange(ref _helperFailed, 1);
                throw new LocalizedMessageException(
                    LocalizationService.T("processor.style_unavailable"),
                    new InvalidOperationException("Failed to start the style analyzer helper."));
            }

            using (process)
            {
                var stdoutTask = process.StandardOutput.ReadToEndAsync(token);
                var stderrTask = process.StandardError.ReadToEndAsync(token);

                try
                {
                    await process.WaitForExitAsync(timeoutCts.Token);
                }
                catch (OperationCanceledException)
                {
                    try { process.Kill(entireProcessTree: true); } catch { }

                    // REL-24: observe the reader tasks of the killed process.
                    // IMG-07: time-boxed — a descendant that survived the kill
                    // with the inherited pipe must not hang this helper.
                    await ImageProcessor.DrainAfterKillAsync(
                        stdoutTask, stderrTask, DrainTimeout, token);

                    // AI-04: a real cancel stays a cancel; the 3-minute timeout
                    // means the helper hung. Treat it as a helper failure (so
                    // the next files do not each wait 3 minutes) and let the
                    // caller fall back to the filename heuristic for this file.
                    if (token.IsCancellationRequested)
                        throw new OperationCanceledException(token);

                    Interlocked.Exchange(ref _helperFailed, 1);
                    throw new LocalizedMessageException(LocalizationService.T(
                        "processor.style_timeout", ("minutes", StyleTimeoutMinutes)));
                }

                // IMG-07: bounded — a descendant that inherited the helper's
                // pipe may keep it open long after the helper itself exited.
                var (stdout, stderr) = await ImageProcessor.ReadPipesAsync(
                    stdoutTask, stderrTask, DrainTimeout, token);
                if (process.ExitCode != 0)
                {
                    // AI-06: a non-zero exit is usually one bad image — fall
                    // back for *this* file only, never for the whole batch.
                    throw new InvalidOperationException(string.IsNullOrWhiteSpace(stderr) ? stdout : stderr);
                }
            }

            if (!File.Exists(outputPath))
            {
                // AI-06: same as above — one missing output must not disable
                // the analysis for every following file.
                throw new FileNotFoundException("Style analyzer helper did not create its output file.", outputPath);
            }

            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(outputPath, token));
            if (document.RootElement.TryGetProperty("model", out var modelElement))
            {
                var model = modelElement.GetString();
                if (!string.IsNullOrWhiteSpace(model)) return model;
            }

            return fallbackModel;
        }
        finally
        {
            try { if (File.Exists(outputPath)) File.Delete(outputPath); } catch { }
        }
    }

    private static string ChooseModelByFilename(string imagePath, string fallbackModel)
    {
        var name = Path.GetFileName(imagePath).ToLowerInvariant();
        string[] animeWords =
        {
            "anime", "manga", "chibi", "waifu", "girl", "art", "illustration", "drawing",
        };
        return animeWords.Any(word => name.Contains(word, StringComparison.Ordinal))
            ? "realesrgan-x4plus-anime"
            : fallbackModel;
    }
}
