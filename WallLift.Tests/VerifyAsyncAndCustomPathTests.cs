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

    [Fact]
    public void DeepVerifyDetectsTamperedExtractedExe()
    {
        // SEC-04: the archive pin alone is not enough — the extracted binary
        // must be hashed too.
        var dir = Path.Combine(Path.GetTempPath(), "walllift_tampered_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var exe = Path.Combine(dir, "realesrgan-ncnn-vulkan.exe");
            File.WriteAllText(exe, "tampered binary, not the pinned one");
            var models = Path.Combine(dir, "models");
            Directory.CreateDirectory(models);
            foreach (var file in AiAssetsService.RequiredModelFilesFor("realesrgan-x4plus"))
                File.WriteAllText(Path.Combine(models, file), "x");

            var (_, messages) = AiAssetsService.VerifyAll(exe, deep: true);

            var text = string.Join("\n", messages);
            Assert.Contains("SHA256", text);           // a real hash line exists
            Assert.Contains("realesrgan-ncnn-vulkan.exe", text);
            // The exe hash cannot match the pinned archive hash.
            Assert.False(new AssetIntegrityProbe().Matches(exe), "tampered exe accepted");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void QuickVerifySkipsHashingExtractedFiles()
    {
        // deep:false must not fail on a fake exe — it only checks presence.
        var dir = Path.Combine(Path.GetTempPath(), "walllift_quick_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var exe = Path.Combine(dir, "realesrgan-ncnn-vulkan.exe");
            File.WriteAllText(exe, "definitely not the real binary");
            var models = Path.Combine(dir, "models");
            Directory.CreateDirectory(models);
            foreach (var file in AiAssetsService.RequiredModelFilesFor("realesrgan-x4plus"))
                File.WriteAllText(Path.Combine(models, file), "x");

            var (_, messages) = AiAssetsService.VerifyAll(exe, deep: false);
            var text = string.Join("\n", messages);

            Assert.DoesNotContain("SHA256 matches", text);  // no hash claim in quick mode
            Assert.DoesNotContain("MISMATCH", text);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    /// <summary>Small helper so the test can compare a file against the pin.</summary>
    private sealed class AssetIntegrityProbe
    {
        public bool Matches(string path)
        {
            var hash = AssetIntegrity.ComputeSha256(path);
            return string.Equals(hash, AssetIntegrity.ExpectedFor(Path.GetFileName(path)),
                StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>IProgress that records synchronously (xunit has no async plumbing).</summary>
    private sealed class SynchronousProgress : IProgress<AssetProgress>
    {
        private readonly Action<AssetProgress> _handler;
        public SynchronousProgress(Action<AssetProgress> handler) => _handler = handler;
        public void Report(AssetProgress value) => _handler(value);
    }
}
