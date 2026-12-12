using System;
using System.IO;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// AI-01: preflight must validate the model the user actually selected —
/// every model is one pinned <c>&lt;model&gt;.onnx</c> file under
/// ai/models/onnx (Этап 2: no external exe, no per-scale .param/.bin).
/// Runs in an APPDATA sandbox so the real installation is never touched.
/// </summary>
[Collection(SandboxCollection.Name)]
public class AiModelPreflightTests : IDisposable
{
    private static readonly string? RealAppData = Environment.GetEnvironmentVariable("APPDATA");
    private readonly string _sandbox;

    public AiModelPreflightTests()
    {
        LocalizationService.Load("en");
        _sandbox = Path.Combine(Path.GetTempPath(), "walllift_preflight_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_sandbox);
        Environment.SetEnvironmentVariable("APPDATA", _sandbox);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("APPDATA", RealAppData);
        try { Directory.Delete(_sandbox, true); } catch { }
        LocalizationService.Load("en");
    }

    [Theory]
    [InlineData("realesrgan-x4plus")]
    [InlineData("realesrgan-x4plus-anime")]
    [InlineData("realesr-animevideov3")]
    public void KnownModelsMapToTheirOnnxFile(string model)
    {
        var path = RealEsrganUpscaler.ModelPathFor(model);
        Assert.Equal(model + ".onnx", Path.GetFileName(path));
        Assert.StartsWith(AiAssetsService.OnnxModelDir, path);
    }

    [Fact]
    public void NullModelFallsBackToDefault()
    {
        Assert.Equal("realesrgan-x4plus.onnx",
            Path.GetFileName(RealEsrganUpscaler.ModelPathFor(null)));
        Assert.Equal("realesrgan-x4plus.onnx",
            Path.GetFileName(RealEsrganUpscaler.ModelPathFor("  ")));
    }

    [Fact]
    public void CustomModelKeepsItsOwnFileName()
    {
        // The dropdown keeps an unknown current value (AI-01) — its file is
        // still just <name>.onnx in our folder.
        Assert.Equal("my-model.onnx",
            Path.GetFileName(RealEsrganUpscaler.ModelPathFor("my-model")));
    }

    [Fact]
    public void PreflightAcceptsOnlyTheSelectedModelWhenFilesExist()
    {
        // Only the anime model is installed.
        var anime = RealEsrganUpscaler.ModelPathFor("realesrgan-x4plus-anime");
        Directory.CreateDirectory(Path.GetDirectoryName(anime)!);
        File.WriteAllText(anime, "present");

        Assert.True(RealEsrganUpscaler.ModelExists("realesrgan-x4plus-anime"));
        // A model that is not installed must fail even though another is.
        Assert.False(RealEsrganUpscaler.ModelExists("realesrgan-x4plus"));
        Assert.False(RealEsrganUpscaler.ModelExists("realesr-animevideov3"));
        Assert.False(RealEsrganUpscaler.ModelExists(null)); // default = x4plus
    }

    [Fact]
    public void EmptyModelFileIsRejected()
    {
        var path = RealEsrganUpscaler.ModelPathFor("realesrgan-x4plus");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        File.WriteAllBytes(path, Array.Empty<byte>());
        Assert.False(RealEsrganUpscaler.ModelExists("realesrgan-x4plus"));

        File.WriteAllText(path, "x");
        Assert.True(RealEsrganUpscaler.ModelExists("realesrgan-x4plus"));
    }
}
