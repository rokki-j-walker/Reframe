using System;
using System.Diagnostics;
using System.IO;
using System.Text;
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
    public async Task CorruptAiOutput_FallsBackToStandardResize()
    {
        var root = CreateTempDir();
        try
        {
            var source = Path.Combine(root, "source");
            Directory.CreateDirectory(source);
            var input = Path.Combine(source, "image.png");
            WritePng(input, 64, 48);

            // A stand-in AI process that exits 0 and writes a PNG whose
            // header reads fine but whose payload is corrupt — exactly the
            // case that releases the source and then fails to decode.
            var stubExe = BuildCorruptAiStub(root);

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
                AiExePath = stubExe,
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

            var diag = $"errors={processor.Stats.ErrorCount} processed={processor.Stats.ProcessedCount} " +
                       $"fallbacks={fallbacks.Count} warnings={processor.Warnings.Count} " +
                       $"errorsList=[{string.Join(" | ", processor.Errors)}] " +
                       $"warningsList=[{string.Join(" | ", processor.Warnings)}]";

            // The file must survive: standard resize result, no errors and
            // above all no ObjectDisposedException from the released source.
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

    /// <summary>Compiles a tiny helper that writes a corrupt PNG for -o and exits 0.</summary>
    private static string BuildCorruptAiStub(string root)
    {
        var dir = Path.Combine(root, "ai-stub");
        Directory.CreateDirectory(dir);

        File.WriteAllText(Path.Combine(dir, "stub.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net8.0</TargetFramework>
                <AssemblyName>corrupt-ai-stub</AssemblyName>
                <Nullable>disable</Nullable>
                <ImplicitUsings>disable</ImplicitUsings>
                <InvariantGlobalization>true</InvariantGlobalization>
              </PropertyGroup>
            </Project>
            """);

        File.WriteAllText(Path.Combine(dir, "Program.cs"), StubProgram);

        var psi = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = dir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("build");
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("Release");
        psi.ArgumentList.Add("--nologo");
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("q");

        using var process = Process.Start(psi) ?? throw new InvalidOperationException("dotnet build");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(180_000))
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException("dotnet build for the AI stub timed out");
        }

        var exe = Path.Combine(dir, "bin", "Release", "net8.0", "corrupt-ai-stub.exe");
        if (process.ExitCode != 0 || !File.Exists(exe))
            throw new InvalidOperationException(
                $"AI stub build failed ({process.ExitCode}): {stdout.Result}\n{stderr.Result}");
        return exe;
    }

    private const string StubProgram = """
        using System;
        using System.IO;
        using System.IO.Compression;
        using System.Text;

        internal static class Program
        {
            private static int Main(string[] args)
            {
                string output = null;
                for (var i = 0; i < args.Length - 1; i++)
                    if (args[i] == "-o") output = args[i + 1];
                if (output is null) return 2;

                // Readable IHDR for 1024x768 but an IDAT that only carries a
                // single scanline: the header parses, a full decode fails.
                using (var stream = File.Create(output))
                {
                    stream.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
                    stream.Write(Chunk("IHDR", BuildIhdr()));
                    stream.Write(Chunk("IDAT", CompressScanline()));
                    stream.Write(Chunk("IEND", Array.Empty<byte>()));
                }
                return 0;
            }

            private static byte[] CompressScanline()
            {
                using var output = new MemoryStream();
                using (var deflate = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true))
                    deflate.Write(new byte[] { 0 }, 0, 1);
                return output.ToArray();
            }

            private static byte[] BuildIhdr()
            {
                var data = new byte[13];
                // Zero dimensions: the header parses (codec.Info reports 0x0)
                // but no decoder can materialise the bitmap.
                WriteBigEndian(data, 0, 0);
                WriteBigEndian(data, 4, 0);
                data[8] = 8;
                data[9] = 6;
                return data;
            }

            private static byte[] Chunk(string type, byte[] payload)
            {
                var buffer = new byte[12 + payload.Length];
                WriteBigEndian(buffer, 0, payload.Length);
                Encoding.ASCII.GetBytes(type).CopyTo(buffer, 4);
                payload.CopyTo(buffer, 8);
                var crc = Crc32(buffer.AsSpan(4, 4 + payload.Length));
                WriteBigEndian(buffer, 8 + payload.Length, unchecked((int)crc));
                return buffer;
            }

            private static void WriteBigEndian(byte[] buffer, int offset, int value)
            {
                var bytes = BitConverter.GetBytes(value);
                Array.Reverse(bytes);
                bytes.CopyTo(buffer, offset);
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
        }
        """;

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
