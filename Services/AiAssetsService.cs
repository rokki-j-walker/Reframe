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
    public const string ClipRepo = "Xenova/clip-vit-base-patch32";
    public const string ClipFolderName = "clip-vit-base-patch32";

    private static readonly HttpClient Http = CreateHttpClient();

    public static string AiDir => Path.Combine(SettingsStorage.SettingsDir, "ai");
    public static string ModelsDir => Path.Combine(AiDir, "models");
    public static string ClipModelDir => Path.Combine(ModelsDir, ClipFolderName);

    // The in-process upscaler's models (Этап 2): one fp32 ONNX file per
    // dropdown key, "<model>.onnx", pinned like the CLIP model.
    public static string OnnxModelDir => Path.Combine(ModelsDir, "onnx");

    // The in-process classifier needs only the quantized ONNX model (153 MB
    // instead of ~606 MB of pytorch weights + tokenizer files - tokens are
    // baked into ClipStyleAnalyzer). Remote path inside the repo: onnx/.
    private const string ClipRemoteDir = "onnx";
    private static readonly (string Name, long ExpectedSize)[] ClipFiles =
    {
        ("model_quantized.onnx", 153_695_702),
    };

    // The in-process upscaler's models (Этап 2): the official Real-ESRGAN
    // weights exported to ONNX (fp32, dynamic HxW), one file per dropdown
    // key. Fixed URLs (the repo layout must not drift silently) and the
    // exact byte size the pinned hash was taken from.
    internal static readonly (string Name, long ExpectedSize, string Url)[] OnnxFiles =
    {
        ("realesrgan-x4plus.onnx", 67_051_640,
            "https://huggingface.co/thisismert/real-esrgan-onnx/resolve/main/onnx/RealESRGAN_x4plus.onnx"),
        ("realesrgan-x4plus-anime.onnx", 17_939_965,
            "https://huggingface.co/thisismert/real-esrgan-onnx/resolve/main/onnx/RealESRGAN_x4plus_anime_6B.onnx"),
        ("realesr-animevideov3.onnx", 2_495_473,
            "https://huggingface.co/tidus2102/Real-ESRGAN/resolve/main/RealESR-AnimeVideo-v3_x4.onnx"),
    };

    public static long ClipDownloadSize => ClipFiles.Sum(x => x.ExpectedSize);

    public static long OnnxDownloadSize => OnnxFiles.Sum(x => x.ExpectedSize);

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Reframe");
        return client;
    }

    /// <summary>Quick availability of every upscaler model (Этап 2).</summary>
    public static bool IsOnnxAvailable(bool deep = false)
        => VerifyOnnx(deep).Ok;

    public static bool IsClipModelAvailable(bool deep = false) => VerifyClip(deep).Ok;


    private static AssetMessage Ok(string key, params (string Key, object? Value)[] args)
        => new(true, key, args);

    private static AssetMessage Bad(string key, params (string Key, object? Value)[] args)
        => new(false, key, args);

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

    public static (bool Ok, List<AssetMessage> Messages) VerifyOnnx(bool deep = true)
        => VerifyOnnxCore(deep, new VerifyCounter(null, default));

    /// <summary>
    /// The upscaler's models (Этап 2): existence + size, then the pinned
    /// hash on a deep pass — the same shape as the CLIP check, because
    /// they are downloaded and repaired the same way.
    /// </summary>
    internal static (bool Ok, List<AssetMessage> Messages) VerifyOnnxCore(bool deep, VerifyCounter counter)
    {
        var messages = new List<AssetMessage>();
        var ok = true;
        if (!Directory.Exists(OnnxModelDir))
            return (false, new List<AssetMessage> { Bad("assets.check.onnx_missing", ("path", OnnxModelDir)) });

        foreach (var (name, expectedSize, url) in OnnxFiles)
        {
            var path = Path.Combine(OnnxModelDir, name);
            if (!File.Exists(path) || new FileInfo(path).Length < (long)(expectedSize * 0.8))
            {
                ok = false;
                messages.Add(Bad("assets.check.onnx_file_missing", ("path", path)));
                continue;
            }

            if (!deep)
            {
                // Quick pass: no hashing happened, so do not claim a match.
                messages.Add(Ok("assets.check.source_pinned",
                    ("name", name), ("source", url),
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
        if (ok) messages.Add(Ok("assets.check.onnx_ok"));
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
                    ("name", name), ("source", ClipRepo + "/" + ClipRemoteDir + "/" + name),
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

    /// <summary>
    /// Full verification (deep hashes by default). Runs off the UI thread —
    /// see <paramref name="progress"/> for per-file progress and
    /// <paramref name="token"/> for cancellation (PERF-06).
    /// </summary>
    public static (bool Ok, List<AssetMessage> Messages) VerifyAll(
        bool deep = true,
        IProgress<AssetProgress>? progress = null,
        CancellationToken token = default)
    {
        var counter = new VerifyCounter(progress, token);
        token.ThrowIfCancellationRequested();
        var onnx = VerifyOnnxCore(deep, counter);
        token.ThrowIfCancellationRequested();
        var clip = VerifyClipCore(deep, counter);
        token.ThrowIfCancellationRequested();
        var messages = new List<AssetMessage>();
        messages.AddRange(onnx.Messages);
        messages.AddRange(clip.Messages);
        return (onnx.Ok && clip.Ok, messages);
    }

    private static string FormatReport(IEnumerable<AssetMessage> messages)
        => string.Join(Environment.NewLine, messages.Select(m => m.ToString()));

    /// <summary>
    /// The dialog view of a verify report: every problem and every labelled
    /// status stays, the per-file "SHA256 matches" pairs are dropped - a live
    /// run showed 14 of them per component and the box read like a raw dump
    /// ("as if it were unfinished"). File-level detail still goes to the log
    /// via <c>Asset integrity OK</c> lines.
    /// </summary>
    public static string FormatReportForDialog(IEnumerable<AssetMessage> messages)
        => string.Join(Environment.NewLine,
            messages.Where(m => m.Key != "assets.check.hash_ok").Select(m => m.ToString()));

    /// <summary>
    /// SEC-07: deep-checks the installed (pinned) ONNX models and drops the
    /// corrupt ones so a following download rebuilds them. The style
    /// analyzer is built into the app (ClipStyleAnalyzer) — there is no
    /// external helper to repair, and a style-only repair never touches the
    /// upscaler models (SEC-08).
    /// </summary>
    /// <param name="realRemoved">
    /// Corrupt ONNX model files removed — the count that forces a
    /// re-download.
    /// </param>
    /// <returns>How many files were removed in total.</returns>
    internal static int PreparePinnedInstall(out int realRemoved)
    {
        realRemoved = 0;
        foreach (var (name, _, _) in OnnxFiles)
            realRemoved += DropIfCorrupt(Path.Combine(OnnxModelDir, name));
        return realRemoved;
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
            // LOC-09: this helper serves exe/models/archives too — the CLIP
            // wording was wrong for them.
            throw new UserMessageException("assets.error.asset_locked",
                new IOException($"Cannot delete the corrupt file {path}", ex),
                ("name", name));
        }
    }

    /// <summary>
    /// Downloads missing/repairable assets and reports how many corrupt
    /// files were replaced. Unlike the status checks, an explicit download
    /// performs the deep verification so a size-valid but corrupted
    /// model/CLIP is replaced instead of being skipped (SEC-07).
    /// </summary>
    public static async Task<int> DownloadMissingAsync(
        bool includeStyleAnalysis,
        IProgress<AssetProgress>? progress,
        CancellationToken token)
    {
        var repaired = 0;

        // SEC-07: hash the installed pinned models and drop corrupt ones so
        // the shallow availability check below reports "missing".
        // SEC-08: scope matters — with style analysis off the style analyzer
        // is not touched at all, and a style-only repair must not trigger the
        // ~87 MB ONNX model re-download.
        repaired += PreparePinnedInstall(out var realRemoved);
        if (realRemoved > 0 || !IsOnnxAvailable())
            repaired += await DownloadOnnxAsync(progress, token);

        if (includeStyleAnalysis)
        {
            // SEC-06: a size check cannot see a corrupt-but-full-length file;
            // a download must re-hash so a damaged CLIP actually gets repaired.
            // (The style analyzer itself is built in - nothing to fetch.)
            if (!IsClipModelAvailable(deep: true))
                repaired += await DownloadClipAsync(progress, token);
        }

        return repaired;
    }

    public static async Task<int> DownloadOnnxAsync(IProgress<AssetProgress>? progress, CancellationToken token)
    {
        var repaired = 0;
        Directory.CreateDirectory(OnnxModelDir);
        var total = OnnxDownloadSize;
        long completedBefore = 0;

        foreach (var (name, expectedSize, url) in OnnxFiles)
        {
            token.ThrowIfCancellationRequested();
            var target = Path.Combine(OnnxModelDir, name);
            if (File.Exists(target) && new FileInfo(target).Length >= (long)(expectedSize * 0.8))
            {
                // SEC-04: hash even an existing file. SEC-06: a mismatch must
                // not abort the download — the corrupt copy is dropped and a
                // fresh one is fetched below.
                if (PreparePinnedFile(target, name, "assets.error.onnx_incomplete") == PinnedFileState.Ok)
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
                url,
                target,
                fileExpected,
                "onnx",
                new Progress<AssetProgress>(p =>
                {
                    var fileTotal = p.Total > 0 ? p.Total : fileExpected;
                    progress?.Report(new AssetProgress(before + p.Done, Math.Max(total, before + fileTotal), "onnx"));
                }),
                token);

            if (!File.Exists(target) || new FileInfo(target).Length < (long)(expectedSize * 0.8))
                throw new UserMessageException("assets.error.onnx_incomplete", ("name", fileName));
            AssetIntegrity.EnsureVerified(target, fileName);
            completedBefore += new FileInfo(target).Length;
        }

        var verification = VerifyOnnx(deep: false);
        if (!verification.Ok)
            throw new UserMessageException("assets.error.verify_failed",
                ("report", FormatReport(verification.Messages)));
        return repaired;
    }

    /// <summary>Outcome of preparing an already-present pinned model file (SEC-06).</summary>
    internal enum PinnedFileState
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
    /// Validates an existing pinned model file; on a hash mismatch the
    /// corrupt file is deleted so the download fetches a fresh copy instead
    /// of failing forever (SEC-06).
    /// </summary>
    /// <param name="lockedErrorKey">
    /// Message key for a file that cannot be deleted (CLIP vs upscaler
    /// wording differs — LOC-09).
    /// </param>
    internal static PinnedFileState PreparePinnedFile(string path, string name, string lockedErrorKey)
    {
        if (!File.Exists(path)) return PinnedFileState.Missing;

        var expected = AssetIntegrity.ExpectedFor(name);
        if (expected is null) return PinnedFileState.Unknown;

        if (AssetIntegrity.Verify(path, name, out _, out _))
            return PinnedFileState.Ok;

        LogService.Warning("Removing corrupt model file for re-download: " + path);
        try
        {
            File.Delete(path);
            return PinnedFileState.Removed;
        }
        catch (Exception ex)
        {
            throw new UserMessageException(lockedErrorKey,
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
                if (PreparePinnedFile(target, name, "assets.error.clip_incomplete") == PinnedFileState.Ok)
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
                $"https://huggingface.co/{ClipRepo}/resolve/main/{ClipRemoteDir}/{name}",
                target,
                fileExpected,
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


    /// <summary>
    /// Seconds without a single byte before a download is declared stalled
    /// (REL-21). <see cref="HttpClient.Timeout"/> only covers the response
    /// headers, so a connection dying "half way" without RST would otherwise
    /// leave the progress at 99% forever. Mutable for tests.
    /// </summary>
    internal static TimeSpan DownloadIdleTimeout = TimeSpan.FromSeconds(120);

    /// <summary>
    /// Failures worth retrying (REL-27, REL-35). The status/disk rules are
    /// the ones <see cref="UpdateChecker"/> uses, so the installer and the AI
    /// downloads classify a broken transfer identically: 4xx is permanent,
    /// a full volume never fixes itself.
    /// </summary>
    internal static bool IsTransientDownloadFailure(Exception ex) => ex switch
    {
        UserMessageException user => user.Key is
            "assets.error.download_stalled" or
            "assets.error.download_incomplete" or
            "assets.error.download_empty",
        HttpRequestException http => UpdateChecker.IsTransientHttpStatus(http.StatusCode),
        IOException io => !UpdateChecker.IsDiskFull(io),
        TimeoutException => true,
        _ => false,
    };

    internal const int DownloadAttempts = 3;

    private static async Task DownloadFileAsync(
        string url,
        string targetPath,
        long expectedBytes,
        string stage,
        IProgress<AssetProgress>? progress,
        CancellationToken token)
    {
        // REL-27: transient breaks (reset connection, 5xx mid-body, a stalled
        // peer) retry a few times instead of failing the whole repair.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await DownloadFileOnceAsync(url, targetPath, expectedBytes, stage, progress, token);
                return;
            }
            catch (Exception ex) when (
                attempt < DownloadAttempts &&
                !token.IsCancellationRequested &&
                IsTransientDownloadFailure(ex))
            {
                LogService.Warning(
                    $"Download attempt {attempt}/{DownloadAttempts} failed for {url}: {ex.Message}");
                await Task.Delay(TimeSpan.FromSeconds(2 * attempt), token);
            }
        }
    }

    private static async Task DownloadFileOnceAsync(
        string url,
        string targetPath,
        long expectedBytes,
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

            var headerLength = response.Content.Headers.ContentLength ?? 0;
            // REL-36: the served length is the authoritative bound when the
            // server states one; a known expected size (CLIP) is the fallback
            // that keeps an unbounded chunked response capped as well.
            var declared = headerLength > 0 ? headerLength : expectedBytes;
            long done;

            // REL-36: preflight — refuse before the first byte instead of
            // writing until the volume fills up.
            UpdateChecker.EnsureDownloadSpace(targetPath, declared, "assets.error.no_space");

            await using (var input = await response.Content.ReadAsStreamAsync(token))
            await using (var output = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None,
                             256 * 1024, FileOptions.Asynchronous))
            {
                // REL-35/REL-17: the completeness check below stays bound to
                // what the server declared — a pinned expected size is only
                // an approximation (CLIP sizes are rounded) and must not be
                // reported as an incomplete download.
                done = await UpdateChecker.CopyCappedAsync(input, output, declared,
                    "assets.error.too_large", "assets.error.download_stalled",
                    DownloadIdleTimeout,
                    bytes => progress?.Report(new AssetProgress(bytes, declared, stage)),
                    token);
            }

            if (headerLength > 0 && done != headerLength)
                throw new UserMessageException("assets.error.download_incomplete",
                    ("expected", headerLength), ("actual", done));
            if (done <= 0)
                throw new UserMessageException("assets.error.download_empty");

            File.Move(partPath, targetPath, true);
        }
        catch (OperationCanceledException ex)
        {
            // REL-35: a header timeout is an error, not a user cancellation
            // (AiSettingsPanel would show "download cancelled" otherwise).
            throw UpdateChecker.MapHeaderTimeout(ex, token, "assets.error.download_timeout");
        }
        finally
        {
            try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { }
    }
}
