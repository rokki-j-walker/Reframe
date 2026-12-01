using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

namespace WallLift.Services;

/// <summary>
/// Pinned SHA256 checksums for every downloaded AI asset (SEC-01).
///
/// Sources:
/// - Real-ESRGAN archives: hashed from the official release assets
///   (GitHub reports no digest for these older uploads).
/// - Style analyzer: GitHub release asset digest.
/// - CLIP: HuggingFace LFS oid for pytorch_model.bin, hashed files for the
///   rest (all from openai/clip-vit-base-patch32@main).
///
/// Verification is fail-closed: a mismatch aborts the download/extract flow
/// and is reported to the user and the log.
/// </summary>
public static class AssetIntegrity
{
    /// <summary>File name → pinned SHA256 (lower-case hex).</summary>
    public static readonly IReadOnlyDictionary<string, string> Pinned =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // github.com/xinntao/Real-ESRGAN-ncnn-vulkan/releases/tag/v0.2.0
            [AiAssetsService.RuntimeAsset] =
                "1bbbdb12d470af80b035c773682e144c6c2f6ece9210832a289af0a48ce3fa9a",

            // github.com/xinntao/Real-ESRGAN/releases/tag/v0.2.5.0
            [AiAssetsService.ModelsAsset] =
                "abc02804e17982a3be33675e4d471e91ea374e65b70167abc09e31acb412802d",

            // github.com/rokki-j-walker/WallLift/releases/tag/v0.1.4 (asset digest)
            [AiAssetsService.StyleAnalyzerAsset] =
                "3f6a4095d633ce9a2532a46c067d5a1d98759577a70739df5430e4732b872c5e",

            // huggingface.co/openai/clip-vit-base-patch32@main
            ["config.json"] =
                "b575ef3c36f2a057fa19e221650105052d61cc9c1a972ec15019c6261ec98770",
            ["preprocessor_config.json"] =
                "910e70b3956ac9879ebc90b22fb3bc8a75b6a0677814500101a4c072bd7857bd",
            ["tokenizer_config.json"] =
                "34b7336e4bee12e0a9730eaf5189f582ef3c3eea5027f65730e5717256755aad",
            ["special_tokens_map.json"] =
                "f8c0d6c39aee3f8431078ef6646567b0aba7f2246e9c54b8b99d55c22b707cbf",
            ["merges.txt"] =
                "f526393189112391ce6f9795d4695f704121ce452c3aad1f5335cc41337eba85",
            ["vocab.json"] =
                "5047b556ce86ccaf6aa22b3ffccfc52d391ea4accdab9c2f2407da5b742d4363",
            ["tokenizer.json"] =
                "b556ac8c99757ffb677208af34bc8c6721572114111a6e0aaf5fa69ff0b8d842",
            ["pytorch_model.bin"] =
                "a63082132ba4f97a80bea76823f544493bffa8082296d62d71581a4feff1576f",

            // Files extracted from the pinned archives above (SEC-04): a
            // tampered exe/model after extraction must be caught as well.
            // realesrgan-ncnn-vulkan-v0.2.0-windows.zip
            ["realesrgan-ncnn-vulkan.exe"] =
                "07e49f7cbb4ede01ae4dd4c399d3a7e5846e3d2085c3128eff881e55cb7b1a0c",
            // realesrgan-ncnn-vulkan-20220424-windows.zip
            ["realesrgan-x4plus.bin"] =
                "713ee713b0353afaa27976f0563a64a5043bd70b9bd8936c2e26e25ebcdbcddf",
            ["realesrgan-x4plus.param"] =
                "35330ececcea33b6c397a72548e788d5d53becee4734c50b7fada36e89f10a86",
            ["realesrgan-x4plus-anime.bin"] =
                "fe01c269cfd10cdef8e018ab66ebe750cf79c7af4d1f9c16c737e1295229bacc",
            ["realesrgan-x4plus-anime.param"] =
                "2b8fb6e0ae4d2d85704ca08c119a2f5ea40add4f2ecd512eb7f4cd44b6127ed4",
            ["realesr-animevideov3-x2.bin"] =
                "548a36f9c3f4ab8da56cd3b13badf23968bee207b396dad14d04b830e5f2ab2d",
            ["realesr-animevideov3-x2.param"] =
                "b88ff4f00ebf019a7fdac17fdd45a7fd3665d37509efc5baf2e4da2e24420a04",
            ["realesr-animevideov3-x3.bin"] =
                "548a36f9c3f4ab8da56cd3b13badf23968bee207b396dad14d04b830e5f2ab2d",
            ["realesr-animevideov3-x3.param"] =
                "d1a5755008791d09b57e3425fc9dd0bd26b00fdf79c606210bc0e693f8230881",
            ["realesr-animevideov3-x4.bin"] =
                "548a36f9c3f4ab8da56cd3b13badf23968bee207b396dad14d04b830e5f2ab2d",
            ["realesr-animevideov3-x4.param"] =
                "850a248e7c14c27e5bd8cf7265113a9441036a7db63963bb8aa5169d788a435e",
            // WallLift-style-analyzer-0.1.4-windows-x64.zip
            ["walllift-style-analyzer.exe"] =
                "21307a7b2273b8dcd2359da4a858996e15ec4bf559b16d72c6cc252b735c1ba0",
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
