using System;
using System.IO;
using System.Threading.Tasks;
using SkiaSharp;
using WallLift.Models;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// REL-16: when the AI output cannot be decoded after the source was released
/// (PERF-07), the standard-resize fallback must re-read the input instead of
/// touching a disposed bitmap.
/// </summary>
public class AiFallbackAfterReleaseTests
{
    [Fact]
    public void AiFailureCatchKeepsTheReleasedFlag()
    {
        var code = ReadImageProcessor();

        var catchStart = code.IndexOf("AI output unusable for", StringComparison.Ordinal);
        Assert.True(catchStart >= 0, "AI-output catch block not found");

        // A ~400 char window covers the catch body only.
        var catchBody = code[catchStart..Math.Min(code.Length, catchStart + 500)];

        // REL-16: clearing the flag here would make the fallback use the
        // already-disposed source and throw ObjectDisposedException.
        Assert.DoesNotContain("inputReleased = false", catchBody);

        // The standard path must re-read when the flag is set.
        Assert.Contains("sourceForResize = DecodeOriented(file)", code);
    }

    [Fact]
    public async Task BrokenModelFile_FallsBackToStandardResize()
    {
        var root = CreateTempDir();
        try
        {
            var source = Path.Combine(root, "source");
            Directory.CreateDirectory(source);
            var input = Path.Combine(source, "image.png");
            WritePng(input, 64, 48);

            // A stand-in "model" that is not a model at all: session
            // creation fails and the AI run must fall back to the standard
            // resize instead of losing the file (AI-04). The name is not
            // pinned, so the shared sandbox is never polluted for other
            // tests.
            var modelPath = RealEsrganUpscaler.ModelPathFor("broken-stand-in-model");
            Directory.CreateDirectory(Path.GetDirectoryName(modelPath)!);
            File.WriteAllText(modelPath, "not an onnx model");

            var settings = new AppSettings
            {
                MinWidth = 128,
                MinHeight = 96,
                OutputFormat = "png",
                OutputFolderName = "out",
                OutputBaseDir = root,
                KeepOriginalIfNoResize = false,
                UseThreads = false,
                UseAi = true,
                AiModel = "broken-stand-in-model",
                AiScale = 4,
                AiGpuId = 0,
                AiTileSize = 128,
                AiCooldownSeconds = 0,
                AutoStyleAnalysis = false,
            };

            var fallbacks = new System.Collections.Generic.List<string>();
            var processor = new ImageProcessor(source, settings);
            processor.AiFallback += (file, _, _) => fallbacks.Add(file);
            await processor.RunAsync();

            var diag = $"errors={processor.Stats.ErrorCount} processed={processor.Stats.ProcessedCount} " +
                       $"fallbacks={fallbacks.Count} warnings={processor.Warnings.Count} " +
                       $"errorsList=[{string.Join(" | ", processor.Errors)}] " +
                       $"warningsList=[{string.Join(" | ", processor.Warnings)}]";

            // The file must survive: standard resize result, no errors and
            // above all no ObjectDisposedException from a released source.
            Assert.True(processor.Stats.ErrorCount == 0, diag);
            Assert.True(processor.Stats.ProcessedCount == 1, diag);
            Assert.True(fallbacks.Count == 1, diag);
            foreach (var line in processor.Errors)
                Assert.DoesNotContain("ObjectDisposed", line);

            var output = Path.Combine(root, "out", "image.png");
            Assert.True(File.Exists(output), "fallback output missing");
            using var decoded = SKBitmap.Decode(output);
            Assert.NotNull(decoded);
            Assert.Equal(128, decoded!.Width);
            Assert.Equal(96, decoded.Height);

            // VIS-20: a warnings-only run must not be labelled "errors".
            Assert.True(processor.ErrorReportWarningsOnly,
                "a warnings-only run must not be flagged as an error report");
            Assert.StartsWith("processing-warnings-", Path.GetFileName(processor.ErrorReportPath!));
            Assert.DoesNotContain("processing-errors-", processor.ErrorReportPath!);
        }
        finally
        {
            TryDelete(root);
        }
    }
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

    private static string ReadImageProcessor()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "WallLift.csproj")))
            dir = Path.GetDirectoryName(dir);
        return File.ReadAllText(Path.Combine(dir!, "Services", "ImageProcessor.cs"));
    }

    private static string CreateTempDir()
    {
        var path = Path.Combine(Path.GetTempPath(), "walllift_relfallback_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDelete(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { }
    }
}
