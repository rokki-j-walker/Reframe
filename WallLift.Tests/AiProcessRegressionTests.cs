using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using SkiaSharp;
using WallLift.Models;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// IMG-02: the two failure summaries of the AI stage were swapped relative to
/// their conditions (an existing non-empty output reported "did not create
/// an output file", a missing one reported "failed").
/// IMG-07: the pipe readers must never be awaited without a bound — a stub
/// whose descendant inherits the redirected pipe used to hang the worker for
/// the whole run (forever at MaxWorkers=1).
/// </summary>
[Collection(LocalizationCollection.Name)]
public class AiProcessRegressionTests : IDisposable
{
    private readonly string _root;

    public AiProcessRegressionTests()
    {
        LocalizationService.Load("en");
        _root = Path.Combine(Path.GetTempPath(), "walllift_img0207_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        LocalizationService.Load("en");
        try { Directory.Delete(_root, true); } catch { }
    }

    // ---------------------------------------------------------------- IMG-02

    [Fact]
    public async Task OutputExistsButExitCodeFails_ReportsFailed()
    {
        DeleteMarker("no_output.marker");
        DeleteMarker("holder.marker");
        DeleteMarker("hang.marker");

        var (processor, fallbacks, _) = await RunOnceAsync(p => p.DrainTimeout = TimeSpan.FromSeconds(2));

        var diagnostic = $"errors={processor.Stats.ErrorCount} fallbacks={string.Join(" | ", fallbacks)}";
        Assert.True(processor.Stats.ErrorCount == 0, diagnostic);
        Assert.True(processor.Stats.ProcessedCount == 1, diagnostic);
        var reason = Assert.Single(fallbacks).Reason;
        Assert.Equal(LocalizationService.T("processor.realesrgan_failed_short"), reason);
        Assert.NotEqual(LocalizationService.T("processor.realesrgan_no_output_short"), reason);
        // cmd/stdout/stderr stay in the detail.
        Assert.Contains("CMD:", Assert.Single(fallbacks).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NoOutputFile_ReportsDidNotCreate()
    {
        WriteMarker("no_output.marker");
        DeleteMarker("holder.marker");
        DeleteMarker("hang.marker");

        var (processor, fallbacks, _) = await RunOnceAsync(p => p.DrainTimeout = TimeSpan.FromSeconds(2));

        var diagnostic = $"errors={processor.Stats.ErrorCount} fallbacks={string.Join(" | ", fallbacks)}";
        Assert.True(processor.Stats.ErrorCount == 0, diagnostic);
        Assert.True(processor.Stats.ProcessedCount == 1, diagnostic);
        var reason = Assert.Single(fallbacks).Reason;
        Assert.Equal(LocalizationService.T("processor.realesrgan_no_output_short"), reason);
        Assert.NotEqual(LocalizationService.T("processor.realesrgan_failed_short"), reason);
    }

    // ---------------------------------------------------------------- IMG-07

    [Fact]
    public async Task DescendantHoldingThePipeAfterExit_DoesNotHangTheWorker()
    {
        DeleteMarker("no_output.marker");
        DeleteMarker("hang.marker");
        WriteMarker("holder.marker");

        var (processor, fallbacks, elapsed) = await RunOnceAsync(p => p.DrainTimeout = TimeSpan.FromSeconds(1));

        Assert.True(elapsed < TimeSpan.FromSeconds(15),
            $"the worker hung on the pipe readers for {elapsed.TotalSeconds:0.#}s (IMG-07)");
        var diagnostic = $"errors={processor.Stats.ErrorCount} processed={processor.Stats.ProcessedCount}";
        Assert.True(processor.Stats.ErrorCount == 0, diagnostic);
        Assert.True(processor.Stats.ProcessedCount == 1, diagnostic);
        Assert.Single(fallbacks);
    }

    [Fact]
    public async Task KilledRun_WithPipeHoldingDescendant_FallsBackToStandardResize()
    {
        DeleteMarker("no_output.marker");
        DeleteMarker("holder.marker");
        WriteMarker("hang.marker");

        var (processor, fallbacks, elapsed) = await RunOnceAsync(p =>
        {
            // Reach the kill branch without waiting five minutes; the drain
            // after the kill is bounded by DrainTimeout.
            p.AiTimeout = TimeSpan.FromSeconds(3);
            p.DrainTimeout = TimeSpan.FromSeconds(1);
        });

        Assert.True(elapsed < TimeSpan.FromSeconds(15),
            $"the worker hung after the kill for {elapsed.TotalSeconds:0.#}s (IMG-07)");
        var diagnostic = $"errors={processor.Stats.ErrorCount} processed={processor.Stats.ProcessedCount} " +
                         $"warnings=[{string.Join(" | ", processor.Warnings)}]";
        // The file must not be lost: it falls back to the standard resize.
        Assert.True(processor.Stats.ErrorCount == 0, diagnostic);
        Assert.True(processor.Stats.ProcessedCount == 1, diagnostic);
        Assert.Single(fallbacks);
        Assert.True(File.Exists(Path.Combine(processor.ResultDir, "image.png")),
            "the fallback output is missing");
    }

    // ---------------------------------------------------------------- helpers

    private async Task<(ImageProcessor Processor, List<(string Reason, string Detail)> Fallbacks, TimeSpan Elapsed)>
        RunOnceAsync(Action<ImageProcessor> configure)
    {
        var root = Path.Combine(_root, "run_" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "source");
        Directory.CreateDirectory(source);
        WritePng(Path.Combine(source, "image.png"), 64, 48);

        var settings = new AppSettings
        {
            MinWidth = 128,
            MinHeight = 96,
            OutputFormat = "png",
            OutputFolderName = "_img0207_out",
            OutputBaseDir = root,
            KeepOriginalIfNoResize = false,
            UseThreads = false,
            UseAi = true,
            AiExePath = StubExe.Value,
            AiModel = "realesrgan-x4plus",
            AiScale = 4,
            AiGpuId = 0,
            AiTileSize = 128,
            AiThreadConfig = "1:1:1",
            AiCooldownSeconds = 0,
            AutoStyleAnalysis = false,
        };

        var fallbacks = new List<(string Reason, string Detail)>();
        var processor = new ImageProcessor(source, settings);
        processor.AiFallback += (_, reason, detail) => fallbacks.Add((reason, detail));
        configure(processor);

        var stopwatch = Stopwatch.StartNew();
        var run = processor.RunAsync();
        // IMG-07: never let a hanging run block the suite silently.
        var finished = await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(15)));
        if (finished != run)
        {
            processor.Cancel();
            await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(10)));
            _ = run.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.ExecuteSynchronously);
            Assert.Fail("RunAsync did not finish within 15 s — the worker hung on the pipe readers (IMG-07).");
        }

        await run;
        stopwatch.Stop();
        return (processor, fallbacks, stopwatch.Elapsed);
    }

    private void WriteMarker(string name) => File.WriteAllText(Path.Combine(StubDir, name), "1");

    private void DeleteMarker(string name)
    {
        try { File.Delete(Path.Combine(StubDir, name)); } catch { }
    }

    private static string StubDir => Path.GetDirectoryName(StubExe.Value)!;

    private static readonly Lazy<string> StubExe = new(() =>
    {
        var dir = Path.Combine(Path.GetTempPath(), "walllift_img_stub_" + Guid.NewGuid().ToString("N"));
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { Directory.Delete(dir, true); } catch { }
        };
        return StubExeBuilder.Build(dir, "regression-ai-stub", AiStubProgram);
    });

    private static void WritePng(string path, int width, int height)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height));
        using (var canvas = new SKCanvas(bitmap))
            canvas.Clear(SKColors.SeaGreen);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100)!;
        using var stream = File.Create(path);
        data.SaveTo(stream);
    }

    /// <summary>
    /// Modes are selected by marker files next to the exe (one test class per
    /// folder, so the markers never collide):
    /// - default:            writes a non-empty -o file, exits 1 (IMG-02 case A)
    /// - no_output.marker:   exits 1 without touching -o (IMG-02 case B)
    /// - holder.marker:      spawns a pipe-holding descendant, then exits 1
    /// - hang.marker:        spawns a pipe-holding descendant, never exits
    /// The descendant chain (--middle → --leaf) is what keeps the redirected
    /// pipe open after the parent is gone/killed.
    /// </summary>
    private const string AiStubProgram = """
        using System;
        using System.Diagnostics;
        using System.IO;
        using System.Threading;

        internal static class Program
        {
            private static int Main(string[] args)
            {
                // Intermediate: spawn the leaf (which inherits our stdout) and
                // exit at once, so our PID is free by kill time while the leaf
                // keeps the pipe open.
                if (HasFlag(args, "--middle"))
                {
                    var child = new ProcessStartInfo(Environment.ProcessPath!)
                    { UseShellExecute = false };
                    child.ArgumentList.Add("--leaf");
                    Process.Start(child)?.Dispose();
                    return 0;
                }

                // Leaf: holds the inherited stdout pipe for a while.
                if (HasFlag(args, "--leaf"))
                {
                    Thread.Sleep(15000);
                    return 0;
                }

                var dir = AppContext.BaseDirectory;
                string output = null;
                for (var i = 0; i < args.Length - 1; i++)
                    if (args[i] == "-o") output = args[i + 1];

                if (File.Exists(Path.Combine(dir, "holder.marker")) ||
                    File.Exists(Path.Combine(dir, "hang.marker")))
                {
                    var child = new ProcessStartInfo(Environment.ProcessPath!)
                    { UseShellExecute = false };
                    child.ArgumentList.Add("--middle");
                    Process.Start(child)?.Dispose();
                }

                // IMG-07: never exit — the AI timeout kills this process, but
                // the already-orphaned leaf still holds the pipe.
                if (File.Exists(Path.Combine(dir, "hang.marker")))
                {
                    Thread.Sleep(Timeout.Infinite);
                }

                if (!File.Exists(Path.Combine(dir, "no_output.marker")) && output != null)
                    File.WriteAllBytes(output, new byte[] { 1, 2, 3, 4 });

                return 1;
            }

            private static bool HasFlag(string[] args, string flag)
            {
                foreach (var arg in args)
                    if (arg == flag) return true;
                return false;
            }
        }
        """;
}
