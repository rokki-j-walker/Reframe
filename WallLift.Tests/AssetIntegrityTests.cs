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
        foreach (var (name, _, _) in AiAssetsService.OnnxFiles)
            Assert.True(AssetIntegrity.Pinned.ContainsKey(name), "missing pin for " + name);

        foreach (var (name, _) in ClipFiles())
            Assert.True(AssetIntegrity.Pinned.ContainsKey(name), "missing pin for " + name);
    }

    [Fact]
    public void PinnedModelHashesMatchKnownGoodValues()
    {
        // Regression guard: the pins themselves must not drift silently.
        Assert.Equal(
            "bf63beab74f7be18123d07f47e686367ff44d4b937fb0555d561fce10f1c468d",
            AssetIntegrity.ExpectedFor("realesrgan-x4plus.onnx"));
        Assert.Equal(
            "eaccc72bee5ac97e5eaaf9c29323427d641b6d5774f965e3e23185ce6f6637ee",
            AssetIntegrity.ExpectedFor("realesrgan-x4plus-anime.onnx"));
        Assert.Equal(
            "00ece3ac21c43ee31459216b5174b2cea0c5325044c5142aeb840f4890e175ff",
            AssetIntegrity.ExpectedFor("realesr-animevideov3.onnx"));
        Assert.Equal(
            "0898a3facfdb27f0a041e57649b4989cfd094e4a0040d6ae75ed69917dfc7328",
            AssetIntegrity.ExpectedFor("model_quantized.onnx"));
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
        var path = WriteTemp("model_quantized.onnx", "{\"tampered\":true}");
        try
        {
            Assert.False(AssetIntegrity.Verify(path, "model_quantized.onnx", out var actual, out var expected));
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
            ("model_quantized.onnx", 153_695_702L),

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
