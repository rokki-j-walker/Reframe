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

    private readonly ConcurrentDictionary<string, string> _cache = new(StringComparer.OrdinalIgnoreCase);
    private int _helperFailed;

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
            model = ChooseModelByFilename(imagePath, fallbackModel);
        }

        _cache[imagePath] = model;
        return model;
    }

    private async Task<string> DetectModelAsync(string imagePath, string fallbackModel, CancellationToken token)
    {
        if (Volatile.Read(ref _helperFailed) != 0)
            throw new InvalidOperationException("Style analyzer helper is unavailable.");
        if (!AiAssetsService.IsClipModelAvailable() || !AiAssetsService.IsStyleAnalyzerAvailable())
            throw new InvalidOperationException("Style analyzer helper or CLIP model is not available.");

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

            using var process = Process.Start(psi)
                ?? throw new InvalidOperationException("Failed to start the style analyzer helper.");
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
                try { await Task.WhenAll(stdoutTask, stderrTask); } catch { }

                // AI-04: a real cancel stays a cancel; the 3-minute timeout
                // means the helper hung. Treat it as a helper failure (so the
                // next files do not each wait 3 minutes) and let the caller
                // fall back to the filename heuristic for this file.
                if (token.IsCancellationRequested)
                    throw new OperationCanceledException(token);

                Interlocked.Exchange(ref _helperFailed, 1);
                throw new TimeoutException(
                    $"Style analyzer helper timed out after {StyleTimeoutMinutes} minutes.");
            }

            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            if (process.ExitCode != 0)
            {
                Interlocked.Exchange(ref _helperFailed, 1);
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(stderr) ? stdout : stderr);
            }

            if (!File.Exists(outputPath))
            {
                Interlocked.Exchange(ref _helperFailed, 1);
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
