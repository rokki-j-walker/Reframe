using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using SkiaSharp;
using WallLift.Models;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// SEC-16: the pinned AI executables must be deep-verified once per session
/// before their first <c>Process.Start</c>. The pin used to be checked only
/// by an explicit Verify/Download, so the binary in the tools folder could
/// be swapped between that check and the run and would still execute.
///
/// The fail-closed gates live in <c>ImageProcessor</c> (upscaler + style
/// helper for a batch); <c>StyleAnalyzer</c> performs the same session check
/// in log-only mode for direct launches. AI-03 stays intact: a custom build
/// outside the tools dir is never hashed against the default pins.
/// </summary>
[Collection(SandboxCollection.Name)]
public class AiLaunchGateTests : IDisposable
{
    private static readonly string? RealAppData = Environment.GetEnvironmentVariable("APPDATA");
    private readonly string _sandbox;
    private readonly List<string> _verified = new();

    public AiLaunchGateTests()
    {
        LocalizationService.Load("en");
        _sandbox = Path.Combine(Path.GetTempPath(), "walllift_sec16_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_sandbox);
        Environment.SetEnvironmentVariable("APPDATA", _sandbox);

        AiLaunchGuard.ResetForTests();
        AiLaunchGuard.OnVerify = path => _verified.Add(path);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("APPDATA", RealAppData);
        AiLaunchGuard.ResetForTests();
        try { Directory.Delete(_sandbox, true); } catch (IOException) { }
        LocalizationService.Load("en");
    }

    // ------------------------------------------------------------ realesrgan

    [Fact]
    public async Task TamperedPinnedTool_IsVerifiedBeforeLaunchAndNeverStarted()
    {
        var exe = CopyToolFiles(RealesrganStubExe.Value,
            Path.GetDirectoryName(AiAssetsService.RealEsrganExe)!);
        var marker = Path.Combine(Path.GetDirectoryName(exe)!, "launched.marker");
        TryDelete(marker);

        // Two files: the session cache must verify exactly once.
        var (processor, fallbacks) = await RunAsync(exe, autoStyle: false, imageCount: 2);

        // AC: AssetIntegrity.Verify ran before the first launch — once.
        Assert.True(_verified.Count == 1 && _verified[0] == AiAssetsService.RealEsrganExe,
            $"verified=[{string.Join(" | ", _verified)}] expected={AiAssetsService.RealEsrganExe}");

        // ...and the swapped binary never executed.
        Assert.False(File.Exists(marker), "the tampered pinned tool was launched");

        // The user sees the concrete reason, not "unexpected error".
        var expected = LocalizationService.T("assets.error.hash_mismatch",
            ("name", "realesrgan-ncnn-vulkan.exe"),
            ("expected", AssetIntegrity.Pinned["realesrgan-ncnn-vulkan.exe"]));
        Assert.Equal(2, fallbacks.Count);
        Assert.All(fallbacks, fb => Assert.Equal(expected, fb.Reason));
        Assert.NotEqual(LocalizationService.T("common.error_unexpected"), expected);

        // The files are not lost: standard-resize fallback, no errors.
        Assert.Equal(2, processor.Stats.ProcessedCount);
        Assert.Equal(0, processor.Stats.ErrorCount);
    }

    [Fact]
    public async Task CustomBuildOutsideTheToolsDir_IsNeverHashedAgainstThePin()
    {
        // AI-03: same pinned file name, but a custom folder — the gate must
        // not hash it against the default pin and must not block it.
        var exe = CopyToolFiles(RealesrganStubExe.Value,
            Path.Combine(_sandbox, "custom-tool"));
        var marker = Path.Combine(Path.GetDirectoryName(exe)!, "launched.marker");
        TryDelete(marker);

        var (processor, _) = await RunAsync(exe, autoStyle: false, imageCount: 1);

        Assert.Empty(_verified);
        Assert.True(File.Exists(marker), "the custom build must still run");
        Assert.Equal(1, processor.Stats.ProcessedCount);
    }

    // ---------------------------------------------------------- style helper

    [Fact]
    public async Task TamperedStyleHelper_IsVerifiedBeforeTheBatchLaunchesIt()
    {
        InstallClipFiles();
        var exe = InstallStyleAnalyzerStub();
        var marker = Path.Combine(Path.GetDirectoryName(exe)!, "launched.marker");
        TryDelete(marker);

        // The upscaler path is never reached — the style gate fires first.
        var missingAi = Path.Combine(_sandbox, "never-used.exe");
        var (processor, fallbacks) = await RunAsync(missingAi, autoStyle: true, imageCount: 1);

        // AC: the pinned helper was deep-verified before the batch started.
        Assert.Equal(new[] { AiAssetsService.StyleAnalyzerExe }, _verified);
        Assert.False(File.Exists(marker), "the tampered style helper was launched");

        var expected = LocalizationService.T("assets.error.hash_mismatch",
            ("name", "walllift-style-analyzer.exe"),
            ("expected", AssetIntegrity.Pinned["walllift-style-analyzer.exe"]));
        var fallback = Assert.Single(fallbacks);
        Assert.Equal(expected, fallback.Reason);
        Assert.NotEqual(LocalizationService.T("common.error_unexpected"), expected);

        Assert.Equal(1, processor.Stats.ProcessedCount);
        Assert.Equal(0, processor.Stats.ErrorCount);
    }

    [Fact]
    public async Task DirectHelperLaunch_AlsoVerifiesThePinnedBinaryOnce()
    {
        // StyleAnalyzer has no ImageProcessor in front of it here: its own
        // pre-launch check must still hash the pinned binary (once per
        // session) — in log-only mode, so an installed helper keeps working.
        InstallClipFiles();
        var exe = InstallStyleAnalyzerStub();
        var marker = Path.Combine(Path.GetDirectoryName(exe)!, "launched.marker");
        TryDelete(marker);

        var analyzer = new StyleAnalyzer();
        var warnings = new List<string>();
        analyzer.WarningSink = (_, summary, _) => warnings.Add(summary);

        var first = await analyzer.ChooseModelAsync(
            Path.Combine(_sandbox, "direct_0.png"), "realesrgan-x4plus", default);
        var second = await analyzer.ChooseModelAsync(
            Path.Combine(_sandbox, "direct_1.png"), "realesrgan-x4plus", default);

        Assert.Equal(new[] { AiAssetsService.StyleAnalyzerExe }, _verified);
        Assert.True(File.Exists(marker), "the helper must still run (log-only path)");
        Assert.Empty(warnings);
        Assert.Equal("realesrgan-x4plus-anime", first);
        Assert.Equal("realesrgan-x4plus-anime", second);
    }

    // -------------------------------------------------------------- helpers

    private async Task<(ImageProcessor Processor, List<(string Reason, string Detail)> Fallbacks)>
        RunAsync(string aiExePath, bool autoStyle, int imageCount)
    {
        var root = Path.Combine(_sandbox, "run_" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "source");
        Directory.CreateDirectory(source);
        for (var i = 0; i < imageCount; i++)
            WritePng(Path.Combine(source, $"image_{i}.png"), 64, 48);

        var settings = new AppSettings
        {
            MinWidth = 128,
            MinHeight = 96,
            OutputFormat = "png",
            OutputFolderName = "_sec16_out",
            OutputBaseDir = root,
            KeepOriginalIfNoResize = false,
            UseThreads = false,
            UseAi = true,
            AiExePath = aiExePath,
            AiModel = "realesrgan-x4plus",
            AiScale = 4,
            AiGpuId = 0,
            AiTileSize = 128,
            AiThreadConfig = "1:1:1",
            AiCooldownSeconds = 0,
            AutoStyleAnalysis = autoStyle,
        };

        var fallbacks = new List<(string Reason, string Detail)>();
        var processor = new ImageProcessor(source, settings);
        processor.AiFallback += (_, reason, detail) => fallbacks.Add((reason, detail));

        var run = processor.RunAsync();
        var finished = await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(30)));
        if (finished != run)
        {
            processor.Cancel();
            _ = run.ContinueWith(t => { _ = t.Exception; },
                TaskContinuationOptions.ExecuteSynchronously);
            Assert.Fail("RunAsync did not finish within 30 s (SEC-16).");
        }

        await run;
        return (processor, fallbacks);
    }

    private static string InstallStyleAnalyzerStub()
    {
        var target = AiAssetsService.StyleAnalyzerDir;
        var exe = CopyToolFiles(StyleStubExe.Value, target);
        File.WriteAllText(AiAssetsService.StyleAnalyzerVersionFile,
            AiAssetsService.StyleAnalyzerVersion);
        return exe;
    }

    /// <summary>Helper stubs need their whole output folder next to the exe.</summary>
    private static string CopyToolFiles(string sourceExe, string targetDir)
    {
        Directory.CreateDirectory(targetDir);
        foreach (var file in Directory.GetFiles(Path.GetDirectoryName(sourceExe)!))
            File.Copy(file, Path.Combine(targetDir, Path.GetFileName(file)), overwrite: true);
        return Path.Combine(targetDir, Path.GetFileName(sourceExe));
    }

    /// <summary>All eight CLIP files at their pinned sizes (sparse, cheap).</summary>
    private static void InstallClipFiles()
    {
        (string Name, long Size)[] files =
        {
            ("config.json", 4_190), ("preprocessor_config.json", 316),
            ("tokenizer_config.json", 592), ("special_tokens_map.json", 389),
            ("merges.txt", 525_000), ("vocab.json", 862_000),
            ("tokenizer.json", 2_220_000), ("pytorch_model.bin", 605_000_000),
        };

        var dir = AiAssetsService.ClipModelDir;
        Directory.CreateDirectory(dir);
        foreach (var (name, size) in files)
        {
            using var stream = new FileStream(Path.Combine(dir, name),
                FileMode.Create, FileAccess.Write);
            stream.SetLength(size);
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void WritePng(string path, int width, int height)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.SeaGreen);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100)!;
        using var stream = File.Create(path);
        data.SaveTo(stream);
    }

    /// <summary>
    /// A runnable stand-in for the pinned upscaler: it marks its launch and
    /// writes the requested output. If the gate ever stops blocking it, the
    /// marker file proves the tool ran.
    /// </summary>
    private static readonly Lazy<string> RealesrganStubExe = new(() =>
    {
        var dir = Path.Combine(Path.GetTempPath(), "walllift_sec16_real_" + Guid.NewGuid().ToString("N"));
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { Directory.Delete(dir, true); } catch { }
        };
        return StubExeBuilder.Build(dir, "realesrgan-ncnn-vulkan", RealesrganStubProgram);
    });

    private static readonly Lazy<string> StyleStubExe = new(() =>
    {
        var dir = Path.Combine(Path.GetTempPath(), "walllift_sec16_style_" + Guid.NewGuid().ToString("N"));
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { Directory.Delete(dir, true); } catch { }
        };
        return StubExeBuilder.Build(dir, "walllift-style-analyzer", StyleStubProgram);
    });

    private const string RealesrganStubProgram = """
        using System;
        using System.IO;

        internal static class Program
        {
            private static int Main(string[] args)
            {
                File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "launched.marker"), "1");
                string output = null;
                for (var i = 0; i < args.Length - 1; i++)
                    if (args[i] == "-o") output = args[i + 1];
                if (output != null)
                    File.WriteAllBytes(output, new byte[] { 1, 2, 3, 4 });
                return 0;
            }
        }
        """;

    private const string StyleStubProgram = """
        using System;
        using System.IO;

        internal static class Program
        {
            private static int Main(string[] args)
            {
                File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "launched.marker"), "1");
                string output = null;
                for (var i = 0; i < args.Length - 1; i++)
                    if (args[i] == "--output") output = args[i + 1];
                if (output is null) return 2;
                File.WriteAllText(output, "{\"model\":\"realesrgan-x4plus-anime\"}");
                return 0;
            }
        }
        """;
}
