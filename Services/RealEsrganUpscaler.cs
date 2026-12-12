using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace WallLift.Services;

/// <summary>
/// In-process Real-ESRGAN super-resolution through ONNX Runtime
/// (DirectML GPU, CPU fallback) — the Этап-2 replacement for the external
/// <c>realesrgan-ncnn-vulkan.exe</c> (2026-12: "embed the upscaling, no
/// external binaries", the same decision that embedded CLIP).
///
/// Contract with the old tool, where it matters:
/// - the same models: the official Real-ESRGAN weights exported to ONNX
///   (pinned in <see cref="AiAssetsService"/>), file = "&lt;model&gt;.onnx";
/// - the same tiling shape as ncnn's <c>process()</c>: tiles over the input
///   grid with a 10 px margin (ncnn <c>prepadding</c> = the official
///   <c>tile_pad</c>), only the valid region written back — ours adds
///   replicate padding at the image edges so the outer ring equals a
///   whole-image run (ncnn skipped the first band's pad; replicate is what
///   the official Python does);
/// - native scale is ×4. A requested scale of 1..3 renders ×4 and
///   downscales: the ncnn exe produced *broken content* at those scales
///   with the x4 models (postproc cropped <c>prepadding*scale</c> instead
///   of <c>prepadding*4</c> — a 5-input-pixel shift and, with tiling,
///   missing bands). Doing the correct thing instead is documented in
///   CHANGELOG; <c>animevideov3</c> was the only model ncnn got right at
///   2/3 because it ships separate x2/x3 weights.
/// </summary>
internal static class RealEsrganUpscaler
{
    internal const int NativeScale = 4;

    /// <summary>Margin around each tile in input pixels (ncnn prepadding).</summary>
    internal const int TilePad = 10;

    internal const int MinTile = 32;
    internal const int MaxTile = 512;

    /// <summary>Tile for "0 = auto" — ncnn's big-heap policy chose 200.</summary>
    internal const int AutoTile = 200;

    public static string ModelDir => AiAssetsService.OnnxModelDir;

    /// <summary>Model file for a dropdown key: <c>&lt;model&gt;.onnx</c>.</summary>
    public static string ModelPathFor(string? model)
    {
        var name = string.IsNullOrWhiteSpace(model) ? "realesrgan-x4plus" : model.Trim();
        return Path.Combine(ModelDir, name + ".onnx");
    }

    public static bool ModelExists(string? model)
    {
        var path = ModelPathFor(model);
        // An empty file is not a model (the old preflight rejected empty
        // .bin/.param files the same way).
        return File.Exists(path) && new FileInfo(path).Length > 0;
    }

    private static readonly object SessionLock = new();
    private static readonly Dictionary<string, InferenceSession> Sessions = new();

    /// <summary>For tests and a GPU change: drop the cached sessions.</summary>
    internal static void ResetSessions()
    {
        lock (SessionLock)
        {
            foreach (var session in Sessions.Values) session.Dispose();
            Sessions.Clear();
        }
    }

    private static InferenceSession GetSession(string path, int deviceId)
    {
        lock (SessionLock)
        {
            if (Sessions.TryGetValue(path, out var cached)) return cached;
            var session = CreateSession(path, deviceId);
            Sessions[path] = session;
            return session;
        }
    }

    /// <summary>
    /// The chosen adapter first, then device 0, then plain CPU — a bad
    /// device id must not kill the upscaler (the ncnn flow retried other
    /// GPUs for the same reason). The first success is cached for the
    /// whole app session.
    /// </summary>
    private static InferenceSession CreateSession(string path, int deviceId)
    {
        foreach (var device in new[] { deviceId, 0 }.Distinct())
        {
            try
            {
                using var options = NewOptions();
                options.AppendExecutionProvider_DML(device);
                var session = new InferenceSession(path, options);
                LogService.Info(
                    $"ONNX upscaler session on DirectML device {device}: {Path.GetFileName(path)}");
                return session;
            }
            catch (Exception ex)
            {
                LogService.Warning(
                    $"DirectML device {device} unusable for {Path.GetFileName(path)}: {ex.Message}");
            }
        }

        using var cpuOptions = NewOptions();
        var cpu = new InferenceSession(path, cpuOptions);
        LogService.Info($"ONNX upscaler session on CPU: {Path.GetFileName(path)}");
        return cpu;
    }

    private static SessionOptions NewOptions() => new()
    {
        GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
        InterOpNumThreads = 1,
        IntraOpNumThreads = Math.Max(1, Environment.ProcessorCount / 2),
    };

    /// <summary>
    /// Upscale <paramref name="source"/> by <paramref name="scale"/> (1..4)
    /// in-process. The caller owns the returned bitmap.
    /// </summary>
    /// <exception cref="FileNotFoundException">The model file is not downloaded.</exception>
    internal static SKBitmap Upscale(SKBitmap source, string? model, int scale,
        int tileSize, int gpuId, CancellationToken token)
    {
        scale = Math.Clamp(scale, 1, NativeScale);
        var path = ModelPathFor(model);
        if (!File.Exists(path))
        {
            // LOC-06: the path is the argument of the localized template,
            // the summary stays one short line (same as the exe era).
            throw new FileNotFoundException(
                LocalizationService.T("processor.model_missing", ("path", path)), path);
        }

        var tile = NormalizeTile(tileSize);
        LogService.Info(
            $"AI upscale start (ONNX): model={Path.GetFileNameWithoutExtension(path)}, " +
            $"scale={scale}, tile={tile}, gpu={gpuId}");

        var session = GetSession(path, gpuId);
        var wide = Upscale4x(source, session, tile, token);
        if (scale == NativeScale) return wide;

        try
        {
            // Scale 2/3 (and 1): the ×4 render resampled down — correct
            // content at any requested size (see the class comment).
            var info = new SKImageInfo(source.Width * scale, source.Height * scale,
                SKColorType.Rgba8888, SKAlphaType.Unpremul);
            var down = wide.Resize(info,
                    new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear))
                ?? throw new InvalidOperationException("AI downscale of the ×4 render failed");
            wide.Dispose();
            return down;
        }
        catch
        {
            wide.Dispose();
            throw;
        }
    }

    /// <summary>Clamps the UI tile setting into the supported range.</summary>
    internal static int NormalizeTile(int tile)
        => Math.Clamp(tile <= 0 ? AutoTile : tile, MinTile, MaxTile);

    /// <summary>The input-grid tile layout: covers the image exactly, no overlap.</summary>
    internal static IEnumerable<(int X, int Y, int W, int H)> EnumerateTiles(
        int width, int height, int tile)
    {
        tile = NormalizeTile(tile);
        for (var y = 0; y < height; y += tile)
        for (var x = 0; x < width; x += tile)
            yield return (x, y, Math.Min(tile, width - x), Math.Min(tile, height - y));
    }

    private static SKBitmap Upscale4x(SKBitmap source, InferenceSession session,
        int tile, CancellationToken token)
    {
        var w = source.Width;
        var h = source.Height;
        if (w <= 0 || h <= 0)
            throw new ArgumentOutOfRangeException(nameof(source), "empty image");

        // Normalise to RGBA8888 once — the decoded source may be any color
        // type, and the tile gather below reads a plain byte span.
        byte[] rgba;
        using (var normalized = new SKBitmap(
                   new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul)))
        {
            using (var canvas = new SKCanvas(normalized))
            {
                canvas.DrawBitmap(source, 0f, 0f,
                    new SKSamplingOptions(SKFilterMode.Linear));
            }
            rgba = normalized.GetPixelSpan().ToArray();
        }

        var outW = w * NativeScale;
        var outH = h * NativeScale;
        var output = new SKBitmap(
            new SKImageInfo(outW, outH, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        try
        {
            var dst = output.GetPixelSpan();
            var inputName = session.InputMetadata.Keys.First();
            var outputName = session.OutputMetadata.Keys.First();

            var count = 0;
            foreach (var (x0, y0, tw, th) in EnumerateTiles(w, h, tile))
            {
                token.ThrowIfCancellationRequested();

                var pw = tw + TilePad * 2;
                var ph = th + TilePad * 2;

                var tileData = BuildTile(rgba, w, h, x0, y0, tw, th);
                var tensor = new DenseTensor<float>(tileData, new[] { 1, 3, ph, pw });

                float[] rendered;
                // NamedOnnxValue is a thin wrapper over the tensor in this
                // ORT version (not IDisposable); cancellation is observed
                // per tile above — one Run is bounded by the tile budget.
                var input = NamedOnnxValue.CreateFromTensor(inputName, tensor);
                using (var results = session.Run(
                           new[] { input }, new[] { outputName }))
                {
                    var outTensor = results.First().AsTensor<float>();
                    var expected = new[] { 1, 3, ph * NativeScale, pw * NativeScale };
                    if (!outTensor.Dimensions.SequenceEqual(expected))
                    {
                        var actual = outTensor.Dimensions.ToArray();
                        throw new InvalidOperationException(
                            "unexpected model output shape " +
                            string.Join('x', actual) +
                            ", expected " + string.Join('x', expected));
                    }
                    rendered = outTensor.ToArray();
                }

                CopyTile(rendered, pw, ph, dst, outW,
                    x0 * NativeScale, y0 * NativeScale, tw, th);
                count++;
            }

            LogService.Info(
                $"AI upscale done (ONNX): {w}x{h} -> {outW}x{outH}, {count} tile(s)");
            return output;
        }
        catch
        {
            output.Dispose();
            throw;
        }
    }

    /// <summary>
    /// One tile as an NCHW float tensor in [0,1] with replicate padding:
    /// the <see cref="TilePad"/> ring outside the image repeats the edge
    /// pixels, so every tile has a full margin (the official Python pads
    /// the same way; ncnn left the first band unpadded).
    /// </summary>
    internal static float[] BuildTile(byte[] rgba, int width, int height,
        int x0, int y0, int tileW, int tileH)
    {
        var pw = tileW + TilePad * 2;
        var ph = tileH + TilePad * 2;
        var plane = pw * ph;
        var tile = new float[3 * plane];

        for (var cy = 0; cy < ph; cy++)
        {
            var sy = Math.Clamp(y0 - TilePad + cy, 0, height - 1);
            var srcRow = sy * width * 4;
            var dstRow = cy * pw;
            for (var cx = 0; cx < pw; cx++)
            {
                var sx = Math.Clamp(x0 - TilePad + cx, 0, width - 1);
                var src = srcRow + sx * 4;
                var dst = dstRow + cx;
                tile[dst] = rgba[src] / 255f;
                tile[plane + dst] = rgba[src + 1] / 255f;
                tile[2 * plane + dst] = rgba[src + 2] / 255f;
            }
        }

        return tile;
    }

    /// <summary>
    /// Writes the model's valid region (the <see cref="TilePad"/>×4 margin
    /// cropped on every side, exactly like ncnn's postproc) into the output
    /// span at the tile's ×4 position.
    /// </summary>
    internal static void CopyTile(float[] rendered, int padW, int padH,
        Span<byte> dst, int dstWidth, int dstX, int dstY, int tileW, int tileH)
    {
        var outPw = padW * NativeScale;
        var outPh = padH * NativeScale;
        var plane = outPw * outPh;
        var valid = TilePad * NativeScale;
        var regionW = tileW * NativeScale;
        var regionH = tileH * NativeScale;

        for (var y = 0; y < regionH; y++)
        {
            var srcRow = (valid + y) * outPw + valid;
            var dstRow = ((dstY + y) * dstWidth + dstX) * 4;
            for (var x = 0; x < regionW; x++)
            {
                var src = srcRow + x;
                var d = dstRow + x * 4;
                dst[d] = ToByte(rendered[src]);
                dst[d + 1] = ToByte(rendered[plane + src]);
                dst[d + 2] = ToByte(rendered[2 * plane + src]);
                dst[d + 3] = 255;
            }
        }
    }

    private static byte ToByte(float value)
    {
        var scaled = (int)(value * 255f + 0.5f);
        return (byte)(scaled < 0 ? 0 : scaled > 255 ? 255 : scaled);
    }
}
