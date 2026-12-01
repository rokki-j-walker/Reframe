using System;
using System.IO;
using System.Threading.Tasks;
using SkiaSharp;
using WallLift.Models;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// TST-02: BMP/WEBP round-trips (only PNG→JPG/TIFF were covered), a large
/// input, and an oversized AI-output header rejected before decoding.
/// </summary>
public class FormatAndScaleTests
{
    [Theory]
    [InlineData("bmp")]
    [InlineData("webp")]
    [InlineData("png")]
    public async Task PngToFormat_RoundTrips(string format)
    {
        var root = CreateTempDir();
        try
        {
            var source = Path.Combine(root, "source");
            Directory.CreateDirectory(source);
            // Small enough that the "minimum target" rule scales it up.
            WriteSolidPng(Path.Combine(source, "image.png"), 64, 48, SKColors.CadetBlue);

            var settings = BaseSettings(root, format);
            var processor = new ImageProcessor(source, settings);
            await processor.RunAsync();

            Assert.Equal(0, processor.Stats.ErrorCount);
            var output = Directory.GetFiles(Path.Combine(root, "out"),
                "*." + format, SearchOption.TopDirectoryOnly);
            Assert.True(output.Length == 1, $"expected one .{format} output, got {output.Length}");

            using var decoded = SKBitmap.Decode(output[0]);
            Assert.NotNull(decoded);
            // 64x48 upscaled to the 128x96 minimum target.
            Assert.Equal(128, decoded!.Width);
            Assert.Equal(96, decoded.Height);
            // The pixel must survive the encode (not a black frame).
            Assert.Equal(SKColors.CadetBlue, decoded.GetPixel(64, 48));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task BmpAndWebpInputs_AreDecodedAndProcessed()
    {
        var root = CreateTempDir();
        try
        {
            var source = Path.Combine(root, "source");
            Directory.CreateDirectory(source);

            using (var png = new SKBitmap(new SKImageInfo(64, 48)))
            {
                using var canvas = new SKCanvas(png);
                canvas.Clear(SKColors.OrangeRed);

                // SkiaSharp has no BMP encoder — write it with WIC instead.
                EncodeBmpWithWpf(png, Path.Combine(source, "input.bmp"));

                using var webp = SKImage.FromBitmap(png);
                using var data = webp.Encode(SKEncodedImageFormat.Webp, 100)
                    ?? throw new InvalidOperationException("webp");
                using var stream = File.Create(Path.Combine(source, "input.webp"));
                data.SaveTo(stream);
            }

            // Output as PNG so the test asserts on a single, easily checked format.
            var settings = BaseSettings(root, "png");
            var processor = new ImageProcessor(source, settings);
            await processor.RunAsync();

            Assert.Equal(0, processor.Stats.ErrorCount);
            Assert.Equal(2, processor.Stats.ProcessedCount);

            foreach (var name in new[] { "input.bmp", "input.webp" })
            {
                var output = Path.Combine(root, "out", Path.ChangeExtension(name, ".png"));
                Assert.True(File.Exists(output), output);
                using var decoded = SKBitmap.Decode(output);
                Assert.NotNull(decoded);
                Assert.Equal(128, decoded!.Width);
                Assert.Equal(96, decoded.Height);
                Assert.Equal(SKColors.OrangeRed, decoded.GetPixel(64, 48));
            }
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void OversizedAiOutputHeader_IsRejectedBeforeDecoding()
    {
        // A real PNG header claiming 200 MP x4 = 3.2 GP. REL-13 requires the
        // budget check to reject it before SKBitmap.Decode can allocate.
        var path = Path.Combine(Path.GetTempPath(), "walllift_huge_" + Guid.NewGuid().ToString("N") + ".png");
        WritePngHeaderOnly(path, width: 20000, height: 10000);
        try
        {
            var size = ImageProcessor.TryReadImageSize(path);
            Assert.NotNull(size);
            Assert.Equal(20000, size!.Value.Width);
            Assert.Equal(10000, size.Value.Height);

            // This is exactly the guard ProcessOneAsync runs before decoding.
            Assert.False(ImageProcessor.AiOutputWithinBudget(
                size.Value.Width, size.Value.Height, scale: 4));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task LargeInput_IsResizedWithoutErrors()
    {
        var root = CreateTempDir();
        try
        {
            var source = Path.Combine(root, "source");
            Directory.CreateDirectory(source);
            // 6000x4000 = 24 MP: big enough to stress decode+resize, cheap for CI.
            WriteSolidPng(Path.Combine(source, "large.png"), 6000, 4000, SKColors.DarkSlateGray);

            var settings = BaseSettings(root, "jpg");
            settings.JpegQuality = 80;
            var processor = new ImageProcessor(source, settings);
            await processor.RunAsync();

            Assert.Equal(0, processor.Stats.ErrorCount);
            var output = Directory.GetFiles(Path.Combine(root, "out"), "*.jpg");
            Assert.Single(output);

            using var decoded = SKBitmap.Decode(output[0]);
            Assert.NotNull(decoded);
            // The minimum-target rule never downscales (FUN-17): the size is
            // kept, only the codec/resize round-trip matters here.
            Assert.Equal(6000, decoded!.Width);
            Assert.Equal(4000, decoded.Height);
        }
        finally
        {
            TryDelete(root);
        }
    }

    private static AppSettings BaseSettings(string root, string format) => new()
    {
        MinWidth = 128,
        MinHeight = 96,
        OutputFormat = format,
        OutputFolderName = "out",
        OutputBaseDir = root,
        KeepOriginalIfNoResize = false,
        UseThreads = false,
    };

    private static void WriteSolidPng(string path, int width, int height, SKColor color)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height));
        using (var canvas = new SKCanvas(bitmap))
            canvas.Clear(color);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100)!;
        using var stream = File.Create(path);
        data.SaveTo(stream);
    }

    private static void EncodeTo(SKBitmap bitmap, SKEncodedImageFormat format, string path)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, 100) ?? throw new InvalidOperationException(format.ToString());
        using var stream = File.Create(path);
        data.SaveTo(stream);
    }

    /// <summary>
    /// Produces a structurally valid PNG whose IHDR reports a huge size while
    /// the payload carries a single scanline — a header reader reports the
    /// claimed dimensions without materialising the image (REL-13).
    /// </summary>
    private static void WritePngHeaderOnly(string path, int width, int height)
    {
        static byte[] Chunk(string type, byte[] payload)
        {
            var length = BitConverter.GetBytes(payload.Length);
            Array.Reverse(length); // chunk length is big-endian

            var buffer = new byte[12 + payload.Length];
            length.CopyTo(buffer, 0);
            System.Text.Encoding.ASCII.GetBytes(type).CopyTo(buffer, 4);
            payload.CopyTo(buffer, 8);

            var crc = Crc32(buffer.AsSpan(4, 4 + payload.Length));
            var crcBytes = BitConverter.GetBytes(crc);
            Array.Reverse(crcBytes); // CRC is big-endian
            crcBytes.CopyTo(buffer, 8 + payload.Length);
            return buffer;
        }

        var signature = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

        var ihdr = new byte[13];
        var beWidth = BitConverter.GetBytes(width);
        Array.Reverse(beWidth);
        beWidth.CopyTo(ihdr, 0);
        var beHeight = BitConverter.GetBytes(height);
        Array.Reverse(beHeight);
        beHeight.CopyTo(ihdr, 4);
        ihdr[8] = 8;  // bit depth
        ihdr[9] = 2;  // colour type: truecolour RGB

        // One scanline keeps the file valid without writing 200 MP of pixels.
        var raw = new byte[1 + width * 3];
        byte[] compressed;
        using (var output = new MemoryStream())
        {
            using (var deflate = new System.IO.Compression.ZLibStream(
                       output, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
            {
                deflate.Write(raw);
            }
            compressed = output.ToArray();
        }

        using var stream = File.Create(path);
        stream.Write(signature);
        stream.Write(Chunk("IHDR", ihdr));
        stream.Write(Chunk("IDAT", compressed));
        stream.Write(Chunk("IEND", Array.Empty<byte>()));
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return ~crc;
    }

    private static void EncodeBmpWithWpf(SKBitmap bitmap, string path)
    {
        var buffer = new byte[bitmap.RowBytes * bitmap.Height];
        System.Runtime.InteropServices.Marshal.Copy(bitmap.GetPixels(), buffer, 0, buffer.Length);
        var source = System.Windows.Media.Imaging.BitmapSource.Create(
            bitmap.Width, bitmap.Height, 96, 96,
            System.Windows.Media.PixelFormats.Bgr32, null, buffer, bitmap.RowBytes);
        source.Freeze();

        using var stream = File.Create(path);
        var encoder = new System.Windows.Media.Imaging.BmpBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(source));
        encoder.Save(stream);
    }

    private static string CreateTempDir()
    {
        var path = Path.Combine(Path.GetTempPath(), "walllift_format_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDelete(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { }
    }
}
