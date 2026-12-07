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
/// IMG-08: the free-space preflight used to estimate the output from the
/// *compressed* source bytes (totalInputBytes × 2) while writing lossless
/// PNG/BMP/TIFF representations of the same pixels — a lower bound where an
/// upper bound is required. The estimate must come from pixels and the start
/// path must actually use it.
/// </summary>
public class PixelEstimateTests
{
    [Fact]
    public async Task SmallJpegToBigPngTarget_EstimateCoversTheRealOutput()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "walllift_img08_" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "source");
        Directory.CreateDirectory(source);
        var input = Path.Combine(source, "noise.jpg");

        const int width = 640;
        const int height = 480;
        WriteNoiseJpeg(input, width, height, quality: 50);
        var compressed = new FileInfo(input).Length;

        try
        {
            var inputs = new List<ImageProcessor.EstimateInput>
            {
                new(input, compressed, width, height),
            };
            var estimate = ImageProcessor.EstimateOutputBytesFromPixels(inputs, "png", width, height);

            // Document the defect: the old "compressed × 2" bound was a lower
            // bound for exactly this case, so reverting to it must fail below.
            var settings = new AppSettings
            {
                MinWidth = width,
                MinHeight = height,
                OutputFormat = "png",
                OutputFolderName = "out",
                OutputBaseDir = root,
                KeepOriginalIfNoResize = false,
                UseThreads = false,
            };
            var processor = new ImageProcessor(source, settings);
            await processor.RunAsync();
            Assert.Equal(0, processor.Stats.ErrorCount);

            var output = Path.Combine(root, "out", "noise.png");
            Assert.True(File.Exists(output), "the PNG output is missing");
            var actual = new FileInfo(output).Length;
            var diagnostic = $"compressed={compressed} estimate={estimate} actual={actual} " +
                              $"oldBound={compressed * 2}";

            Assert.True(compressed * 2 < actual,
                "precondition: the old byte-based bound must underestimate the PNG output (" + diagnostic + ")");
            // AC: the estimate covers the real output …
            Assert.True(estimate >= actual, "estimate below the actual output size (" + diagnostic + ")");
            // … but stays within the ×1.5 tolerance.
            Assert.True(estimate <= actual * 1.5,
                $"estimate overshoots the actual output by more than ×1.5 ({diagnostic})");
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public void AiTempEstimateIsBasedOnPixels_NotCompressedBytes()
    {
        var pixels = 1920L * 1080;
        var pixelBased = ImageProcessor.EstimateAiTempBytesFromPixels(pixels, 4, 4);
        // A 200 KB JPEG of 1920×1080 decoded pixels: the old byte-based bound
        // budgets 12.8 MB for four workers, which cannot hold four input PNGs.
        var byteBased = ImageProcessor.EstimateAiTempBytes(200_000, 4, 4);

        Assert.True(pixelBased > byteBased,
            $"pixel-based {pixelBased} must exceed the byte-based {byteBased}");
        Assert.Equal(long.MaxValue, ImageProcessor.EstimateAiTempBytesFromPixels(long.MaxValue, 4, 4));
        Assert.Equal(0, ImageProcessor.EstimateAiTempBytesFromPixels(0, 4, 4));
        Assert.Equal(
            ImageProcessor.EstimateAiTempBytesFromPixels(10_000, 4, 1),
            ImageProcessor.EstimateAiTempBytesFromPixels(10_000, 4, 0));
    }

    [Fact]
    public void UnknownHeader_FallsBackToABoundedByteEstimate()
    {
        var input = new ImageProcessor.EstimateInput("x.jpg", 1000, 0, 0);
        Assert.Equal(4000, ImageProcessor.EstimateOneOutputBytes(input, "png", 1, 1));
        Assert.Equal(long.MaxValue, ImageProcessor.EstimateOneOutputBytes(
            new ImageProcessor.EstimateInput("x.jpg", long.MaxValue, 0, 0), "png", 1, 1));
    }

    [Fact]
    public void StartPathUsesThePixelBasedEstimates()
    {
        // Wiring guard: the preflight must call the pixel-based helpers, not
        // the compressed-bytes figures.
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "WallLift.csproj")))
            dir = Path.GetDirectoryName(dir);
        var code = File.ReadAllText(Path.Combine(dir!, "MainWindow.xaml.cs"));

        Assert.Contains("EstimateOutputBytesFromPixels(", code);
        Assert.Contains("EstimateAiTempBytesFromPixels(", code);
    }

    private static void WriteNoiseJpeg(string path, int width, int height, int quality)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height));
        var random = new Random(1234);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                bitmap.SetPixel(x, y, new SKColor(
                    (byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256)));
            }
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, quality)!;
        using var stream = File.Create(path);
        encoded.SaveTo(stream);
    }
}
