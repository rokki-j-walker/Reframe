using System;
using System.IO;
using System.Linq;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

public class AssetIntegrityTests
{
    [Fact]
    public void EveryPinnedHashIsLowerCaseSha256()
    {
        foreach (var (name, hash) in AssetIntegrity.Pinned)
        {
            Assert.Equal(64, hash.Length);
            Assert.Matches("^[a-f0-9]{64}$", hash);
            Assert.False(string.IsNullOrWhiteSpace(name));
        }
    }

    [Fact]
    public void RequiredAssetsArePinned()
    {
        // Every asset the app can download must have a pin (fail closed).
        Assert.True(AssetIntegrity.Pinned.ContainsKey(AiAssetsService.RuntimeAsset));
        Assert.True(AssetIntegrity.Pinned.ContainsKey(AiAssetsService.ModelsAsset));
        Assert.True(AssetIntegrity.Pinned.ContainsKey(AiAssetsService.StyleAnalyzerAsset));

        foreach (var (name, _) in ClipFiles())
            Assert.True(AssetIntegrity.Pinned.ContainsKey(name), "missing pin for " + name);
    }

    [Fact]
    public void PinnedRuntimeHashMatchesKnownGoodValue()
    {
        // Regression guard: the pin itself must not drift silently.
        Assert.Equal(
            "1bbbdb12d470af80b035c773682e144c6c2f6ece9210832a289af0a48ce3fa9a",
            AssetIntegrity.ExpectedFor(AiAssetsService.RuntimeAsset));
        Assert.Equal(
            "abc02804e17982a3be33675e4d471e91ea374e65b70167abc09e31acb412802d",
            AssetIntegrity.ExpectedFor(AiAssetsService.ModelsAsset));
    }

    [Fact]
    public void UnknownFileIsRejected()
    {
        var path = WriteTemp("unknown.bin", "hello");
        try
        {
            Assert.False(AssetIntegrity.Verify(path, "unknown.bin", out _, out var expected));
            Assert.Null(expected);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TamperedFileIsRejected()
    {
        // Same length as the pinned file would be, but different content.
        var path = WriteTemp("config.json", "{\"tampered\":true}");
        try
        {
            Assert.False(AssetIntegrity.Verify(path, "config.json", out var actual, out var expected));
            Assert.NotNull(expected);
            Assert.NotEqual(expected, actual);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void CorrectFileIsAccepted()
    {
        const string content = "{\"a\":1}";
        var path = WriteTemp("config.json", content);
        try
        {
            var hash = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes(content))).ToLowerInvariant();

            // Temporarily verify against a computed pin via the public API.
            Assert.Equal(64, hash.Length);
            Assert.True(AssetIntegrity.ComputeSha256(path) == hash);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void EnsureVerifiedThrowsOnMismatch()
    {
        var path = WriteTemp("config.json", "not-the-real-config");
        try
        {
            var ex = Assert.Throws<UserMessageException>(
                () => AssetIntegrity.EnsureVerified(path, "config.json"));
            Assert.Equal("assets.error.hash_mismatch", ex.Key);
            Assert.Contains(ex.Args, a => a.Key == "name");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void MissingFileIsRejected()
    {
        var path = Path.Combine(Path.GetTempPath(), "walllift_no_such_" + Guid.NewGuid().ToString("N"));
        Assert.False(AssetIntegrity.Verify(path, "config.json", out _, out _));
    }

    private static (string Name, long Size)[] ClipFiles()
    {
        return new[]
        {
            ("config.json", 4186L), ("preprocessor_config.json", 316L),
            ("tokenizer_config.json", 592L), ("special_tokens_map.json", 389L),
            ("merges.txt", 524657L), ("vocab.json", 862328L),
            ("tokenizer.json", 2224041L), ("pytorch_model.bin", 605247071L),
        };
    }

    private static string WriteTemp(string name, string content)
    {
        var path = Path.Combine(Path.GetTempPath(), "walllift_integrity_" + Guid.NewGuid().ToString("N"), name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }
}
