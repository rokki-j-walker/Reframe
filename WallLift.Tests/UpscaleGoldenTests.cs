using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using SkiaSharp;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// Золотая сверка встроенного ONNX-апскейлера с ncnn-эталоном (Этап 2).
/// Opt-in: CI без GPU и моделей переменные не задаёт — тесты выходят сразу.
///
/// <c>WALLLIFT_UPSCALE_GOLDEN_DIR</c> — папка с realesrgan-ncnn-vulkan.exe
/// (модели лежат рядом в models\), например
/// %APPDATA%\Reframe\ai\tools\realesrgan-ncnn-vulkan;
/// <c>WALLLIFT_UPSCALE_GOLDEN_IMAGE</c> — вход (необязательно, иначе
/// детерминированная синтетика);
/// <c>WALLLIFT_UPSCALE_GOLDEN_MODEL</c> — модель (по умолчанию
/// realesrgan-x4plus).
///
/// Сверяется только ×4: это корректный режим ncnn. Масштабы 2/3 у ncnn
/// с x4-моделями сломаны (сдвиг + провалы полос, см. CHANGELOG) — там
/// эталоном служит сам ×4-рендер, даунскейленный вприложении.
/// </summary>
public class UpscaleGoldenTests
{
    private const int Size = 320;

    private static string? Env(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrEmpty(value) ? null : value;
    }

    [Theory]
    [InlineData(512)]  // один тайл: чистый паритет модели
    [InlineData(64)]   // многотайловый режим: те же швы, что у ncnn
    public void Scale4_matches_ncnn_reference(int tile)
    {
        var dir = Env("WALLLIFT_UPSCALE_GOLDEN_DIR");
        if (dir is null) return; // opt-in, CI has no GPU

        var exe = Path.Combine(dir, "realesrgan-ncnn-vulkan.exe");
        var models = Path.Combine(dir, "models");
        Assert.True(File.Exists(exe), $"ncnn reference not found: {exe}");

        var model = Env("WALLLIFT_UPSCALE_GOLDEN_MODEL") ?? "realesrgan-x4plus";
        if (!RealEsrganUpscaler.ModelExists(model))
        {
            // Tests run with a sandboxed APPDATA: copy the model from the
            // real profile (downloaded by the app) into the sandbox path —
            // the same trick as the CLIP golden test.
            var fromProfile = Path.Combine(TestProfileSandbox.RealAppData, "Reframe",
                "ai", "models", "onnx", model + ".onnx");
            Assert.True(File.Exists(fromProfile), "model not found: " + fromProfile);
            Directory.CreateDirectory(RealEsrganUpscaler.ModelDir);
            File.Copy(fromProfile, RealEsrganUpscaler.ModelPathFor(model));
        }

        using var source = LoadSource();
        var ours = RealEsrganUpscaler.Upscale(
            source, model, 4, tile, 0, CancellationToken.None);
        using (ours)
        {
            var reference = RunNcnn(exe, models, source, model, tile);
            using (reference)
            {
                Assert.Equal(ours.Width, reference.Width);
                Assert.Equal(ours.Height, reference.Height);

                var psnr = Psnr(ours, reference);
                if (psnr < 35.0)
                {
                    // TEMP-DEBUG: dump both images for eyeballing.
                    var dbg = Path.Combine(Path.GetTempPath(), "wl_upscale_dbg");
                    Directory.CreateDirectory(dbg);
                    File.WriteAllBytes(Path.Combine(dbg, $"ours_{tile}.png"),
                        ours.Encode(SKEncodedImageFormat.Png, 100)!.ToArray());
                    File.WriteAllBytes(Path.Combine(dbg, $"ncnn_{tile}.png"),
                        reference.Encode(SKEncodedImageFormat.Png, 100)!.ToArray());
                    File.WriteAllBytes(Path.Combine(dbg, "input.png"),
                        source.Encode(SKEncodedImageFormat.Png, 100)!.ToArray());
                }
                // fp16 (ncnn) против fp32 (ONNX): на структурном входе
                // измеряется ~41 dB; 35 — нижняя граница с запасом.
                Assert.True(psnr >= 35.0,
                    $"PSNR {psnr:0.00} dB below the 35 dB floor " +
                    $"(model={model}, tile={tile})");
            }
        }
    }

    private static SKBitmap LoadSource()
    {
        var path = Env("WALLLIFT_UPSCALE_GOLDEN_IMAGE");
        if (path is not null)
        {
            var loaded = SKBitmap.Decode(path)
                ?? throw new InvalidOperationException($"cannot decode {path}");
            return loaded;
        }

        // Детерминированная синтетика: градиент + геометрия + шахматный
        // квадрант (высокая частота) + слабый сидированный шум.
        var bitmap = new SKBitmap(new SKImageInfo(
            Size, Size, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        var random = new Random(42);
        for (var y = 0; y < Size; y++)
        for (var x = 0; x < Size; x++)
        {
            var r = x * 255 / Size;
            var g = y * 255 / Size;
            var b = (x ^ y) * 255 / Size;
            if (x is >= 40 and < 120 && y is >= 40 and < 120)
            {
                r = g = b = 240;                       // светлый прямоугольник
            }
            if (x is >= 200 && y is >= 60 && y < 140)
            {
                r = 30; g = 30; b = 40;                // тёмная полоса
            }
            if (x >= 160 && x < 240 && y >= 200 && y < 280 && ((x + y) & 1) == 0)
            {
                r = g = b = 0;                         // шахматный квадрант
            }
            var noise = random.Next(-6, 7);
            bitmap.SetPixel(x, y, new SKColor(
                (byte)Math.Clamp(r + noise, 0, 255),
                (byte)Math.Clamp(g + noise, 0, 255),
                (byte)Math.Clamp(b + noise, 0, 255)));
        }
        return bitmap;
    }

    private static SKBitmap RunNcnn(string exe, string models,
        SKBitmap source, string model, int tile)
    {
        var work = Path.Combine(Path.GetTempPath(),
            "wl_upscale_golden_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var input = Path.Combine(work, "in.png");
            var output = Path.Combine(work, "out.png");
            File.WriteAllBytes(input, source.Encode(SKEncodedImageFormat.Png, 100)
                ?.ToArray() ?? throw new InvalidOperationException("encode failed"));

            var psi = new ProcessStartInfo(exe)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("-i"); psi.ArgumentList.Add(input);
            psi.ArgumentList.Add("-o"); psi.ArgumentList.Add(output);
            psi.ArgumentList.Add("-n"); psi.ArgumentList.Add(model);
            psi.ArgumentList.Add("-s"); psi.ArgumentList.Add("4");
            psi.ArgumentList.Add("-m"); psi.ArgumentList.Add(models);
            psi.ArgumentList.Add("-t"); psi.ArgumentList.Add(tile.ToString());
            psi.ArgumentList.Add("-g"); psi.ArgumentList.Add("0");

            using var process = Process.Start(psi)
                ?? throw new InvalidOperationException("cannot start ncnn");
            if (!process.WaitForExit(120_000))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                throw new TimeoutException("ncnn reference run timed out");
            }

            Assert.True(File.Exists(output) && new FileInfo(output).Length > 0,
                "ncnn produced no output");
            return SKBitmap.Decode(output)
                ?? throw new InvalidOperationException("cannot decode ncnn output");
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch { }
        }
    }

    private static double Psnr(SKBitmap a, SKBitmap b)
    {
        // SKBitmap.Decode gives Bgra8888 on Windows while our output is
        // Rgba8888 (each encodes correctly, raw spans do not compare):
        // normalise both through a fresh Rgba8888 bitmap first.
        var pa = ToRgba(a);
        var pb = ToRgba(b);
        double sum = 0;
        var count = 0;
        for (var i = 0; i < pa.Length; i += 4)
        {
            for (var c = 0; c < 3; c++)
            {
                var d = pa[i + c] - pb[i + c];
                sum += d * d;
                count++;
            }
        }

        var mse = sum / count;
        return mse <= 0 ? 99.0 : 10.0 * Math.Log10(255.0 * 255.0 / mse);
    }

    private static byte[] ToRgba(SKBitmap bitmap)
    {
        using var normalized = new SKBitmap(new SKImageInfo(
            bitmap.Width, bitmap.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        using var canvas = new SKCanvas(normalized);
        canvas.DrawBitmap(bitmap, 0f, 0f, new SKSamplingOptions(SKFilterMode.Nearest));
        return normalized.GetPixelSpan().ToArray();
    }
}
