using System;
using System.IO;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// SEC-07: an explicit Download must repair size-valid but corrupted pinned
/// files (exe/models/style analyzer) instead of reporting them as present.
/// Runs in an APPDATA sandbox so the real installation is never touched.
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
    public void CorruptSizeValidExeIsDropped()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(AiAssetsService.RealEsrganExe)!);
        // Right name, right presence — but the content does not match the pin.
        File.WriteAllText(AiAssetsService.RealEsrganExe, "corrupt but plausibly sized binary");

        Assert.False(AiAssetsService.IsRealEsrganAvailable(deep: false),
            "a corrupt exe must not be reported as available");

        var removed = AiAssetsService.PreparePinnedInstall(includeStyleAnalysis: true, out var realRemoved);
        Assert.Equal(1, removed);
        Assert.Equal(1, realRemoved);
        Assert.False(File.Exists(AiAssetsService.RealEsrganExe));
    }

    [Fact]
    public void CorruptModelFilesAreDropped()
    {
        var models = Path.Combine(Path.GetDirectoryName(AiAssetsService.RealEsrganExe)!, "models");
        Directory.CreateDirectory(models);
        foreach (var name in AiAssetsService.RequiredModelFilesFor("realesrgan-x4plus"))
            File.WriteAllText(Path.Combine(models, name), "not the pinned model");

        var removed = AiAssetsService.PreparePinnedInstall(includeStyleAnalysis: true, out var realRemoved);
        Assert.Equal(2, removed);
        Assert.Equal(2, realRemoved);
        Assert.Empty(Directory.GetFiles(models));
    }

    [Fact]
    public void UnpinnedFilesAreNeverTouched()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(AiAssetsService.RealEsrganExe)!);
        var custom = Path.Combine(Path.GetDirectoryName(AiAssetsService.RealEsrganExe)!, "my-custom-tool.dll");
        File.WriteAllText(custom, "user data");

        Assert.Equal(0, AiAssetsService.PreparePinnedInstall(includeStyleAnalysis: true, out _));
        Assert.True(File.Exists(custom));
    }

    [Fact]
    public void NothingPresentReportsNothingToRepair()
    {
        // No installation at all: nothing to remove, and the shallow check
        // still reports "missing" so Download proceeds.
        Assert.Equal(0, AiAssetsService.PreparePinnedInstall(includeStyleAnalysis: true, out _));
        Assert.False(AiAssetsService.IsRealEsrganAvailable());
    }

    // ---- SEC-08: scope -------------------------------------------------

    [Fact]
    public void StyleAnalyzerSurvivesDownloadWithoutStyleScope()
    {
        // SEC-08: an AI-upscale-only download must never delete the style
        // analyzer — it is outside its scope and is not re-downloaded.
        Directory.CreateDirectory(Path.GetDirectoryName(AiAssetsService.StyleAnalyzerExe)!);
        File.WriteAllText(AiAssetsService.StyleAnalyzerExe, "corrupt style analyzer");

        var removed = AiAssetsService.PreparePinnedInstall(includeStyleAnalysis: false, out var realRemoved);

        Assert.Equal(0, removed);
        Assert.Equal(0, realRemoved);
        Assert.True(File.Exists(AiAssetsService.StyleAnalyzerExe),
            "the style analyzer must survive a download without style scope");
    }

    [Fact]
    public void StyleAnalyzerIsDroppedInsideStyleScope()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(AiAssetsService.StyleAnalyzerExe)!);
        File.WriteAllText(AiAssetsService.StyleAnalyzerExe, "corrupt style analyzer");

        var removed = AiAssetsService.PreparePinnedInstall(includeStyleAnalysis: true, out var realRemoved);

        Assert.Equal(1, removed);
        Assert.True(realRemoved == 0,
            $"a style-only repair must not count as real-scope damage, got {realRemoved}");
        Assert.False(File.Exists(AiAssetsService.StyleAnalyzerExe));
    }

    [Fact]
    public void StyleOnlyRepairDoesNotCountAsRealRemoved()
    {
        // SEC-08: realRemoved drives the runtime re-download in
        // DownloadMissingAsync — a style-only repair must keep it at 0.
        Directory.CreateDirectory(Path.GetDirectoryName(AiAssetsService.StyleAnalyzerExe)!);
        File.WriteAllText(AiAssetsService.StyleAnalyzerExe, "corrupt style analyzer");

        AiAssetsService.PreparePinnedInstall(includeStyleAnalysis: true, out var realRemoved);

        Assert.Equal(0, realRemoved);
    }
}
