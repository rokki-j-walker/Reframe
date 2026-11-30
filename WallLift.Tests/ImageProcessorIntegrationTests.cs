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
