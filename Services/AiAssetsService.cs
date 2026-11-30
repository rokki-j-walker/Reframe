using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace WallLift.Services;

public readonly record struct AssetProgress(long Done, long Total, string Stage);

public static class AiAssetsService
{
    public const string RuntimeVersion = "v0.2.0";
    public const string ModelsVersion = "v0.2.5.0";
    public const string StyleAnalyzerVersion = "0.1.4";

    public const string RuntimeAsset = "realesrgan-ncnn-vulkan-v0.2.0-windows.zip";
    public const string ModelsAsset = "realesrgan-ncnn-vulkan-20220424-windows.zip";
    public const string StyleAnalyzerAsset = "WallLift-style-analyzer-0.1.4-windows-x64.zip";

    public const string RuntimeUrl =
        "https://github.com/xinntao/Real-ESRGAN-ncnn-vulkan/releases/download/v0.2.0/" + RuntimeAsset;
    public const string ModelsUrl =
        "https://github.com/xinntao/Real-ESRGAN/releases/download/v0.2.5.0/" + ModelsAsset;
    public const string StyleAnalyzerUrl =
        "https://github.com/rokki-j-walker/WallLift/releases/download/v0.1.4/" + StyleAnalyzerAsset;

    public const string ClipRepo = "openai/clip-vit-base-patch32";
    public const string ClipFolderName = "clip-vit-base-patch32";

    private static readonly HttpClient Http = CreateHttpClient();

    public static string AiDir => Path.Combine(SettingsStorage.SettingsDir, "ai");
    public static string ToolsDir => Path.Combine(AiDir, "tools");
    public static string ModelsDir => Path.Combine(AiDir, "models");
    public static string RealEsrganDir => Path.Combine(ToolsDir, "realesrgan-ncnn-vulkan");
    public static string RealEsrganExe => Path.Combine(RealEsrganDir, "realesrgan-ncnn-vulkan.exe");
    public static string ClipModelDir => Path.Combine(ModelsDir, ClipFolderName);
    public static string StyleAnalyzerDir => Path.Combine(ToolsDir, "walllift-style-analyzer");
    public static string StyleAnalyzerExe => Path.Combine(StyleAnalyzerDir, "walllift-style-analyzer.exe");
    public static string StyleAnalyzerVersionFile => Path.Combine(StyleAnalyzerDir, "VERSION");

    private static readonly (string Name, long ExpectedSize)[] ClipFiles =
    {
        ("config.json", 4_190),
        ("preprocessor_config.json", 316),
        ("tokenizer_config.json", 592),
        ("special_tokens_map.json", 389),
        ("merges.txt", 525_000),
        ("vocab.json", 862_000),
        ("tokenizer.json", 2_220_000),
        ("pytorch_model.bin", 605_000_000),
    };

    private static readonly string[] RequiredModelFiles =
    {
        "realesr-animevideov3-x2.bin",
        "realesr-animevideov3-x2.param",
        "realesr-animevideov3-x3.bin",
        "realesr-animevideov3-x3.param",
        "realesr-animevideov3-x4.bin",
        "realesr-animevideov3-x4.param",
        "realesrgan-x4plus-anime.bin",
        "realesrgan-x4plus-anime.param",
        "realesrgan-x4plus.bin",
        "realesrgan-x4plus.param",
    };

    public static long ClipDownloadSize => ClipFiles.Sum(x => x.ExpectedSize);

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("WallLift");
        return client;
    }

    public static bool HasModelsFor(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return false;
        var dir = Path.GetDirectoryName(exePath);
        if (string.IsNullOrEmpty(dir)) return false;
        var models = Path.Combine(dir, "models");
        if (!Directory.Exists(models)) return false;
        // A custom Real-ESRGAN build may contain a subset of the models, so
        // only the default model is required for the preflight check.
        return File.Exists(Path.Combine(models, "realesrgan-x4plus.bin")) &&
               File.Exists(Path.Combine(models, "realesrgan-x4plus.param"));
    }

    public static bool IsRealEsrganAvailable() => VerifyRealEsrgan().Ok;

    public static bool IsClipModelAvailable() => VerifyClip().Ok;

    public static bool IsStyleAnalyzerAvailable() => VerifyStyleAnalyzer().Ok;

    public static (bool Ok, List<string> Messages) VerifyRealEsrgan()
    {
        var messages = new List<string>();
        var ok = true;

        if (!File.Exists(RealEsrganExe) || new FileInfo(RealEsrganExe).Length == 0)
        {
            ok = false;
            messages.Add($"ERROR: Real-ESRGAN executable is missing: {RealEsrganExe}");
        }
        else
        {
            messages.Add("OK: Real-ESRGAN executable");
        }

        var modelsDir = Path.Combine(RealEsrganDir, "models");
        if (!Directory.Exists(modelsDir))
        {
            ok = false;
            messages.Add($"ERROR: Real-ESRGAN models folder is missing: {modelsDir}");
        }
        else
        {
            foreach (var file in RequiredModelFiles)
            {
                var path = Path.Combine(modelsDir, file);
                if (!File.Exists(path) || new FileInfo(path).Length == 0)
                {
                    ok = false;
                    messages.Add($"ERROR: Real-ESRGAN model file is missing or empty: {path}");
                }
            }
            if (ok) messages.Add("OK: Real-ESRGAN model files");
        }

        return (ok, messages);
    }

    public static (bool Ok, List<string> Messages) VerifyClip()
    {
        var messages = new List<string>();
        var ok = true;
        if (!Directory.Exists(ClipModelDir))
            return (false, new List<string> { $"ERROR: CLIP model folder is missing: {ClipModelDir}" });

        foreach (var (name, expectedSize) in ClipFiles)
        {
            var path = Path.Combine(ClipModelDir, name);
            if (!File.Exists(path) || new FileInfo(path).Length < (long)(expectedSize * 0.8))
            {
                ok = false;
                messages.Add($"ERROR: CLIP file is missing or incomplete: {path}");
            }
        }
        if (ok) messages.Add("OK: CLIP model files");
        return (ok, messages);
    }

    public static (bool Ok, List<string> Messages) VerifyStyleAnalyzer()
    {
        var messages = new List<string>();
        var ok = true;

        if (!File.Exists(StyleAnalyzerExe) || new FileInfo(StyleAnalyzerExe).Length == 0)
        {
            ok = false;
            messages.Add($"ERROR: style analyzer executable is missing: {StyleAnalyzerExe}");
        }
        else
        {
            messages.Add("OK: style analyzer executable");
        }

        if (!File.Exists(StyleAnalyzerVersionFile))
        {
            ok = false;
            messages.Add($"ERROR: style analyzer version file is missing: {StyleAnalyzerVersionFile}");
        }
        else
        {
            var version = File.ReadAllText(StyleAnalyzerVersionFile).Trim();
            if (version != StyleAnalyzerVersion)
            {
                ok = false;
                messages.Add($"ERROR: style analyzer version mismatch: {version}, expected {StyleAnalyzerVersion}");
            }
            else
            {
                messages.Add($"OK: style analyzer version {version}");
            }
        }

        return (ok, messages);
    }

    public static (bool Ok, List<string> Messages) VerifyAll()
    {
        var real = VerifyRealEsrgan();
        var clip = VerifyClip();
        var style = VerifyStyleAnalyzer();
        var messages = new List<string>();
        messages.AddRange(real.Messages);
        messages.AddRange(clip.Messages);
        messages.AddRange(style.Messages);
        return (real.Ok && clip.Ok && style.Ok, messages);
    }

    public static async Task DownloadMissingAsync(
        bool includeStyleAnalysis,
        IProgress<AssetProgress>? progress,
        CancellationToken token)
    {
        if (!IsRealEsrganAvailable())
            await DownloadRealEsrganAsync(progress, token);

        if (includeStyleAnalysis)
        {
            if (!IsStyleAnalyzerAvailable())
                await DownloadStyleAnalyzerAsync(progress, token);
            if (!IsClipModelAvailable())
                await DownloadClipAsync(progress, token);
        }
    }

    public static async Task DownloadRealEsrganAsync(IProgress<AssetProgress>? progress, CancellationToken token)
    {
        Directory.CreateDirectory(RealEsrganDir);
        var runtimeArchive = Path.Combine(RealEsrganDir, RuntimeAsset);
        var modelsArchive = Path.Combine(RealEsrganDir, ModelsAsset);

        await DownloadFileAsync(RuntimeUrl, runtimeArchive, "realesrgan", progress, token);
        await DownloadFileAsync(ModelsUrl, modelsArchive, "realesrgan", progress, token);
        VerifyZipArchive(runtimeArchive);
        VerifyZipArchive(modelsArchive);

        var tempDir = Path.Combine(Path.GetTempPath(), "walllift_realesrgan_" + Guid.NewGuid().ToString("N"));
        try
        {
            var runtimeDir = Path.Combine(tempDir, "runtime");
            var modelsDir = Path.Combine(tempDir, "models");
            Directory.CreateDirectory(runtimeDir);
            Directory.CreateDirectory(modelsDir);
            ExtractZipSafe(runtimeArchive, runtimeDir);
            ExtractZipSafe(modelsArchive, modelsDir);

            var exe = Directory.EnumerateFiles(runtimeDir, "realesrgan-ncnn-vulkan.exe", SearchOption.AllDirectories)
                .FirstOrDefault();
            if (exe is null)
                throw new FileNotFoundException("realesrgan-ncnn-vulkan.exe was not found in the runtime archive.");

            CopyDirectoryContents(Path.GetDirectoryName(exe)!, RealEsrganDir);

            var sourceModels = Directory.EnumerateDirectories(modelsDir, "models", SearchOption.AllDirectories)
                .FirstOrDefault();
            if (sourceModels is null)
                throw new DirectoryNotFoundException("The models folder was not found in the Real-ESRGAN models archive.");

            var destinationModels = Path.Combine(RealEsrganDir, "models");
            if (Directory.Exists(destinationModels))
                Directory.Delete(destinationModels, true);
            CopyDirectory(sourceModels, destinationModels);

            var verification = VerifyRealEsrgan();
            if (!verification.Ok)
                throw new InvalidOperationException("Real-ESRGAN verification failed:" + Environment.NewLine +
                                                    string.Join(Environment.NewLine, verification.Messages));
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    public static async Task DownloadClipAsync(IProgress<AssetProgress>? progress, CancellationToken token)
    {
        Directory.CreateDirectory(ClipModelDir);
        var total = ClipDownloadSize;
        long completedBefore = 0;

        foreach (var (name, expectedSize) in ClipFiles)
        {
            token.ThrowIfCancellationRequested();
            var target = Path.Combine(ClipModelDir, name);
            if (File.Exists(target) && new FileInfo(target).Length >= (long)(expectedSize * 0.8))
            {
                completedBefore += new FileInfo(target).Length;
                continue;
            }

            var fileName = name;
            var fileExpected = expectedSize;
            var before = completedBefore;
            await DownloadFileAsync(
                $"https://huggingface.co/{ClipRepo}/resolve/main/{name}",
                target,
                "clip",
                new Progress<AssetProgress>(p =>
                {
                    var fileTotal = p.Total > 0 ? p.Total : fileExpected;
                    progress?.Report(new AssetProgress(before + p.Done, Math.Max(total, before + fileTotal), "clip"));
                }),
                token);

            if (!File.Exists(target) || new FileInfo(target).Length < (long)(expectedSize * 0.8))
                throw new IOException($"CLIP file is incomplete: {fileName}");
            completedBefore += new FileInfo(target).Length;
        }

        var verification = VerifyClip();
        if (!verification.Ok)
            throw new InvalidOperationException("CLIP verification failed:" + Environment.NewLine +
                                                string.Join(Environment.NewLine, verification.Messages));
    }

    public static async Task DownloadStyleAnalyzerAsync(IProgress<AssetProgress>? progress, CancellationToken token)
    {
        Directory.CreateDirectory(StyleAnalyzerDir);
        var archive = Path.Combine(StyleAnalyzerDir, StyleAnalyzerAsset);
        await DownloadFileAsync(StyleAnalyzerUrl, archive, "style", progress, token);
        VerifyZipArchive(archive);

        var tempDir = Path.Combine(Path.GetTempPath(), "walllift_style_" + Guid.NewGuid().ToString("N"));
        try
        {
            ExtractZipSafe(archive, tempDir);
            var exe = Directory.EnumerateFiles(tempDir, "walllift-style-analyzer.exe", SearchOption.AllDirectories)
                .FirstOrDefault();
            if (exe is null)
                throw new FileNotFoundException("walllift-style-analyzer.exe was not found in the archive.");

            CopyDirectoryContents(Path.GetDirectoryName(exe)!, StyleAnalyzerDir);
            File.WriteAllText(StyleAnalyzerVersionFile, StyleAnalyzerVersion);

            var verification = VerifyStyleAnalyzer();
            if (!verification.Ok)
                throw new InvalidOperationException("Style analyzer verification failed:" + Environment.NewLine +
                                                    string.Join(Environment.NewLine, verification.Messages));
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    private static async Task DownloadFileAsync(
        string url,
        string targetPath,
        string stage,
        IProgress<AssetProgress>? progress,
        CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
        var partPath = targetPath + ".part";
        try
        {
            using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? 0;
            long done = 0;

            await using (var input = await response.Content.ReadAsStreamAsync(token))
            await using (var output = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None,
                             256 * 1024, FileOptions.Asynchronous))
            {
                var buffer = new byte[256 * 1024];
                int read;
                while ((read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), token)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), token);
                    done += read;
                    progress?.Report(new AssetProgress(done, total, stage));
                }
            }

            if (total > 0 && done != total)
                throw new IOException($"Incomplete download: expected {total} bytes, got {done} bytes.");
            if (done <= 0)
                throw new IOException("Downloaded file is empty.");

            File.Move(partPath, targetPath, true);
        }
        finally
        {
            try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
        }
    }

    private static void VerifyZipArchive(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("Archive was not found.", path);
        if (new FileInfo(path).Length <= 0) throw new IOException("Archive is empty: " + path);
        using var archive = ZipFile.OpenRead(path);
        foreach (var entry in archive.Entries)
        {
            // Touch the entry stream to force CRC validation of the central data.
            using var stream = entry.Open();
        }
    }

    private static void ExtractZipSafe(string zipPath, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        var root = Path.GetFullPath(destinationDir);
        if (!root.EndsWith(Path.DirectorySeparatorChar))
            root += Path.DirectorySeparatorChar;

        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            var destination = Path.GetFullPath(Path.Combine(destinationDir, entry.FullName));
            if (!destination.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Archive entry escapes the destination folder: " + entry.FullName);

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(destination);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination, true);
        }
    }

    private static void CopyDirectoryContents(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.TopDirectoryOnly))
        {
            var destination = Path.Combine(destinationDir, Path.GetFileName(file));
            File.Copy(file, destination, true);
        }

        foreach (var dir in Directory.EnumerateDirectories(sourceDir, "*", SearchOption.TopDirectoryOnly))
        {
            var destination = Path.Combine(destinationDir, Path.GetFileName(dir));
            if (Directory.Exists(destination))
                Directory.Delete(destination, true);
            CopyDirectory(dir, destination);
        }
    }

    private static void CopyDirectory(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(sourceDir, file);
            var destination = Path.Combine(destinationDir, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, true);
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { }
    }
}
