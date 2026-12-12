using System;
using System.IO;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// SEC-07: an explicit Download must repair size-valid but corrupted pinned
/// ONNX models instead of reporting them as present (Этап 2: the upscaler
/// models replaced the exe + ncnn archives). Runs in an APPDATA sandbox so
/// the real installation is never touched.
/// </summary>
[Collection(SandboxCollection.Name)]
public class PinnedInstallRepairTests : IDisposable
{
    private static readonly string? RealAppData = Environment.GetEnvironmentVariable("APPDATA");
    private readonly string _sandbox;

    public PinnedInstallRepairTests()
    {
        LocalizationService.Load("en");
        _sandbox = Path.Combine(Path.GetTempPath(), "walllift_pinned_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_sandbox);
        Environment.SetEnvironmentVariable("APPDATA", _sandbox);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("APPDATA", RealAppData);
        try { Directory.Delete(_sandbox, true); } catch { }
        LocalizationService.Load("en");
    }

    [Fact]
    public void CorruptModelFileIsDropped()
    {
        var path = RealEsrganUpscaler.ModelPathFor("realesrgan-x4plus");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Right name, right presence — but the content does not match the pin.
        File.WriteAllText(path, "corrupt but present model file");

        Assert.False(AiAssetsService.IsOnnxAvailable(deep: false),
            "a corrupt model must not be reported as available");

        var removed = AiAssetsService.PreparePinnedInstall(out var realRemoved);
        Assert.Equal(1, removed);
        Assert.Equal(1, realRemoved);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void AllCorruptModelFilesAreDropped()
    {
        foreach (var (name, _, _) in AiAssetsService.OnnxFiles)
        {
            var path = Path.Combine(AiAssetsService.OnnxModelDir, name);
            Directory.CreateDirectory(AiAssetsService.OnnxModelDir);
            File.WriteAllText(path, "not the pinned model");
        }

        var removed = AiAssetsService.PreparePinnedInstall(out var realRemoved);
        Assert.Equal(AiAssetsService.OnnxFiles.Length, removed);
        Assert.Equal(AiAssetsService.OnnxFiles.Length, realRemoved);
        Assert.Empty(Directory.GetFiles(AiAssetsService.OnnxModelDir));
    }

    [Fact]
    public void UnpinnedFilesAreNeverTouched()
    {
        Directory.CreateDirectory(AiAssetsService.OnnxModelDir);
        var custom = Path.Combine(AiAssetsService.OnnxModelDir, "my-custom-model.onnx");
        File.WriteAllText(custom, "user data");

        Assert.Equal(0, AiAssetsService.PreparePinnedInstall(out _));
        Assert.True(File.Exists(custom));
    }

    [Fact]
    public void NothingPresentReportsNothingToRepair()
    {
        // No installation at all: nothing to remove, and the shallow check
        // still reports "missing" so Download proceeds.
        Assert.Equal(0, AiAssetsService.PreparePinnedInstall(out _));
        Assert.False(AiAssetsService.IsOnnxAvailable());
    }
}
