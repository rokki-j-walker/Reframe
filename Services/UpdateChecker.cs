using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace WallLift.Services;

public class UpdateInfo
{
    public string Version { get; set; } = "";
    public string Tag { get; set; } = "";
    public string DownloadUrl { get; set; } = "";
    public long Size { get; set; }
    public string ReleaseNotes { get; set; } = "";
    public string? ExpectedSha256 { get; set; }
    /// <summary>Where the hash came from: "asset-digest" or "release-notes".</summary>
    public string HashSource { get; set; } = "";
}

public static class UpdateChecker
{
    private const string ApiUrl = "https://api.github.com/repos/rokki-j-walker/WallLift/releases/latest";

    private static readonly HttpClient Http = CreateClient();

    public static string CurrentVersion { get; } = GetCurrentVersion();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("WallLift");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    private static string GetCurrentVersion()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            var plus = informational.IndexOf('+');
            if (plus >= 0) informational = informational[..plus];
            if (!string.IsNullOrWhiteSpace(informational)) return informational.Trim();
        }

        var version = assembly.GetName().Version;
        return version is null ? "0.0.0" : $"{version.Major}.{version.Minor}.{version.Build}";
    }

    public static async Task<UpdateInfo?> FetchLatestAsync(CancellationToken token = default)
    {
        using var response = await Http.GetAsync(ApiUrl, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(token);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (!root.TryGetProperty("tag_name", out var tagElement)) return null;
        var tag = tagElement.GetString() ?? "";
        if (string.IsNullOrWhiteSpace(tag)) return null;
        if (!IsNewer(tag, CurrentVersion)) return null;

        var info = new UpdateInfo
        {
            Tag = tag,
            Version = tag.TrimStart('v', 'V'),
            ReleaseNotes = root.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "",
        };

        var hashMatch = Regex.Match(info.ReleaseNotes,
            @"(?i)\bsha256\b\s*[:=]?\s*([a-f0-9]{64})");
        if (hashMatch.Success)
        {
            info.ExpectedSha256 = hashMatch.Groups[1].Value.ToLowerInvariant();
            info.HashSource = "release-notes";
        }

        if (root.TryGetProperty("assets", out var assets))
        {
            string? sumsUrl = null;
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var nameElement)
                    ? nameElement.GetString() ?? ""
                    : "";
                if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                {
                    sumsUrl = asset.TryGetProperty("browser_download_url", out var sumsElement)
                        ? sumsElement.GetString() ?? ""
                        : "";
                }
            }

            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var nameElement)
                    ? nameElement.GetString() ?? ""
                    : "";
                if (!name.EndsWith("setup-windows-x64.exe", StringComparison.OrdinalIgnoreCase)) continue;

                info.DownloadUrl = asset.TryGetProperty("browser_download_url", out var urlElement)
                    ? urlElement.GetString() ?? ""
                    : "";
                if (asset.TryGetProperty("size", out var sizeElement) &&
                    sizeElement.TryGetInt64(out var size)) info.Size = size;

                // GitHub reports a sha256 digest for release assets; prefer it
                // over the free-text release notes (SEC-02).
                if (asset.TryGetProperty("digest", out var digestElement))
                {
                    var digest = digestElement.GetString() ?? "";
                    if (digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) &&
                        digest.Length == 7 + 64)
                    {
                        info.ExpectedSha256 = digest[7..].ToLowerInvariant();
                        info.HashSource = "asset-digest";
                    }
                }

                break;
            }

            // CI publishes SHA256SUMS.txt next to the installer; use it when
            // the platform digest is unavailable (SEC-02).
            if (info.ExpectedSha256 is null && sumsUrl is not null)
            {
                var fromSums = await TryReadHashFromSumsAsync(sumsUrl, info.DownloadUrl, token);
                if (fromSums is not null)
                {
                    info.ExpectedSha256 = fromSums;
                    info.HashSource = "checksums-file";
                }
            }
        }

        return info;
    }

    private static async Task<string?> TryReadHashFromSumsAsync(
        string sumsUrl, string installerUrl, CancellationToken token)
    {
        try
        {
            using var response = await Http.GetAsync(sumsUrl, token);
            if (!response.IsSuccessStatusCode) return null;
            var text = await response.Content.ReadAsStringAsync(token);
            var installerName = installerUrl[(installerUrl.LastIndexOf('/') + 1)..];
            return ParseSumsForInstaller(text, installerName);
        }
        catch (Exception ex)
        {
            LogService.Error("Failed to read the release checksum file", ex);
            return null;
        }
    }

    /// <summary>
    /// Pull the installer's hash out of a SHA256SUMS file. Accepts the common
    /// formats: "&lt;hash&gt;  &lt;name&gt;", "&lt;hash&gt; *&lt;name&gt;" and
    /// "&lt;name&gt;  &lt;hash&gt;" (SEC-02).
    /// </summary>
    public static string? ParseSumsForInstaller(string text, string installerName)
    {
        if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(installerName))
            return null;

        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;

            var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;

            var hash = parts.FirstOrDefault(p =>
                p.Length == 64 && p.All(Uri.IsHexDigit));
            var name = parts.FirstOrDefault(p => p != hash);
            if (hash is null || name is null) continue;

            name = name.TrimStart('*');
            // SEC-12: only the exact installer name counts — a same-rooted
            // line ("other-setup-windows-x64.exe") must never be mistaken for
            // ours, otherwise ExpectedSha256 points at a foreign file and the
            // update is rejected forever (fail-closed, but still a denial of
            // service).
            if (name.Equals(installerName, StringComparison.OrdinalIgnoreCase))
                return hash.ToLowerInvariant();
        }

        return null;
    }

    /// <summary>
    /// Seconds without a single byte before the installer download is
    /// declared stalled (REL-21): <see cref="HttpClient.Timeout"/> covers
    /// only the headers, so a silently dead connection needs its own bound.
    /// Mutable for tests.
    /// </summary>
    internal static TimeSpan DownloadIdleTimeout = TimeSpan.FromSeconds(120);

    internal const int DownloadAttempts = 3;

    private static bool IsTransientDownloadFailure(Exception ex) => ex switch
    {
        UserMessageException user => user.Key is
            "update.error.download_stalled" or
            "update.error.incomplete" or
            "update.error.empty",
        HttpRequestException => true,
        IOException => true,
        TimeoutException => true,
        _ => false,
    };

    /// <summary>
    /// Races every read against <see cref="DownloadIdleTimeout"/> so a peer
    /// that stops sending without closing the connection cannot pin the
    /// progress bar forever (REL-21).
    /// </summary>
    private static async Task<int> ReadWithIdleTimeoutAsync(
        Stream stream, Memory<byte> buffer, TimeSpan idleTimeout, CancellationToken token)
    {
        var readTask = stream.ReadAsync(buffer, token).AsTask();
        var winner = await Task.WhenAny(readTask, Task.Delay(idleTimeout, token));
        if (winner == readTask) return await readTask;

        token.ThrowIfCancellationRequested();

        // Abandon the read (disposing the response completes it) while
        // observing its eventual fault (REL-24 hygiene).
        _ = readTask.ContinueWith(
            t => _ = t.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        throw new UserMessageException("update.error.download_stalled",
            ("seconds", (int)idleTimeout.TotalSeconds));
    }

    public static async Task DownloadInstallerAsync(
        UpdateInfo info,
        string destinationPath,
        IProgress<double>? progress,
        CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(info.DownloadUrl))
            throw new UserMessageException("update.no_installer");

        // REL-27: retry transient breaks with a backoff instead of failing
        // the whole update on one dropped connection. No Range-resume: every
        // attempt restarts the ".part" file (documented behaviour).
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await DownloadInstallerOnceAsync(info, destinationPath, progress, token);
                return;
            }
            catch (Exception ex) when (
                attempt < DownloadAttempts &&
                !token.IsCancellationRequested &&
                IsTransientDownloadFailure(ex))
            {
                LogService.Warning(
                    $"Installer download attempt {attempt}/{DownloadAttempts} failed: {ex.Message}");
                await Task.Delay(TimeSpan.FromSeconds(2 * attempt), token);
            }
        }
    }

    private static async Task DownloadInstallerOnceAsync(
        UpdateInfo info,
        string destinationPath,
        IProgress<double>? progress,
        CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        var partPath = destinationPath + ".part";
        try
        {
            using var response = await Http.GetAsync(info.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();

            var total = response.Content.Headers.ContentLength ?? info.Size;
            long done = 0;

            await using (var input = await response.Content.ReadAsStreamAsync(token))
            await using (var output = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None,
                             256 * 1024, FileOptions.Asynchronous))
            {
                var buffer = new byte[256 * 1024];
                while (true)
                {
                    var read = await ReadWithIdleTimeoutAsync(
                        input, buffer.AsMemory(), DownloadIdleTimeout, token);
                    if (read <= 0) break;

                    await output.WriteAsync(buffer.AsMemory(0, read), token);
                    done += read;
                    if (total > 0) progress?.Report(done * 100.0 / total);
                }
            }

            if (done <= 0)
                throw new UserMessageException("update.error.empty");
            if (total > 0 && done != total)
                throw new UserMessageException("update.error.incomplete",
                    ("expected", total), ("actual", done));

            File.Move(partPath, destinationPath, true);
        }
        finally
        {
            try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
        }
    }

    public static bool IsNewer(string candidate, string current)
    {
        var next = ParseVersion(candidate);
        var existing = ParseVersion(current);
        var length = Math.Max(next.Numbers.Length, existing.Numbers.Length);
        for (var i = 0; i < length; i++)
        {
            var a = i < next.Numbers.Length ? next.Numbers[i] : 0;
            var b = i < existing.Numbers.Length ? existing.Numbers[i] : 0;
            if (a != b) return a > b;
        }

        // Same core version: compare prerelease (UPD-02 core, UPD-03 policy).
        return ComparePreRelease(next.PreRelease, existing.PreRelease) > 0;
    }

    /// <summary>
    /// Prerelease comparison (UPD-02 core, UPD-03 policy): identifiers are
    /// dot-separated and compared pairwise — numeric ones numerically,
    /// alphanumeric ones lexically first with a trailing digit run compared
    /// numerically — with numeric identifiers sorting before alphanumeric
    /// ones. An absent prerelease (a release) is greater than any
    /// prerelease. Build metadata is already stripped by ParseVersion.
    ///
    /// NOTE (UPD-03): the numeric-tail rule deviates from SemVer §11 on
    /// purpose — SemVer compares a purely alphanumeric identifier strictly
    /// lexically, which would make "beta10" &lt; "beta2". WallLift keeps
    /// the human-friendly counter order ("beta10" &gt; "beta2"); this is a
    /// documented deviation, not SemVer-conformant behaviour.
    /// </summary>
    internal static int ComparePreRelease(string candidate, string current)
    {
        var aEmpty = string.IsNullOrEmpty(candidate);
        var bEmpty = string.IsNullOrEmpty(current);
        if (aEmpty && bEmpty) return 0;
        if (aEmpty) return 1;   // release > prerelease
        if (bEmpty) return -1;

        var aParts = candidate.Split('.');
        var bParts = current.Split('.');
        var count = Math.Max(aParts.Length, bParts.Length);

        for (var i = 0; i < count; i++)
        {
            // A version with fewer identifiers is the lower one when the
            // shared prefix is identical (SemVer: "beta" < "beta.1").
            if (i >= aParts.Length) return -1;
            if (i >= bParts.Length) return 1;

            if (aParts[i] == bParts[i]) continue;

            var result = CompareIdentifier(aParts[i], bParts[i]);
            if (result != 0) return result;
        }

        return 0;
    }

    private static int CompareIdentifier(string left, string right)
    {
        var leftNumeric = IsNumericIdentifier(left);
        var rightNumeric = IsNumericIdentifier(right);

        if (leftNumeric && rightNumeric) return CompareNumericIdentifier(left, right);
        // Numeric identifiers always have lower precedence (SemVer §11.3).
        if (leftNumeric != rightNumeric) return leftNumeric ? -1 : 1;

        // Both alphanumeric. Compare the leading letters lexically first and
        // then any trailing digit run numerically, so "beta2" < "beta10"
        // instead of the counter-intuitive ASCII order. Deliberate deviation
        // from SemVer §11 (UPD-03 policy B).
        var (leftText, leftDigits) = SplitIdentifier(left);
        var (rightText, rightDigits) = SplitIdentifier(right);

        var textResult = string.CompareOrdinal(leftText, rightText);
        if (textResult != 0) return Math.Sign(textResult);

        if (leftDigits.Length == 0 && rightDigits.Length == 0) return 0;
        if (leftDigits.Length == 0) return -1;
        if (rightDigits.Length == 0) return 1;
        return CompareNumericIdentifier(leftDigits, rightDigits);
    }

    /// <summary>Splits "beta10" into ("beta", "10"); "alpha" into ("alpha", "").</summary>
    private static (string Text, string Digits) SplitIdentifier(string value)
    {
        var i = value.Length;
        while (i > 0 && char.IsAsciiDigit(value[i - 1])) i--;
        return (value[..i], value[i..]);
    }

    private static bool IsNumericIdentifier(string value)
        => value.Length > 0 && value.All(char.IsAsciiDigit);

    private static int CompareNumericIdentifier(string left, string right)
    {
        // Leading zeroes are forbidden by SemVer but tolerated here; compare
        // by length first to avoid overflowing on long digit strings.
        if (left.Length != right.Length) return left.Length < right.Length ? -1 : 1;
        return string.CompareOrdinal(left, right);
    }

    public static string ComputeSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    /// <summary>
    /// Publisher pin for update installers (SEC-02/SEC-03). The signature
    /// subject must contain an exact <c>CN=</c> or <c>O=</c> equal to
    /// <see cref="ExpectedPublisher"/> — substrings such as
    /// <c>CN=NotWallLift</c> or <c>CN=WallLift Project</c> are rejected.
    /// </summary>
    public const string ExpectedPublisher = "WallLift";

    private static readonly string[] PublisherAttributes = { "CN", "O" };

    /// <summary>
    /// SEC-14: SHA1 thumbprint of the expected *signing certificate*. Empty
    /// until the WallLift certificate exists — once the CI secrets provide
    /// one, fill it here so a foreign certificate whose subject happens to
    /// read <c>CN=WallLift</c> (another company/jurisdiction) is rejected;
    /// the subject comparison then only remains a secondary check.
    /// Mutable so tests can exercise both paths.
    /// </summary>
    internal static string? ExpectedPublisherThumbprint;

    public static bool IsTrustedPublisher(string subject)
    {
        if (string.IsNullOrWhiteSpace(subject)) return false;

        foreach (var (key, value) in ParseDistinguishedName(subject))
        {
            if (!PublisherAttributes.Contains(key, StringComparer.OrdinalIgnoreCase)) continue;
            if (value.Equals(ExpectedPublisher, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Splits an RFC 2253 distinguished name into attribute/value pairs,
    /// honouring <c>\,</c> style escapes.
    /// </summary>
    internal static IEnumerable<(string Key, string Value)> ParseDistinguishedName(string subject)
    {
        foreach (var part in SplitUnescaped(subject, ','))
        {
            var trimmed = part.Trim();
            if (trimmed.Length == 0) continue;

            var eq = trimmed.IndexOf('=');
            if (eq <= 0) continue;

            var key = trimmed[..eq].Trim();
            var value = Unescape(trimmed[(eq + 1)..].Trim());
            if (key.Length > 0 && value.Length > 0)
                yield return (key, value);
        }
    }

    private static IEnumerable<string> SplitUnescaped(string text, char separator)
    {
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\') { i++; continue; }
            if (text[i] != separator) continue;
            yield return text[start..i];
            start = i + 1;
        }
        yield return text[start..];
    }

    private static string Unescape(string value)
    {
        if (!value.Contains('\\')) return value;
        var sb = new System.Text.StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 1 < value.Length) { i++; sb.Append(value[i]); }
            else sb.Append(value[i]);
        }
        return sb.ToString();
    }

    /// <summary>
    /// A downloaded update is launchable only when the SHA256 matched a
    /// pinned value AND the Authenticode signature names our publisher.
    /// </summary>
    /// <param name="actualThumbprint">
    /// SEC-14: signer certificate thumbprint — checked against
    /// <see cref="ExpectedPublisherThumbprint"/> when a pin is configured.
    /// </param>
    public static (bool Ok, string Key) ValidateInstaller(
        string? expectedSha256, string actualSha256, bool signatureOk, string signatureSubject,
        string? actualThumbprint = null)
    {
        if (string.IsNullOrWhiteSpace(expectedSha256))
            return (false, "update.reject.no_hash");
        if (!string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
            return (false, "update.reject.hash_mismatch");
        if (!signatureOk)
            return (false, "update.reject.unsigned");
        if (!IsTrustedPublisher(signatureSubject))
            return (false, "update.reject.publisher");

        // SEC-14: when a certificate is pinned, a matching subject alone is
        // not enough — the exact certificate must be the expected one.
        var pinned = ExpectedPublisherThumbprint;
        if (!string.IsNullOrWhiteSpace(pinned))
        {
            if (string.IsNullOrWhiteSpace(actualThumbprint) ||
                !string.Equals(actualThumbprint.Trim(), pinned.Trim(), StringComparison.OrdinalIgnoreCase))
                return (false, "update.reject.thumbprint");
        }

        return (true, "");
    }

    private static (int[] Numbers, string PreRelease) ParseVersion(string value)
    {
        value = (value ?? "").Trim().TrimStart('v', 'V');
        var plus = value.IndexOf('+');
        if (plus >= 0) value = value[..plus];
        var dash = value.IndexOf('-');
        var preRelease = dash >= 0 ? value[(dash + 1)..] : "";
        var core = dash >= 0 ? value[..dash] : value;
        var numbers = core.Split('.')
            .Select(part => int.TryParse(part, out var number) ? number : 0)
            .ToArray();
        return (numbers, preRelease);
    }
}
