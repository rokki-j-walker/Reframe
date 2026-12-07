using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WallLift.Models;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// IMG-05: the MaxPixels guard in the WPF fallback decoder must run *before*
/// any pixel buffer is allocated, and DecodeWithWpf must never turn the
/// int-overflow of stride×height into a wrong "Cannot decode the image"
/// (the multiplication wrapped negative above ~536 MP and the
/// OverflowException was swallowed by the generic catch).
/// </summary>
[Collection(LocalizationCollection.Name)]
public class WpfFallbackDecodeTests : IDisposable
{
    public WpfFallbackDecodeTests() => LocalizationService.Load("en");
    public void Dispose() => LocalizationService.Load("en");

    [Fact]
    public void HugeHeader_RejectsWithTooLarge_NotAnOverflowOrDecodeError()
    {
        var path = Path.Combine(Path.GetTempPath(),
            "walllift_img05_huge_" + Guid.NewGuid().ToString("N") + ".tiff");
        try
        {
            // 32768×16384 = 536 870 912 px: over the 200 MP budget, and the
            // original int multiplication (stride 131072 × height) wrapped to
            // a negative value → OverflowException → swallowed → "Cannot decode".
            CreateHugeTiff(path, 32768, 16384);

            var ex = Assert.Throws<TargetInvocationException>(
                () => InvokeDecodeWithWpf(path));

            Assert.IsType<LocalizedMessageException>(ex.InnerException);
            var localized = Assert.IsType<LocalizedMessageException>(ex.InnerException);
            Assert.Equal(
                LocalizationService.T("processor.error.too_large", ("width", 32768), ("height", 16384)),
                localized.Message);
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public void NormalImage_StillDecodesThroughTheWpfFallback()
    {
        var path = CreateTiff(64, 48);
        try
        {
            // Guards the BitmapCacheOption.None change: a lazy frame must
            // still decode fully while the stream is open.
            var result = InvokeDecodeWithWpf(path);

            Assert.NotNull(result);
            var tuple = (ValueTuple<SkiaSharp.SKBitmap, SkiaSharp.SKEncodedOrigin>)result!;
            using var bitmap = tuple.Item1;
            Assert.NotNull(bitmap);
            Assert.Equal(64, bitmap.Width);
            Assert.Equal(48, bitmap.Height);
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public async Task OversizedTiffInput_FailsWithTooLarge_InTheBatch()
    {
        var root = Path.Combine(Path.GetTempPath(), "walllift_img05_" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "source");
        Directory.CreateDirectory(source);
        var input = Path.Combine(source, "huge.tiff");
        CreateHugeTiff(input, 32768, 16384);

        try
        {
            var settings = new AppSettings
            {
                MinWidth = 1,
                MinHeight = 1,
                OutputFormat = "png",
                OutputFolderName = "out",
                OutputBaseDir = root,
                KeepOriginalIfNoResize = false,
                UseThreads = false,
            };

            var stopwatch = Stopwatch.StartNew();
            var processor = new ImageProcessor(source, settings);
            await processor.RunAsync();
            stopwatch.Stop();

            var diagnostic = $"errors=[{string.Join(" | ", processor.Errors)}] " +
                             $"processed={processor.Stats.ProcessedCount}";
            Assert.True(processor.Stats.ErrorCount == 1, diagnostic);
            Assert.Contains(
                LocalizationService.T("processor.error.too_large",
                    ("width", 32768), ("height", 16384)),
                processor.Errors[0]);
            // The wrong "cannot decode" message (the swallowed overflow) must
            // never surface.
            Assert.DoesNotContain(
                LocalizationService.T("processor.error.decode"),
                processor.Errors[0]);
            // The guard must not have allocated/decoded the full image.
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10),
                $"the oversized decode took {stopwatch.Elapsed.TotalSeconds:0.#}s");
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    private static object? InvokeDecodeWithWpf(string path)
    {
        var method = typeof(ImageProcessor).GetMethod(
            "DecodeWithWpf", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        return method!.Invoke(null, new object[] { path });
    }

    private static string CreateTiff(int width, int height, string? path = null)
    {
        path ??= Path.Combine(Path.GetTempPath(),
            "walllift_img05_" + Guid.NewGuid().ToString("N") + ".tiff");

        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = (byte)(i % 251);
            pixels[i + 1] = (byte)(i % 131);
            pixels[i + 2] = (byte)(i % 97);
            pixels[i + 3] = 255;
        }

        var source = BitmapSource.Create(width, height, 96, 96,
            PixelFormats.Bgra32, null, pixels, width * 4);
        source.Freeze();

        var encoder = new TiffBitmapEncoder { Compression = TiffCompressOption.None };
        encoder.Frames.Add(BitmapFrame.Create(source));
        using (var stream = File.Create(path))
            encoder.Save(stream);
        return path;
    }

    /// <summary>
    /// A minimal, *self-consistent* grayscale TIFF whose header claims the
    /// given dimensions (strip layout matches, so WPF's decoder accepts the
    /// header) while the pixel payload is only w×h/8 bytes. WPF can therefore
    /// read the huge header without any full-size allocation — which is
    /// exactly the situation the MaxPixels guard must handle.
    /// </summary>
    private static void CreateHugeTiff(string path, int width, int height)
    {
        const int bitsPerSample = 1;
        var stride = (width * bitsPerSample + 7) / 8;
        long stripBytes = (long)stride * height;
        (ushort Tag, ushort Type, uint Count, uint Value)[] entries =
        {
            (256, 4, 1, (uint)width),       // ImageWidth (LONG)
            (257, 4, 1, (uint)height),      // ImageLength (LONG)
            (258, 3, 1, bitsPerSample),     // BitsPerSample (SHORT)
            (259, 3, 1, 1),                 // Compression: none
            (262, 3, 1, 1),                 // Photometric: black is zero
            (273, 4, 1, 0),                 // StripOffsets (patched below)
            (277, 3, 1, 1),                 // SamplesPerPixel
            (278, 4, 1, (uint)height),      // RowsPerStrip: a single strip
            (279, 4, 1, (uint)stripBytes),  // StripByteCounts
        };

        using var stream = File.Create(path);
        var header = new byte[8];
        header[0] = (byte)'I';
        header[1] = (byte)'I';
        BitConverter.GetBytes((ushort)42).CopyTo(header, 2);
        BitConverter.GetBytes((uint)8).CopyTo(header, 4);
        stream.Write(header, 0, header.Length);

        var dataOffset = 8 + 2 + entries.Length * 12 + 4;
        using var writer = new BinaryWriter(stream);
        writer.Write((ushort)entries.Length);
        foreach (var (tag, type, count, value) in entries)
        {
            writer.Write(tag);
            writer.Write(type);
            writer.Write(count);
            writer.Write(tag == 273 ? (uint)dataOffset : value);
        }
        writer.Write((uint)0); // no next IFD

        stream.SetLength(dataOffset + stripBytes);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
