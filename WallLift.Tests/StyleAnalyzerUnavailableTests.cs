using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// IMG-01: when the CLIP model / style analyzer helper is not installed, the
/// style stage must report *one* concrete localized reason for the whole batch
/// (and fall back to the filename heuristic), instead of one
/// "Unexpected error" warning per file. After the assets are installed the
/// stage must warn zero times.
/// </summary>
[Collection(SandboxCollection.Name)]
public class StyleAnalyzerUnavailableTests : IDisposable
{
    private static readonly string? RealAppData = Environment.GetEnvironmentVariable("APPDATA");
    private readonly string _sandbox;

    public StyleAnalyzerUnavailableTests()
    {
        LocalizationService.Load("en");
        _sandbox = Path.Combine(Path.GetTempPath(), "walllift_img01_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_sandbox);
        // Empty sandbox APPDATA → the CLIP model and the helper exe are absent.
        Environment.SetEnvironmentVariable("APPDATA", _sandbox);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("APPDATA", RealAppData);
        try { Directory.Delete(_sandbox, true); } catch { }
        LocalizationService.Load("en");
    }

    [Fact]
    public async Task MissingAssets_ProduceExactlyOneLocalizedWarning()
    {
        var analyzer = new StyleAnalyzer();
        var warnings = new List<string>();
        analyzer.WarningSink = (_, summary, _) => warnings.Add(summary);

        var models = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            var model = await analyzer.ChooseModelAsync(
                Path.Combine(_sandbox, $"image_{i}.png"), "realesrgan-x4plus", CancellationToken.None);
            models.Add(model);
        }

        // AC: a batch of N files → exactly one warning line...
        var diagnostic = $"warnings=[{string.Join(" | ", warnings)}]";
        Assert.True(warnings.Count == 1, diagnostic);
        // ...with the concrete localized reason, not the generic fallback.
        Assert.Equal(LocalizationService.T("processor.style_unavailable"), warnings[0]);
        Assert.NotEqual(LocalizationService.T("common.error_unexpected"), warnings[0]);

        // Every file still gets the filename-based fallback model.
        Assert.All(models, model => Assert.Equal("realesrgan-x4plus", model));
    }

    [Fact]
    public async Task InstalledAssets_ProduceZeroWarnings()
    {
        // AC: after the assets are installed the batch must be quiet.
        CreateClipFiles();
        InstallStyleAnalyzerStub();

        Assert.True(AiAssetsService.IsClipModelAvailable(),
            "the sandboxed CLIP model must be considered installed");
        Assert.True(AiAssetsService.IsStyleAnalyzerAvailable(),
            "the sandboxed style analyzer must be considered installed");

        var analyzer = new StyleAnalyzer();
        var warnings = new List<string>();
        analyzer.WarningSink = (_, summary, _) => warnings.Add(summary);

        for (var i = 0; i < 3; i++)
        {
            // Real inference now: give it a real (tiny) image. The sandboxed
            // model file is sparse/garbage, so the predicted style is not
            // meaningful - the contract is "no warnings, a known model".
            var image = Path.Combine(_sandbox, $"installed_{i}.png");
            using (var bitmap = new SkiaSharp.SKBitmap(48, 48))
            {
                bitmap.Erase(SkiaSharp.SKColors.CornflowerBlue);
                using var stream = File.Open(image, FileMode.Create);
                bitmap.Encode(stream, SkiaSharp.SKEncodedImageFormat.Png, 100);
            }

            var model = await analyzer.ChooseModelAsync(
                image, "realesrgan-x4plus", CancellationToken.None);
            Assert.Contains(model,
                new[] { "realesrgan-x4plus", "realesrgan-x4plus-anime" });
        }

        Assert.Empty(warnings);
    }

    /// <summary>All eight CLIP files at their pinned sizes (sparse, cheap).</summary>
    private static void CreateClipFiles()
    {
        (string Name, long Size)[] files =
        {
            ("model_quantized.onnx", 153_695_702),
        };

        var dir = AiAssetsService.ClipModelDir;
        Directory.CreateDirectory(dir);
        foreach (var (name, size) in files)
        {
            using var stream = new FileStream(Path.Combine(dir, name), FileMode.Create, FileAccess.Write);
            stream.SetLength(size);
        }
    }

    /// <summary>
    /// A helper stub that answers --output with a model name, installed at the
    /// real StyleAnalyzerExe location (the availability check needs exe + VERSION).
    /// </summary>
    private void InstallStyleAnalyzerStub()
    {
        var buildDir = Path.Combine(_sandbox, "style-stub-src");
        var exe = StubExeBuilder.Build(buildDir, "walllift-style-analyzer", StyleStubProgram);

        var target = AiAssetsService.StyleAnalyzerDir;
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(Path.GetDirectoryName(exe)!))
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);

        File.WriteAllText(AiAssetsService.StyleAnalyzerVersionFile, AiAssetsService.StyleAnalyzerVersion);
    }

    private const string StyleStubProgram = """
        using System;
        using System.IO;

        internal static class Program
        {
            private static int Main(string[] args)
            {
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
