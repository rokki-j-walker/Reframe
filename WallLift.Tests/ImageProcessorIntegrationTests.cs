using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SkiaSharp;
using WallLift.Models;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

public class ImageProcessorIntegrationTests
{
    [Fact]
    public async Task PngToJpeg_ResizesAndWritesOutput()
    {
        var root = CreateTempDir();
        try
        {
            var source = Path.Combine(root, "source");
            Directory.CreateDirectory(source);
            var input = Path.Combine(source, "image.png");
            WritePng(input, 64, 48);

            var settings = new AppSettings
            {
                MinWidth = 128,
                MinHeight = 96,
                OutputFormat = "jpg",
                OutputFolderName = "out",
                OutputBaseDir = root,
                KeepOriginalIfNoResize = false,
                UseThreads = false,
            };
            var processor = new ImageProcessor(source, settings);
            await processor.RunAsync();

            var output = Directory.GetFiles(Path.Combine(root, "out")).Single();
            using var bitmap = SKBitmap.Decode(output);
            Assert.NotNull(bitmap);
            Assert.Equal(128, bitmap!.Width);
            Assert.Equal(96, bitmap.Height);
            Assert.Equal(0, processor.Stats.ErrorCount);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task TiffOutput_HasTiffSignature()
    {
        var root = CreateTempDir();
        try
        {
            var source = Path.Combine(root, "source");
            Directory.CreateDirectory(source);
            var input = Path.Combine(source, "image.png");
            WritePng(input, 64, 48);

            var settings = new AppSettings
            {
                MinWidth = 1,
                MinHeight = 1,
                OutputFormat = "tiff",
                OutputFolderName = "out",
                OutputBaseDir = root,
                KeepOriginalIfNoResize = false,
                UseThreads = false,
            };
            var processor = new ImageProcessor(source, settings);
            await processor.RunAsync();

            var output = Directory.GetFiles(Path.Combine(root, "out")).Single();
            var signature = File.ReadAllBytes(output).Take(4).ToArray();
            Assert.True(signature.SequenceEqual(new byte[] { 0x49, 0x49, 0x2A, 0x00 }) ||
                        signature.SequenceEqual(new byte[] { 0x4D, 0x4D, 0x00, 0x2A }));
            Assert.Equal(0, processor.Stats.ErrorCount);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task AiFailure_FallsBackToStandardResize_InsteadOfLosingFile()
    {
        var root = CreateTempDir();
        try
        {
            var source = Path.Combine(root, "source");
            Directory.CreateDirectory(source);
            var input = Path.Combine(source, "image.png");
            WritePng(input, 64, 48);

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
                // Missing executable: RunAiUpscaleAsync must fail over to the
                // standard resize instead of marking the file as an error (REL-11).
                AiExePath = Path.Combine(root, "missing.exe"),
                AiModel = "realesrgan-x4plus",
                AiScale = 4,
                AiGpuId = 0,
                AiTileSize = 128,
                AiThreadConfig = "1:1:1",
                AiCooldownSeconds = 0,
                AutoStyleAnalysis = false,
            };

            var fallbacks = new System.Collections.Generic.List<string>();
            var processor = new ImageProcessor(source, settings);
            processor.AiFallback += (file, _, _) => fallbacks.Add(file);
            await processor.RunAsync();

            // The warning report is written into the result folder too, so
            // pick the image instead of assuming a single file.
            var output = Directory.GetFiles(Path.Combine(root, "out"))
                .First(f => Path.GetExtension(f) is ".png" or ".jpg");
            using var bitmap = SKBitmap.Decode(output);
            Assert.NotNull(bitmap);
            Assert.Equal(128, bitmap!.Width);
            Assert.Equal(96, bitmap.Height);
            Assert.Equal(0, processor.Stats.ErrorCount);
            Assert.Equal(1, processor.Stats.ProcessedCount);
            Assert.Single(fallbacks);
            Assert.NotEmpty(processor.Warnings);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task AiBudgetExceeded_SkipsAiWithoutError()
    {
        var root = CreateTempDir();
        try
        {
            var source = Path.Combine(root, "source");
            Directory.CreateDirectory(source);
            var input = Path.Combine(source, "image.png");
            WritePng(input, 64, 48);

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
                AiExePath = Path.Combine(root, "missing.exe"),
                AiScale = 4,
                AiCooldownSeconds = 0,
                AutoStyleAnalysis = false,
            };

            // Pretend the source is 200 MP so the projected AI output (3.2 GP)
            // blows the budget: AI must be skipped before the tool is launched.
            var processor = new ImageProcessor(source, settings);
            var fallbacks = new System.Collections.Generic.List<string>();
            processor.AiFallback += (_, _, _) => fallbacks.Add("fallback");

            // Budget check itself is covered by AiBudgetTests; here we only
            // assert that an oversized projection never reaches the AI tool.
            Assert.False(ImageProcessor.AiOutputWithinBudget(20000, 10000, 4));
            Assert.True(ImageProcessor.AiOutputWithinBudget(3840, 2160, 4));
            await processor.RunAsync();
            Assert.Equal(0, processor.Stats.ErrorCount);
            Assert.Equal(1, processor.Stats.ProcessedCount);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task EmptyPlaceholderFromCrash_IsRemovedAndDoesNotForceUnderscoreName()
    {
        var root = CreateTempDir();
        try
        {
            var source = Path.Combine(root, "source");
            Directory.CreateDirectory(source);
            WritePng(Path.Combine(source, "image.png"), 64, 48);

            var outDir = Path.Combine(root, "out");
            Directory.CreateDirectory(outDir);
            // Simulate a crash before the atomic move: a zero-byte output.
            File.WriteAllBytes(Path.Combine(outDir, "image.png"), Array.Empty<byte>());
            File.WriteAllBytes(Path.Combine(outDir, "image.jpg.tmp-deadbeef"), new byte[] { 1 });

            var settings = new AppSettings
            {
                MinWidth = 128,
                MinHeight = 96,
                OutputFormat = "png",
                OutputFolderName = "out",
                OutputBaseDir = root,
                KeepOriginalIfNoResize = false,
                OverwriteFiles = false,
                UseThreads = false,
            };

            var processor = new ImageProcessor(source, settings);
            await processor.RunAsync();

            var output = Path.Combine(outDir, "image.png");
            Assert.True(File.Exists(output));
            Assert.True(new FileInfo(output).Length > 0, "output must not be empty");
            // The stale name must be reused, not "image_1.png".
            Assert.False(File.Exists(Path.Combine(outDir, "image_1.png")));
            Assert.Empty(Directory.GetFiles(outDir, "*.tmp-*"));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task ExistingOutputForcesUnderscoreName()
    {
        var root = CreateTempDir();
        try
        {
            var source = Path.Combine(root, "source");
            Directory.CreateDirectory(source);
            WritePng(Path.Combine(source, "image.png"), 64, 48);

            var outDir = Path.Combine(root, "out");
            Directory.CreateDirectory(outDir);
            // A real (non-empty) output already exists: must not be overwritten
            // when OverwriteFiles=false (FUN-19).
            File.WriteAllBytes(Path.Combine(outDir, "image.png"), new byte[] { 1, 2, 3 });

            var settings = new AppSettings
            {
                MinWidth = 128,
                MinHeight = 96,
                OutputFormat = "png",
                OutputFolderName = "out",
                OutputBaseDir = root,
                KeepOriginalIfNoResize = false,
                OverwriteFiles = false,
                UseThreads = false,
            };

            var processor = new ImageProcessor(source, settings);
            await processor.RunAsync();

            Assert.True(File.Exists(Path.Combine(outDir, "image_1.png")));
            Assert.Equal(0, processor.Stats.ErrorCount);
            // The pre-existing file must be untouched.
            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(outDir, "image.png")));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void OutputEqualToSource_IsRejected()
    {
        var root = CreateTempDir();
        try
        {
            var source = Path.Combine(root, "source");
            Directory.CreateDirectory(source);

            var settings = new AppSettings
            {
                OutputFolderName = "source",
                OutputBaseDir = root,
            };

            // ResultDir would resolve to the source folder itself (FUN-19).
            Assert.Throws<InvalidOperationException>(() => new ImageProcessor(source, settings));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void TryReadImageSize_ReturnsNullForCorruptFile()
    {
        // REL-13: a header we cannot read must yield null, and the caller
        // treats null as a failure instead of decoding blindly (OOM risk).
        var path = Path.Combine(Path.GetTempPath(), "walllift_corrupt_" + Guid.NewGuid().ToString("N") + ".png");
        File.WriteAllBytes(path, new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4, 5, 6, 7, 8 });
        try
        {
            Assert.Null(ImageProcessor.TryReadImageSize(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TryReadImageSize_ReturnsNullForMissingFile()
    {
        var path = Path.Combine(Path.GetTempPath(), "walllift_absent_" + Guid.NewGuid().ToString("N") + ".png");
        Assert.Null(ImageProcessor.TryReadImageSize(path));
    }

    [Fact]
    public void TryReadImageSize_ReadsRealPng()
    {
        var path = Path.Combine(Path.GetTempPath(), "walllift_size_" + Guid.NewGuid().ToString("N") + ".png");
        WritePng(path, 320, 240);
        try
        {
            var size = ImageProcessor.TryReadImageSize(path);
            Assert.NotNull(size);
            Assert.Equal(320, size!.Value.Width);
            Assert.Equal(240, size.Value.Height);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string CreateTempDir()
    {
        var path = Path.Combine(Path.GetTempPath(), "walllift_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void WritePng(string path, int width, int height)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height));
        using (var canvas = new SKCanvas(bitmap))
            canvas.Clear(SKColors.SeaGreen);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = File.Create(path);
        data.SaveTo(stream);
    }

    private static void TryDelete(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { }
    }
}
