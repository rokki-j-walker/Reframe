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

/// <summary>
/// One verification line: a localization key plus technical arguments.
/// <see cref="ToString"/> renders the current UI language.
/// </summary>
public readonly record struct AssetMessage(bool Ok, string Key, (string Key, object? Value)[] Args)
{
    public override string ToString() => LocalizationService.T(Key, Args);
}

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

    /// <summary>
    /// Files (inside <c>models/</c>) that a given AI model needs (AI-01).
    /// <c>realesr-animevideov3</c> ships one binary per scale factor.
    /// </summary>
    public static string[] RequiredModelFilesFor(string? model, int scale = 4)
    {
        var name = string.IsNullOrWhiteSpace(model) ? "realesrgan-x4plus" : model.Trim();

        if (name.Equals("realesr-animevideov3", StringComparison.OrdinalIgnoreCase))
        {
            var s = scale is >= 2 and <= 4 ? scale : 4;
            return new[]
            {
                $"realesr-animevideov3-x{s}.bin",
                $"realesr-animevideov3-x{s}.param",
            };
        }

        // Unknown/custom models follow the plain <name>.bin/<name>.param rule.
        return new[] { $"{name}.bin", $"{name}.param" };
    }

    /// <summary>
    /// Preflight: does the tool at <paramref name="exePath"/> have the files
    /// for the model the user actually selected? With <paramref name="model"/>
    /// omitted the historical default-model check is performed.
    /// </summary>
    public static bool HasModelsFor(string? exePath, string? model = null, int scale = 4)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return false;
        var dir = Path.GetDirectoryName(exePath);
        if (string.IsNullOrEmpty(dir)) return false;
        var models = Path.Combine(dir, "models");
        if (!Directory.Exists(models)) return false;

        // A custom Real-ESRGAN build may contain a subset of the models, so
        // only the model in use is required for the preflight check.
        foreach (var file in RequiredModelFilesFor(model, scale))
        {
            var path = Path.Combine(models, file);
            if (!File.Exists(path) || new FileInfo(path).Length == 0)
                return false;
        }

        return true;
    }

    public static bool IsRealEsrganAvailable(bool deep = false)
        => VerifyRealEsrgan(deep).Ok;

    public static bool IsClipModelAvailable(bool deep = false) => VerifyClip(deep).Ok;

    public static bool IsStyleAnalyzerAvailable(bool deep = false)
        => VerifyStyleAnalyzer(deep).Ok;

    private static AssetMessage Ok(string key, params (string Key, object? Value)[] args)
        => new(true, key, args);

    private static AssetMessage Bad(string key, params (string Key, object? Value)[] args)
        => new(false, key, args);

    /// <summary>
    /// Pinned-checksum line for a downloaded archive, including its source
    /// URL so the user can see where the file came from (SEC-01).
    /// Hashing is skipped when <paramref name="deep"/> is false because the
    /// availability helpers run on every status refresh.
    /// </summary>
    private static AssetMessage CheckArchive(string fileName, string url, bool deep, VerifyCounter counter)
    {
        var expected = AssetIntegrity.ExpectedFor(fileName);
        var path = Path.Combine(RealEsrganDir, fileName);
        if (fileName == StyleAnalyzerAsset) path = Path.Combine(StyleAnalyzerDir, fileName);

        if (!File.Exists(path) || !deep)
        {
            // Not downloaded yet, or a quick pass — nothing to hash, but show
            // where the file comes from and which checksum is pinned.
            return Ok("assets.check.source_pinned", ("name", fileName),
                ("source", url), ("hash", expected ?? "?"));
        }

        counter.Step();
        if (AssetIntegrity.Verify(path, fileName, out _, out _))
            return Ok("assets.check.hash_ok", ("name", fileName), ("hash", expected ?? "?"));

        return Bad("assets.check.hash_bad", ("name", fileName), ("hash", expected ?? "?"));
    }

    /// <summary>
    /// Counts hashed files so the UI can show progress and cancel a deep
    /// Verify (PERF-06). Cancellation throws through the verify methods.
    /// </summary>
    internal sealed class VerifyCounter
    {
        private readonly IProgress<AssetProgress>? _progress;
        private readonly CancellationToken _token;
        private int _done;

        public VerifyCounter(IProgress<AssetProgress>? progress, CancellationToken token)
        {
            _progress = progress;
            _token = token;
        }

        public void Step()
        {
            _token.ThrowIfCancellationRequested();
            _done++;
            _progress?.Report(new AssetProgress(_done, 0, "verify"));
        }
    }

    /// <summary>
    /// Hash a file that ships inside a pinned archive (SEC-04). Called only
    /// in deep mode so the quick status pass stays cheap.
    /// </summary>
    private static AssetMessage? CheckExtractedFile(
        string path, string fileName, VerifyCounter counter)
    {
        if (AssetIntegrity.ExpectedFor(fileName) is null) return null; // unknown: skip
        counter.Step();
        return AssetIntegrity.Verify(path, fileName, out _, out _)
            ? Ok("assets.check.hash_ok", ("name", Path.GetFileName(path)),
                ("hash", AssetIntegrity.ExpectedFor(fileName) ?? "?"))
            : Bad("assets.check.hash_bad", ("name", Path.GetFileName(path)),
                ("hash", AssetIntegrity.ExpectedFor(fileName) ?? "?"));
    }

    public static (bool Ok, List<AssetMessage> Messages) VerifyRealEsrgan(bool deep = true)
        => VerifyRealEsrganCore(deep, null, new VerifyCounter(null, default), null, 4);

    internal static (bool Ok, List<AssetMessage> Messages) VerifyRealEsrganCore(
        bool deep, string? exePath, VerifyCounter counter, string? model, int scale)
    {
        var messages = new List<AssetMessage>();
        var ok = true;

        var isDefaultExe = string.IsNullOrWhiteSpace(exePath) ||
            string.Equals(Path.GetFullPath(exePath), Path.GetFullPath(RealEsrganExe),
                StringComparison.OrdinalIgnoreCase);

        if (isDefaultExe)
        {
            messages.Add(CheckArchive(RuntimeAsset, RuntimeUrl, deep, counter));
            messages.Add(CheckArchive(ModelsAsset, ModelsUrl, deep, counter));
        }
        else
        {
            // AI-02: a custom executable lives outside our install folder, so
            // report its path instead of the default archives. AI-03: never
            // compare a custom build against the pinned default hashes.
            messages.Add(Ok("assets.check.custom_exe", ("path", exePath)));
            messages.Add(Ok("assets.check.custom_not_pinned"));
        }
        if (messages.Any(m => !m.Ok)) ok = false;

        var exe = string.IsNullOrWhiteSpace(exePath) ? RealEsrganExe : exePath.Trim();
        if (!File.Exists(exe) || new FileInfo(exe).Length == 0)
        {
            ok = false;
            messages.Add(Bad("assets.check.realesrgan_exe_missing", ("path", exe)));
        }
        else
        {
            messages.Add(Ok("assets.check.realesrgan_exe_ok", ("path", exe)));
            if (deep && isDefaultExe)
            {
                // SEC-04: hash the extracted binary — but only for our own
                // installation; a custom build legitimately differs.
                var check = CheckExtractedFile(exe, Path.GetFileName(exe), counter);
                if (check is { } msg)
                {
                    if (!msg.Ok) ok = false;
                    messages.Add(msg);
                }
            }
        }

        var exeDir = Path.GetDirectoryName(exe);
        var modelsDir = string.IsNullOrEmpty(exeDir) ? null : Path.Combine(exeDir, "models");
        if (modelsDir is null || !Directory.Exists(modelsDir))
        {
            ok = false;
            messages.Add(Bad("assets.check.realesrgan_models_missing", ("path", modelsDir ?? exe)));
        }
        else if (isDefaultExe)
        {
            foreach (var file in RequiredModelFiles)
            {
                var path = Path.Combine(modelsDir, file);
                if (!File.Exists(path) || new FileInfo(path).Length == 0)
                {
                    ok = false;
                    messages.Add(Bad("assets.check.realesrgan_model_missing", ("path", path)));
                    continue;
                }

                if (deep)
                {
                    // SEC-04: the archive may be intact while the extracted
                    // model was replaced afterwards.
                    var check = CheckExtractedFile(path, file, counter);
                    if (check is { } msg)
                    {
                        if (!msg.Ok) ok = false;
                        messages.Add(msg);
                    }
                }
            }
            if (ok) messages.Add(Ok("assets.check.realesrgan_models_ok"));
        }
        else
        {
            // AI-03: a custom build may ship a subset; require only the model
            // the user actually selected (or any model when unspecified).
            var required = model is null
                ? Array.Empty<string>()
                : RequiredModelFilesFor(model, scale);

            foreach (var file in required)
            {
                var path = Path.Combine(modelsDir, file);
                if (!File.Exists(path) || new FileInfo(path).Length == 0)
                {
                    ok = false;
                    messages.Add(Bad("assets.check.realesrgan_model_missing", ("path", path)));
                }
            }

            if (required.Length == 0 &&
                !Directory.EnumerateFiles(modelsDir, "*.bin", SearchOption.TopDirectoryOnly).Any())
            {
                ok = false;
                messages.Add(Bad("assets.check.realesrgan_models_missing", ("path", modelsDir)));
            }

            if (ok) messages.Add(Ok("assets.check.realesrgan_models_ok"));
        }

        return (ok, messages);
    }

    public static (bool Ok, List<AssetMessage> Messages) VerifyClip(bool deep = true)
        => VerifyClipCore(deep, new VerifyCounter(null, default));

    internal static (bool Ok, List<AssetMessage> Messages) VerifyClipCore(bool deep, VerifyCounter counter)
    {
        var messages = new List<AssetMessage>();
        var ok = true;
        if (!Directory.Exists(ClipModelDir))
            return (false, new List<AssetMessage> { Bad("assets.check.clip_missing", ("path", ClipModelDir)) });

        foreach (var (name, expectedSize) in ClipFiles)
        {
            var path = Path.Combine(ClipModelDir, name);
            if (!File.Exists(path) || new FileInfo(path).Length < (long)(expectedSize * 0.8))
            {
                ok = false;
                messages.Add(Bad("assets.check.clip_file_missing", ("path", path)));
                continue;
            }

            if (!deep)
            {
                // Quick pass: no hashing happened, so do not claim a match.
                messages.Add(Ok("assets.check.source_pinned",
                    ("name", name), ("source", ClipRepo + "/" + name),
                    ("hash", AssetIntegrity.ExpectedFor(name) ?? "?")));
                continue;
            }

            counter.Step();
            if (AssetIntegrity.Verify(path, name, out _, out _))
            {
                messages.Add(Ok("assets.check.hash_ok", ("name", name),
                    ("hash", AssetIntegrity.ExpectedFor(name) ?? "?")));
            }
            else
            {
                ok = false;
                messages.Add(Bad("assets.check.hash_bad", ("name", name),
                    ("hash", AssetIntegrity.ExpectedFor(name) ?? "?")));
            }
        }
        if (ok) messages.Add(Ok("assets.check.clip_ok"));
        return (ok, messages);
    }

    public static (bool Ok, List<AssetMessage> Messages) VerifyStyleAnalyzer(bool deep = true)
        => VerifyStyleAnalyzerCore(deep, new VerifyCounter(null, default));

    internal static (bool Ok, List<AssetMessage> Messages) VerifyStyleAnalyzerCore(
        bool deep, VerifyCounter counter)
    {
        var messages = new List<AssetMessage>();
        var ok = true;

        messages.Add(CheckArchive(StyleAnalyzerAsset, StyleAnalyzerUrl, deep, counter));
        if (messages.Any(m => !m.Ok)) ok = false;

        if (!File.Exists(StyleAnalyzerExe) || new FileInfo(StyleAnalyzerExe).Length == 0)
        {
            ok = false;
            messages.Add(Bad("assets.check.style_exe_missing", ("path", StyleAnalyzerExe)));
        }
        else
        {
            messages.Add(Ok("assets.check.style_exe_ok"));
            if (deep)
            {
                // SEC-04: hash the extracted binary, not only the archive.
                var check = CheckExtractedFile(StyleAnalyzerExe,
                    Path.GetFileName(StyleAnalyzerExe), counter);
                if (check is { } msg)
                {
                    if (!msg.Ok) ok = false;
                    messages.Add(msg);
                }
            }
        }

        if (!File.Exists(StyleAnalyzerVersionFile))
        {
            ok = false;
            messages.Add(Bad("assets.check.style_version_missing", ("path", StyleAnalyzerVersionFile)));
        }
        else
        {
            var version = File.ReadAllText(StyleAnalyzerVersionFile).Trim();
            if (version != StyleAnalyzerVersion)
            {
                ok = false;
                messages.Add(Bad("assets.check.style_version_mismatch",
                    ("found", version), ("expected", StyleAnalyzerVersion)));
            }
            else
            {
                messages.Add(Ok("assets.check.style_version_ok", ("version", version)));
            }
        }

        return (ok, messages);
    }

    /// <summary>
    /// Full verification (deep hashes by default). Runs off the UI thread —
    /// see <paramref name="progress"/> for per-file progress and
    /// <paramref name="token"/> for cancellation (PERF-06).
    /// <paramref name="exePath"/> lets the panel verify a custom executable
    /// instead of the bundled default one (AI-02).
    /// </summary>
    public static (bool Ok, List<AssetMessage> Messages) VerifyAll(
        string? exePath = null,
        bool deep = true,
        IProgress<AssetProgress>? progress = null,
        CancellationToken token = default,
        string? model = null,
        int scale = 4)
    {
        var counter = new VerifyCounter(progress, token);
        token.ThrowIfCancellationRequested();
        var real = VerifyRealEsrganCore(deep, exePath, counter, model, scale);
        token.ThrowIfCancellationRequested();
        var clip = VerifyClipCore(deep, counter);
        token.ThrowIfCancellationRequested();
        var style = VerifyStyleAnalyzerCore(deep, counter);

        var messages = new List<AssetMessage>();
        messages.AddRange(real.Messages);
        messages.AddRange(clip.Messages);
        messages.AddRange(style.Messages);
        return (real.Ok && clip.Ok && style.Ok, messages);
    }

    private static string FormatReport(IEnumerable<AssetMessage> messages)
        => string.Join(Environment.NewLine, messages.Select(m => m.ToString()));

    /// <summary>
    /// Deep-checks the installed (pinned) binaries and drops the corrupt
    /// ones so a following download rebuilds them (SEC-07). The style
    /// analyzer belongs to the style-analysis scope only: with
    /// <paramref name="includeStyleAnalysis"/> false its file is never even
    /// inspected, so an AI-upscale-only download cannot delete it (SEC-08).
    /// </summary>
    /// <param name="realRemoved">
    /// Corrupt Real-ESRGAN files (exe + models) removed — the only count that
    /// may force a runtime re-download.
    /// </param>
    /// <returns>How many files were removed in total.</returns>
    internal static int PreparePinnedInstall(bool includeStyleAnalysis, out int realRemoved)
    {
        realRemoved = 0;
        realRemoved += DropIfCorrupt(RealEsrganExe);
        foreach (var name in RequiredModelFiles)
            realRemoved += DropIfCorrupt(Path.Combine(RealEsrganDir, "models", name));

        var removed = realRemoved;
        if (includeStyleAnalysis)
            removed += DropIfCorrupt(StyleAnalyzerExe);
        return removed;
    }

    private static int DropIfCorrupt(string path)
    {
        if (!File.Exists(path)) return 0;

        var name = Path.GetFileName(path);
        if (AssetIntegrity.ExpectedFor(name) is null) return 0;  // unpinned: keep
        if (AssetIntegrity.Verify(path, name, out _, out _)) return 0;

        LogService.Warning("Removing corrupt installed asset for re-download: " + path);
        try
        {
            File.Delete(path);
            return 1;
        }
        catch (Exception ex)
        {
            throw new UserMessageException("assets.error.clip_incomplete",
                new IOException($"Cannot delete the corrupt file {path}", ex),
                ("name", name));
        }
    }

    /// <summary>
    /// Downloads missing/repairable assets and reports how many corrupt
    /// files were replaced. Unlike the status checks, an explicit download
    /// performs the deep verification so a size-valid but corrupted
    /// exe/model/CLIP is replaced instead of being skipped (SEC-07).
    /// </summary>
    public static async Task<int> DownloadMissingAsync(
        bool includeStyleAnalysis,
        IProgress<AssetProgress>? progress,
        CancellationToken token)
    {
        var repaired = 0;

        // SEC-07: hash the installed pinned files and drop corrupt ones so
        // the shallow availability check below reports "missing".
        // SEC-08: scope matters — with style analysis off the style analyzer
        // is not touched at all, and a style-only repair must not trigger the
        // ~120 MB runtime re-download.
        repaired += PreparePinnedInstall(includeStyleAnalysis, out var realRemoved);
        if (realRemoved > 0 || !IsRealEsrganAvailable())
            await DownloadRealEsrganAsync(progress, token);

        if (includeStyleAnalysis)
        {
            if (!IsStyleAnalyzerAvailable())
                await DownloadStyleAnalyzerAsync(progress, token);
            // SEC-06: a size check cannot see a corrupt-but-full-length file;
            // a download must re-hash so a damaged CLIP actually gets repaired.
            if (!IsClipModelAvailable(deep: true))
                repaired += await DownloadClipAsync(progress, token);
        }

        return repaired;
    }

    public static async Task DownloadRealEsrganAsync(IProgress<AssetProgress>? progress, CancellationToken token)
    {
        Directory.CreateDirectory(RealEsrganDir);
        var runtimeArchive = Path.Combine(RealEsrganDir, RuntimeAsset);
        var modelsArchive = Path.Combine(RealEsrganDir, ModelsAsset);

        await DownloadFileAsync(RuntimeUrl, runtimeArchive, "realesrgan", progress, token);
        await DownloadFileAsync(ModelsUrl, modelsArchive, "realesrgan", progress, token);
        AssetIntegrity.EnsureVerified(runtimeArchive, RuntimeAsset);
        AssetIntegrity.EnsureVerified(modelsArchive, ModelsAsset);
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
                throw new UserMessageException("assets.error.exe_not_in_archive");

            CopyDirectoryContents(Path.GetDirectoryName(exe)!, RealEsrganDir);

            var sourceModels = Directory.EnumerateDirectories(modelsDir, "models", SearchOption.AllDirectories)
                .FirstOrDefault();
            if (sourceModels is null)
                throw new UserMessageException("assets.error.models_not_in_archive");

            var destinationModels = Path.Combine(RealEsrganDir, "models");
            if (Directory.Exists(destinationModels))
                Directory.Delete(destinationModels, true);
            CopyDirectory(sourceModels, destinationModels);

            var verification = VerifyRealEsrgan(deep: false);
            if (!verification.Ok)
                throw new UserMessageException("assets.error.verify_failed",
                    ("report", FormatReport(verification.Messages)));
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    /// <summary>Outcome of preparing an already-present CLIP file (SEC-06).</summary>
    internal enum ClipFileState
    {
        /// <summary>No file on disk.</summary>
        Missing,
        /// <summary>Present and matching the pinned hash.</summary>
        Ok,
        /// <summary>Corrupt: the file was deleted so it can be re-downloaded.</summary>
        Removed,
        /// <summary>No pinned hash for this name — never delete unknown files.</summary>
        Unknown,
    }

    /// <summary>
    /// Validates an existing CLIP file; on a hash mismatch the corrupt file
    /// is deleted so <see cref="DownloadClipAsync"/> fetches a fresh copy
    /// instead of failing forever (SEC-06).
    /// </summary>
    internal static ClipFileState PrepareClipFile(string path, string name)
    {
        if (!File.Exists(path)) return ClipFileState.Missing;

        var expected = AssetIntegrity.ExpectedFor(name);
        if (expected is null) return ClipFileState.Unknown;

        if (AssetIntegrity.Verify(path, name, out _, out _))
            return ClipFileState.Ok;

        LogService.Warning("Removing corrupt CLIP file for re-download: " + path);
        try
        {
            File.Delete(path);
            return ClipFileState.Removed;
        }
        catch (Exception ex)
        {
            throw new UserMessageException("assets.error.clip_incomplete",
                new IOException($"Cannot delete the corrupt file {path}", ex),
                ("name", name));
        }
    }

    public static async Task<int> DownloadClipAsync(IProgress<AssetProgress>? progress, CancellationToken token)
    {
        var repaired = 0;
        Directory.CreateDirectory(ClipModelDir);
        var total = ClipDownloadSize;
        long completedBefore = 0;

        foreach (var (name, expectedSize) in ClipFiles)
        {
            token.ThrowIfCancellationRequested();
            var target = Path.Combine(ClipModelDir, name);
            if (File.Exists(target) && new FileInfo(target).Length >= (long)(expectedSize * 0.8))
            {
                // SEC-04: hash even an existing file. SEC-06: a mismatch must
                // not abort the download — the corrupt copy is dropped and a
                // fresh one is fetched below.
                if (PrepareClipFile(target, name) == ClipFileState.Ok)
                {
                    completedBefore += new FileInfo(target).Length;
                    continue;
                }

                repaired++;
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
                throw new UserMessageException("assets.error.clip_incomplete", ("name", fileName));
            AssetIntegrity.EnsureVerified(target, fileName);
            completedBefore += new FileInfo(target).Length;
        }

        var verification = VerifyClip(deep: false);
        if (!verification.Ok)
            throw new UserMessageException("assets.error.verify_failed",
                ("report", FormatReport(verification.Messages)));
        return repaired;
    }

    public static async Task DownloadStyleAnalyzerAsync(IProgress<AssetProgress>? progress, CancellationToken token)
    {
        Directory.CreateDirectory(StyleAnalyzerDir);
        var archive = Path.Combine(StyleAnalyzerDir, StyleAnalyzerAsset);
        await DownloadFileAsync(StyleAnalyzerUrl, archive, "style", progress, token);
        AssetIntegrity.EnsureVerified(archive, StyleAnalyzerAsset);
        VerifyZipArchive(archive);

        var tempDir = Path.Combine(Path.GetTempPath(), "walllift_style_" + Guid.NewGuid().ToString("N"));
        try
        {
            ExtractZipSafe(archive, tempDir);
            var exe = Directory.EnumerateFiles(tempDir, "walllift-style-analyzer.exe", SearchOption.AllDirectories)
                .FirstOrDefault();
            if (exe is null)
                throw new UserMessageException("assets.error.style_exe_not_in_archive");

            CopyDirectoryContents(Path.GetDirectoryName(exe)!, StyleAnalyzerDir);
            File.WriteAllText(StyleAnalyzerVersionFile, StyleAnalyzerVersion);

            var verification = VerifyStyleAnalyzer(deep: false);
            if (!verification.Ok)
                throw new UserMessageException("assets.error.verify_failed",
                    ("report", FormatReport(verification.Messages)));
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
                throw new UserMessageException("assets.error.download_incomplete",
                    ("expected", total), ("actual", done));
            if (done <= 0)
                throw new UserMessageException("assets.error.download_empty");

            File.Move(partPath, targetPath, true);
        }
        finally
        {
            try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
        }
    }

    private static void VerifyZipArchive(string path)
    {
        if (!File.Exists(path))
            throw new UserMessageException("assets.error.archive_missing", ("path", path));
        if (new FileInfo(path).Length <= 0)
            throw new UserMessageException("assets.error.archive_empty", ("path", path));
        try
        {
            using var archive = ZipFile.OpenRead(path);
            foreach (var entry in archive.Entries)
            {
                // Touch the entry stream to force CRC validation of the central data.
                using var stream = entry.Open();
            }
        }
        catch (InvalidDataException ex)
        {
            throw new UserMessageException("assets.error.archive_corrupt", ex, ("path", path));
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
                throw new UserMessageException("assets.error.archive_unsafe", ("name", entry.FullName));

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
