using System.IO;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// AI-01: preflight must validate the model the user actually selected,
/// including the scale-dependent video model.
/// </summary>
public class AiModelPreflightTests
{
    [Theory]
    [InlineData("realesrgan-x4plus", 4)]
    [InlineData("realesrgan-x4plus", 2)]
    [InlineData("realesrgan-x4plus-anime", 4)]
    [InlineData("realesrnet-x4plus", 4)]
    [InlineData("custom-model", 4)]
    public void PlainModelsUseNameBasedFiles(string model, int scale)
    {
        var files = AiAssetsService.RequiredModelFilesFor(model, scale);
        Assert.Equal(new[] { model + ".bin", model + ".param" }, files);
    }

    [Theory]
    [InlineData(2, "realesr-animevideov3-x2")]
    [InlineData(3, "realesr-animevideov3-x3")]
    [InlineData(4, "realesr-animevideov3-x4")]
    public void VideoModelSelectsScaleSpecificFiles(int scale, string expectedBase)
    {
        var files = AiAssetsService.RequiredModelFilesFor("realesr-animevideov3", scale);
        Assert.Equal(new[] { expectedBase + ".bin", expectedBase + ".param" }, files);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(9)]
    public void InvalidScaleFallsBackToX4(int scale)
    {
        var files = AiAssetsService.RequiredModelFilesFor("realesr-animevideov3", scale);
        Assert.Equal(new[] { "realesr-animevideov3-x4.bin", "realesr-animevideov3-x4.param" }, files);
    }

    [Fact]
    public void NullModelFallsBackToDefault()
    {
        var files = AiAssetsService.RequiredModelFilesFor(null);
        Assert.Equal(new[] { "realesrgan-x4plus.bin", "realesrgan-x4plus.param" }, files);
    }

    [Fact]
    public void PreflightAcceptsSelectedModelWhenFilesExist()
    {
        var dir = CreateModelDir("realesrgan-x4plus-anime.bin", "realesrgan-x4plus-anime.param",
            "realesrgan-x4plus.bin", "realesrgan-x4plus.param");
        try
        {
            var exe = Path.Combine(dir, "tool.exe");
            File.WriteAllText(exe, "x");

            // Selected anime model present.
            Assert.True(AiAssetsService.HasModelsFor(exe, "realesrgan-x4plus-anime", 4));
            // Default model present too.
            Assert.True(AiAssetsService.HasModelsFor(exe, "realesrgan-x4plus", 4));
            // A model that is not installed must fail even though default is.
            Assert.False(AiAssetsService.HasModelsFor(exe, "realesr-animevideov3", 4));
            Assert.False(AiAssetsService.HasModelsFor(exe, "realesrnet-x4plus", 4));
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [Fact]
    public void PreflightHonoursScaleForVideoModel()
    {
        // Only the x2 variant is installed: scale 2 passes, scale 4 fails.
        var dir = CreateModelDir("realesr-animevideov3-x2.bin", "realesr-animevideov3-x2.param");
        try
        {
            var exe = Path.Combine(dir, "tool.exe");
            File.WriteAllText(exe, "x");

            Assert.True(AiAssetsService.HasModelsFor(exe, "realesr-animevideov3", 2));
            Assert.False(AiAssetsService.HasModelsFor(exe, "realesr-animevideov3", 4));
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [Fact]
    public void EmptyModelFileIsRejected()
    {
        var dir = CreateModelDir();
        File.WriteAllBytes(Path.Combine(dir, "models", "realesrgan-x4plus.bin"), System.Array.Empty<byte>());
        File.WriteAllText(Path.Combine(dir, "models", "realesrgan-x4plus.param"), "x");
        try
        {
            var exe = Path.Combine(dir, "tool.exe");
            File.WriteAllText(exe, "x");
            Assert.False(AiAssetsService.HasModelsFor(exe, "realesrgan-x4plus", 4));
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [Fact]
    public void MissingModelsFolderIsRejected()
    {
        var dir = Path.Combine(Path.GetTempPath(), "walllift_preflight_" + System.Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var exe = Path.Combine(dir, "tool.exe");
            File.WriteAllText(exe, "x");
            Assert.False(AiAssetsService.HasModelsFor(exe, "realesrgan-x4plus", 4));
            Assert.False(AiAssetsService.HasModelsFor(null));
            Assert.False(AiAssetsService.HasModelsFor(""));
        }
        finally
        {
            TryDelete(dir);
        }
    }

    private static string CreateModelDir(params string[] modelFiles)
    {
        var dir = Path.Combine(Path.GetTempPath(), "walllift_preflight_" + System.Guid.NewGuid().ToString("N"));
        var models = Path.Combine(dir, "models");
        Directory.CreateDirectory(models);
        foreach (var file in modelFiles)
            File.WriteAllText(Path.Combine(models, file), "x");
        return dir;
    }

    private static void TryDelete(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { }
    }
}
