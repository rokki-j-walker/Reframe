using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// PERF-06: background, cancellable Verify over the ONNX model assets.
/// The custom-exe cases (AI-02/AI-03) retired together with the external
/// upscaler (Этап 2) — every model is one pinned file in our own folder.
/// Runs in an APPDATA sandbox so the real installation is never touched.
/// </summary>
[Collection(SandboxCollection.Name)]
public class VerifyAsyncTests : IDisposable
{
    private static readonly string? RealAppData = Environment.GetEnvironmentVariable("APPDATA");
    private readonly string _sandbox;

    public VerifyAsyncTests()
    {
        LocalizationService.Load("en");
        _sandbox = Path.Combine(Path.GetTempPath(), "walllift_verify_" + Guid.NewGuid().ToString("N"));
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
    public void VerifyCounterReportsProgressAndHonoursCancellation()
    {
        var reports = new List<long>();
        var progress = new SynchronousProgress(p => reports.Add(p.Done));

        var counter = new AiAssetsService.VerifyCounter(progress, CancellationToken.None);
        counter.Step();
        counter.Step();
        counter.Step();

        Assert.Equal(new long[] { 1, 2, 3 }, reports);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelled = new AiAssetsService.VerifyCounter(null, cts.Token);
        Assert.Throws<OperationCanceledException>(() => cancelled.Step());
    }

    [Fact]
    public void VerifyAllThrowsWhenAlreadyCancelled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(
            () => AiAssetsService.VerifyAll(deep: false, progress: null, token: cts.Token));
    }

    [Fact]
    public void VerifyAllWithoutArgumentsStillWorks()
    {
        var (ok, messages) = AiAssetsService.VerifyAll(deep: false);
        Assert.NotNull(messages);
        // Assets are not installed in this sandbox, so ok is false; the
        // point is that no exception escapes.
        Assert.False(ok);
    }

    [Fact]
    public void QuickVerifyReportsThePinnedSourceWithoutHashing()
    {
        // Size-valid stand-in for one model: a quick pass shows where the
        // file comes from and which hash is pinned, and never claims a match.
        CreateModelFile("realesr-animevideov3.onnx", 2_495_473);

        var (ok, messages) = AiAssetsService.VerifyAll(deep: false);

        var text = string.Join("\n", messages);
        Assert.Contains("huggingface.co/tidus2102", text);
        Assert.Contains("00ece3ac", text); // the pinned hash is quoted
        Assert.DoesNotContain("SHA256 matches", text);
        Assert.False(ok); // the other two models are absent
    }

    [Fact]
    public void DeepVerifyDetectsATamperedModel()
    {
        // Right size, wrong bytes: only hashing sees this (SEC-06).
        CreateModelFile("realesr-animevideov3.onnx", 2_495_473);

        var (ok, messages) = AiAssetsService.VerifyAll(deep: true);

        Assert.False(ok);
        var text = string.Join("\n", messages);
        Assert.Contains("SHA256", text);
        Assert.Contains("realesr-animevideov3.onnx", text);
        Assert.Contains(messages, m => !m.Ok && m.Key == "assets.check.hash_bad");
    }

    private void CreateModelFile(string name, long size)
    {
        Directory.CreateDirectory(AiAssetsService.OnnxModelDir);
        using var stream = new FileStream(
            Path.Combine(AiAssetsService.OnnxModelDir, name), FileMode.Create, FileAccess.Write);
        stream.SetLength(size); // sparse, cheap
    }

    /// <summary>IProgress that records synchronously (xunit has no async plumbing).</summary>
    private sealed class SynchronousProgress : IProgress<AssetProgress>
    {
        private readonly Action<AssetProgress> _handler;
        public SynchronousProgress(Action<AssetProgress> handler) => _handler = handler;
        public void Report(AssetProgress value) => _handler(value);
    }
}
