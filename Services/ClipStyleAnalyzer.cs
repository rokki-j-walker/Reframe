using System;
using System.IO;
using System.Linq;
using System.Globalization;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace WallLift.Services;

/// <summary>
/// Zero-shot CLIP style classification, fully in-process.
///
/// Replaces the legacy <c>walllift-style-analyzer.exe</c> helper (PyInstaller +
/// torch + transformers, 200 MB): the very same model now runs through ONNX
/// Runtime inside the app, so there is no second program to install, launch,
/// time out or re-verify (2026-12-09 decision: embed both the analysis and the
/// upscaling, no external binaries).
///
/// Contract mirrors the old helper byte-for-byte where it matters:
/// - the same 7 prompts (see STYLE_KEYS), token ids baked from the official
///   openai/clip-vit-base-patch32 tokenizer (bos/eos via its post-processor,
///   padded to the batch max length with the eos/pad token);
/// - the same preprocessing: EXIF transpose, shortest edge -> 224 bicubic,
///   center crop, RGB, CLIP mean/std normalization, NCHW;
/// - the same output: argmax over softmax(logits_per_image) -> style key.
/// Weights: quantized CLIP from Xenova/clip-vit-base-patch32 (onnx/
/// model_quantized.onnx, sha256 0898a3facfdb27f0a041e57649b4989cfd094e4a
/// 0040d6ae75ed69917dfc7328 - the HF LFS oid, verified locally against a
/// Python onnxruntime golden run on 2026-12-09).
/// </summary>
internal static class ClipStyleAnalyzer
{
    /// <summary>File name inside <see cref="AiAssetsService.ClipModelDir"/>.</summary>
    internal const string ModelFileName = "model_quantized.onnx";

    public static string ModelPath =>
        Path.Combine(AiAssetsService.ClipModelDir, ModelFileName);

    public static bool ModelExists => File.Exists(ModelPath);

    // The 7 style prompts, in order. Identical to STYLE_PROMPTS of the legacy
    // helper: first element of each pair is the returned style key.
    public static readonly string[] StyleKeys =
    {
        "photo", "photo", "anime", "anime", "illustration", "illustration", "render",
    };

    private const int PromptCount = 7;
    private const int TokenWidth = 8;

    // Baked token ids (batch max length = 8; pad id = eos = 49407; masks
    // below). Regenerate with scripts/make_clip_tokens.py if the prompt list
    // ever changes.
    private static readonly long[] TokenIds =
    {
        49406, 320, 16157, 1125, 49407, 49407, 49407, 49407,
        49406, 320, 8853, 539, 320, 1532, 3562, 49407,
        49406, 550, 6469, 2867, 49407, 49407, 49407, 49407,
        49406, 320, 11873, 541, 6469, 6052, 49407, 49407,
        49406, 320, 2794, 6052, 49407, 49407, 49407, 49407,
        49406, 320, 3610, 541, 3086, 49407, 49407, 49407,
        49406, 320, 274, 323, 13024, 49407, 49407, 49407,
    };

    private static readonly long[] AttentionMask =
    {
        1, 1, 1, 1, 1, 0, 0, 0,
        1, 1, 1, 1, 1, 1, 1, 1,
        1, 1, 1, 1, 1, 0, 0, 0,
        1, 1, 1, 1, 1, 1, 1, 0,
        1, 1, 1, 1, 1, 0, 0, 0,
        1, 1, 1, 1, 1, 1, 0, 0,
        1, 1, 1, 1, 1, 1, 0, 0,
    };

    // openai/clip-vit-base-patch32 preprocessor_config.json
    private static readonly float[] Mean = { 0.48145466f, 0.4578275f, 0.40821073f };
    private static readonly float[] Std = { 0.26862954f, 0.26130258f, 0.27577711f };

    private static readonly object SessionLock = new();
    private static InferenceSession? _session;

    /// <summary>Lazily created and cached for the whole app session.</summary>
    private static InferenceSession GetSession()
    {
        lock (SessionLock)
        {
            if (_session is not null)
                return _session;

            var options = new SessionOptions
            {
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                InterOpNumThreads = 1,
                IntraOpNumThreads = Math.Max(1, Environment.ProcessorCount / 2),
            };
            try
            {
                // GPU via DirectML when available (AMD/Intel/NVIDIA), CPU otherwise.
                options.AppendExecutionProvider_DML(0);
            }
            catch
            {
                options = new SessionOptions
                {
                    GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                    IntraOpNumThreads = Math.Max(1, Environment.ProcessorCount / 2),
                };
            }

            _session = new InferenceSession(ModelPath, options);
            return _session;
        }
    }

    /// <summary>For tests / model swaps: drop the cached session.</summary>
    internal static void ResetSession()
    {
        lock (SessionLock)
        {
            _session?.Dispose();
            _session = null;
        }
    }

    public readonly record struct Result(string Style, double BestProbability, double[] Probabilities);

    /// <summary>
    /// Classifies one image. Throws whatever the decoder/ONNX throws -
    /// callers keep their legacy "style unavailable / try by filename" paths.
    /// </summary>
    public static Result Classify(string imagePath)
    {
        var pixels = Preprocess(imagePath);

        var ids = NamedOnnxValue.CreateFromTensor(
            "input_ids", new DenseTensor<long>(TokenIds, new[] { PromptCount, TokenWidth }));
        var mask = NamedOnnxValue.CreateFromTensor(
            "attention_mask", new DenseTensor<long>(AttentionMask, new[] { PromptCount, TokenWidth }));
        var values = NamedOnnxValue.CreateFromTensor(
            "pixel_values", new DenseTensor<float>(pixels, new[] { 1, 3, 224, 224 }));

        double[] logits;
        lock (SessionLock)
        {
            // GetSession returns the cached session - never `using` it here.
            var session = GetSession();
            using var results = session.Run(new[] { ids, mask, values }, new[] { "logits_per_image" });
            logits = results.First().AsEnumerable<float>().Select(v => (double)v).ToArray();
        }

        var probs = Softmax(logits);
        var best = Array.IndexOf(probs, probs.Max());
        return new Result(StyleKeys[best], probs[best], probs);
    }

    /// <summary>EXIF transpose + shortest-edge resize + center crop + CLIP normalization (NCHW).</summary>
    private static float[] Preprocess(string imagePath)
    {
        using var stream = File.OpenRead(imagePath);
        using var codec = SKCodec.Create(stream);
        if (codec is null)
            throw new InvalidDataException("cannot decode image: " + imagePath);

        using var decoded = SKBitmap.Decode(codec);
        if (decoded is null)
            throw new InvalidDataException("cannot decode image: " + imagePath);

        var bitmap = ApplyExifOrientation(codec, decoded);

        // Shortest edge -> 224 (bicubic), like PIL resample for CLIPProcessor.
        var w = bitmap.Width;
        var h = bitmap.Height;
        var shortEdge = Math.Min(w, h);
        var scale = 224f / shortEdge;
        var targetW = shortEdge == w ? 224 : Math.Max(224, (int)Math.Round(w * scale));
        var targetH = shortEdge == h ? 224 : Math.Max(224, (int)Math.Round(h * scale));
        var sampling = new SKSamplingOptions(SKCubicResampler.Mitchell);
        using var resized = bitmap.Resize(new SKImageInfo(targetW, targetH), sampling);
        if (!ReferenceEquals(resized, bitmap))
            bitmap.Dispose();

        var left = (resized.Width - 224) / 2;
        var top = (resized.Height - 224) / 2;

        var pixels = new float[1 * 3 * 224 * 224];
        for (var y = 0; y < 224; y++)
        {
            for (var x = 0; x < 224; x++)
            {
                var color = resized.GetPixel(left + x, top + y);
                var i = y * 224 + x;
                pixels[i] = (color.Red / 255f - Mean[0]) / Std[0];
                pixels[224 * 224 + i] = (color.Green / 255f - Mean[1]) / Std[1];
                pixels[2 * 224 * 224 + i] = (color.Blue / 255f - Mean[2]) / Std[2];
            }
        }
        resized.Dispose();
        return pixels;
    }

    /// <summary>
    /// EXIF transpose. SkiaSharp 4.x exposes only <c>SKCodec.EncodedOrigin</c>
    /// (no SKExifOrientation/SKBitmapRotation helpers): rotations are done with
    /// a canvas, the mirror-only orientations (2/4/5/7) are approximated with
    /// the same rotation - a mirrored frame does not change the CLIP style.
    /// </summary>
    private static SKBitmap ApplyExifOrientation(SKCodec codec, SKBitmap bitmap)
    {
        var degrees = codec.EncodedOrigin switch
        {
            SKEncodedOrigin.BottomRight => 180,   // EXIF 3
            SKEncodedOrigin.RightTop => 90,       // EXIF 6
            SKEncodedOrigin.LeftBottom => 270,    // EXIF 8
            SKEncodedOrigin.LeftTop => 270,       // EXIF 5 (approx)
            SKEncodedOrigin.RightBottom => 90,    // EXIF 7 (approx)
            _ => 0,                              // 1, 2, 4: no rotation needed
        };
        if (degrees == 0)
            return bitmap;

        var swap = degrees is 90 or 270;
        var dstW = swap ? bitmap.Height : bitmap.Width;
        var dstH = swap ? bitmap.Width : bitmap.Height;
        using var surface = SKSurface.Create(new SKImageInfo(dstW, dstH));
        var canvas = surface.Canvas;
        switch (degrees)
        {
            case 90: canvas.Translate(dstW, 0); break;
            case 180: canvas.Translate(dstW, dstH); break;
            default: canvas.Translate(0, dstH); break;
        }
        canvas.RotateDegrees(degrees);
        canvas.DrawBitmap(bitmap, 0f, 0f, new SKSamplingOptions(SKCubicResampler.Mitchell), null);

        using var snapshot = surface.Snapshot();
        var rotated = SKBitmap.FromImage(snapshot);
        bitmap.Dispose();
        return rotated;
    }

    private static double[] Softmax(double[] logits)
    {
        var max = logits.Max();
        var sum = 0.0;
        var result = new double[logits.Length];
        for (var i = 0; i < logits.Length; i++)
        {
            result[i] = Math.Exp(logits[i] - max);
            sum += result[i];
        }
        for (var i = 0; i < result.Length; i++)
            result[i] /= sum;
        return result;
    }
}
