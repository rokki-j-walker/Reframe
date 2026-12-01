using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using WallLift.Models;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// AI-02 (custom exe path) and PERF-06 (background, cancellable Verify).
/// </summary>
public class VerifyAsyncAndCustomPathTests : IDisposable
{
    public VerifyAsyncAndCustomPathTests()
    {
        LocalizationService.Load("en");
    }

    public void Dispose() => LocalizationService.Load("en");

    [Fact]
    public void VerifyReportsCustomExecutablePath()
    {
        var dir = Path.Combine(Path.GetTempPath(), "walllift_customexe_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var exe = Path.Combine(dir, "my-tool.exe");
            File.WriteAllText(exe, "x");
            var models = Path.Combine(dir, "models");
            Directory.CreateDirectory(models);
            foreach (var file in AiAssetsService.RequiredModelFilesFor("realesrgan-x4plus"))
                File.WriteAllText(Path.Combine(models, file), "x");

            var (ok, messages) = AiAssetsService.VerifyAll(exe, deep: false);

            // The report must mention the custom path (AI-02). `ok` is false
            // here only because CLIP/style assets are absent in this sandbox.
            var text = string.Join("\n", messages);
            Assert.Contains(exe, text);
            Assert.DoesNotContain(AiAssetsService.RealEsrganExe, text);
            _ = ok;
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void VerifyAllUsesCustomExeModelsFolder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "walllift_customexe_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // Custom folder has an exe but NO models → must fail even when
            // the default install is complete.
            var exe = Path.Combine(dir, "my-tool.exe");
            File.WriteAllText(exe, "x");

            var (ok, messages) = AiAssetsService.VerifyAll(exe, deep: false);

            Assert.False(ok);
            var text = string.Join("\n", messages);
            Assert.Contains(dir, text);
            Assert.Contains("models", text, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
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
            () => AiAssetsService.VerifyAll(null, deep: false, progress: null, token: cts.Token));
    }

    [Fact]
    public void VerifyAllWithoutArgumentsStillWorks()
    {
        // Backwards-compatible overload used by existing call sites/tests.
        var (ok, messages) = AiAssetsService.VerifyAll(deep: false);
        Assert.NotNull(messages);
        // Assets are not installed in the test sandbox, so ok may be false;
        // the point is that no exception escapes.
        _ = ok;
    }

    /// <summary>IProgress that records synchronously (xunit has no async plumbing).</summary>
    private sealed class SynchronousProgress : IProgress<AssetProgress>
    {
        private readonly Action<AssetProgress> _handler;
        public SynchronousProgress(Action<AssetProgress> handler) => _handler = handler;
        public void Report(AssetProgress value) => _handler(value);
    }
}
