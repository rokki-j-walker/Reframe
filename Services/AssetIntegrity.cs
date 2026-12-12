using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

namespace WallLift.Services;

/// <summary>
/// Pinned SHA256 checksums for every downloaded AI asset (SEC-01).
///
/// Sources:
/// - CLIP: HuggingFace LFS oid (= sha256) of the quantized ONNX model
///   from Xenova/clip-vit-base-patch32 (onnx/model_quantized.onnx).
/// - Upscaler models (Этап 2): sha256 of the official Real-ESRGAN weights
///   exported to ONNX, as served from the pinned URLs in AiAssetsService
///   (thisismert/real-esrgan-onnx, tidus2102/Real-ESRGAN).
///
/// Verification is fail-closed: a mismatch aborts the download flow
/// and is reported to the user and the log.
/// </summary>
public static class AssetIntegrity
{
    /// <summary>File name → pinned SHA256 (lower-case hex).</summary>
    public static readonly IReadOnlyDictionary<string, string> Pinned =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // huggingface.co/Xenova/clip-vit-base-patch32 (onnx/model_quantized.onnx)
            ["model_quantized.onnx"] =
                "0898a3facfdb27f0a041e57649b4989cfd094e4a0040d6ae75ed69917dfc7328",

            // The in-process upscaler's models (Этап 2): official weights
            // exported to ONNX — fp32, dynamic HxW, same bytes the golden
            // test compares against the ncnn reference.
            ["realesrgan-x4plus.onnx"] =
                "bf63beab74f7be18123d07f47e686367ff44d4b937fb0555d561fce10f1c468d",
            ["realesrgan-x4plus-anime.onnx"] =
                "eaccc72bee5ac97e5eaaf9c29323427d641b6d5774f965e3e23185ce6f6637ee",
            ["realesr-animevideov3.onnx"] =
                "00ece3ac21c43ee31459216b5174b2cea0c5325044c5142aeb840f4890e175ff",
        };

    public static string? ExpectedFor(string fileName)
        => Pinned.TryGetValue(fileName, out var hash) ? hash : null;

    public static string ComputeSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    /// <summary>
    /// Verify <paramref name="path"/> against the pinned hash of
    /// <paramref name="fileName"/>. Unknown files are rejected (fail closed)
    /// unless <paramref name="requirePin"/> is false.
    /// </summary>
    public static bool Verify(string path, string fileName, out string actual, out string? expected)
    {
        actual = "";
        expected = ExpectedFor(fileName);

        if (!File.Exists(path))
        {
            LogService.Error($"Asset integrity: file missing for {fileName}: {path}");
            return false;
        }

        try
        {
            actual = ComputeSha256(path);
        }
        catch (Exception ex)
        {
            LogService.Error($"Asset integrity: failed to hash {path}", ex);
            return false;
        }

        if (expected is null)
        {
            // No pin on record: never silently accept.
            LogService.Error($"Asset integrity: no pinned checksum for {fileName}");
            return false;
        }

        var ok = string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
        if (ok)
        {
            LogService.Info($"Asset integrity OK: {fileName} sha256={actual}");
        }
        else
        {
            LogService.Error($"Asset integrity FAILED for {fileName}: " +
                             $"expected {expected}, got {actual} ({path})");
        }

        return ok;
    }

    /// <summary>Throws when verification fails; used right after a download.</summary>
    public static void EnsureVerified(string path, string fileName)
    {
        if (Verify(path, fileName, out _, out var expected)) return;
        throw new UserMessageException("assets.error.hash_mismatch",
            ("name", fileName), ("expected", expected ?? "?"));
    }
}
