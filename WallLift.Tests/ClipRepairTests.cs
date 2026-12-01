using System;
using System.IO;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// SEC-06: a corrupt-but-full-length CLIP file must be detected by a deep
/// check and deleted so Download can repair it, instead of blocking forever.
/// Runs in an APPDATA sandbox so the user's real CLIP model is never touched.
/// </summary>
[Collection(SandboxCollection.Name)]
public class ClipRepairTests : IDisposable
{
    private static readonly string? RealAppData = Environment.GetEnvironmentVariable("APPDATA");
    private readonly string _sandbox;

    public ClipRepairTests()
    {
        LocalizationService.Load("en");
        _sandbox = Path.Combine(Path.GetTempPath(), "walllift_clip_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_sandbox);
        Environment.SetEnvironmentVariable("APPDATA", _sandbox);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("APPDATA", RealAppData);
        try { Directory.Delete(_sandbox, true); } catch { }
        LocalizationService.Load("en");
    }

    private static string ClipDir
    {
        get
        {
            var dir = AiAssetsService.ClipModelDir;
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    private const string FileName = "config.json"; // 4 186 bytes, pinned

    [Fact]
    public void SizeOnlyCheckCannotSeeCorruption_ButDeepCan()
    {
        try
        {
            // All eight CLIP files present with the right sizes; config.json
            // carries the correct length but the wrong content — exactly the
            // SEC-06 blind spot.
            CreateAllClipFiles(brokenConfig: true);

            Assert.True(AiAssetsService.IsClipModelAvailable(deep: false),
                "size-only check must not detect corruption (documents the blind spot)");
            Assert.False(AiAssetsService.IsClipModelAvailable(deep: true),
                "deep check must detect the corrupt file");
        }
        finally
        {
            CleanupClipFiles();
        }
    }

    /// <summary>Creates all CLIP files at their pinned sizes (sparse, cheap).</summary>
    private static void CreateAllClipFiles(bool brokenConfig)
    {
        foreach (var (name, size) in ClipFileSizes())
        {
            var path = Path.Combine(ClipDir, name);
            if (brokenConfig && name == "config.json")
            {
                File.WriteAllText(path, new string('x', (int)size));
                continue;
            }
            using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
            stream.SetLength(size);
        }
    }

    private static (string Name, long Size)[] ClipFileSizes() => new[]
    {
        ("config.json", 4186L), ("preprocessor_config.json", 316L),
        ("tokenizer_config.json", 592L), ("special_tokens_map.json", 389L),
        ("merges.txt", 524657L), ("vocab.json", 862328L),
        ("tokenizer.json", 2224041L), ("pytorch_model.bin", 605247071L),
    };

    private static void CleanupClipFiles()
    {
        foreach (var (name, _) in ClipFileSizes())
        {
            try { File.Delete(Path.Combine(ClipDir, name)); } catch { }
        }
    }

    [Fact]
    public void CorruptFileIsDeletedSoDownloadCanRepairIt()
    {
        var path = Path.Combine(ClipDir, FileName);
        try
        {
            File.WriteAllText(path, new string('x', 4186));

            var state = AiAssetsService.PrepareClipFile(path, FileName);

            Assert.Equal(AiAssetsService.ClipFileState.Removed, state);
            Assert.False(File.Exists(path), "corrupt file must be gone so a fresh copy can be fetched");
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public void UnknownNamesAreNeverDeleted()
    {
        var path = Path.Combine(ClipDir, "not-a-clipped-file.bin");
        try
        {
            File.WriteAllText(path, "some data");

            var state = AiAssetsService.PrepareClipFile(path, "not-a-clipped-file.bin");

            Assert.Equal(AiAssetsService.ClipFileState.Unknown, state);
            Assert.True(File.Exists(path), "files without a pinned hash must never be deleted");
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public void MissingFileReportsMissing()
    {
        var path = Path.Combine(ClipDir, "definitely-not-here.json");
        TryDelete(path);
        Assert.Equal(AiAssetsService.ClipFileState.Missing,
            AiAssetsService.PrepareClipFile(path, "definitely-not-here.json"));
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
