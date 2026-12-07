using System;
using System.Collections.Concurrent;
using System.IO;

namespace WallLift.Services;

/// <summary>
/// SEC-16: launch gate for the pinned AI executables.
///
/// The SHA256 pins used to be checked only by an explicit Verify/Download,
/// so between that check and <c>Process.Start</c> the binary in
/// <c>%APPDATA%\WallLift\ai\tools\</c> could be swapped and would still run
/// (a UAC-bypass-class issue when WallLift is elevated). Every session now
/// deep-verifies each pinned tool once, right before its first launch, and
/// remembers the outcome for the rest of the session.
///
/// AI-03 is preserved: only files under the tools directory with a pin on
/// record are hashed — a custom build (even one that reuses the pinned file
/// name) is never compared against the default pins.
/// </summary>
internal static class AiLaunchGuard
{
    /// <summary>Full path (case-insensitive) → result of this session's check.</summary>
    private static readonly ConcurrentDictionary<string, bool> Verified =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Serialises the fresh hash computation: AI workers run files in
    /// parallel (MaxWorkers &gt; 1), so two files must not both miss the
    /// cache and hash the same binary twice — the session promise is
    /// "verified once, before the first launch".
    /// </summary>
    private static readonly object CheckLock = new();

    /// <summary>
    /// SEC-16 test seam: invoked with the path on every *fresh* hash
    /// computation, so a test can prove that AssetIntegrity.Verify ran
    /// before Process.Start — and ran only once per session.
    /// </summary>
    internal static Action<string>? OnVerify;

    /// <summary>Drops the session cache and the seam (tests only).</summary>
    internal static void ResetForTests()
    {
        Verified.Clear();
        OnVerify = null;
    }

    /// <summary>
    /// Fail-closed gate: deep-verifies the pinned executable once per
    /// session and throws <see cref="UserMessageException"/>
    /// (assets.error.hash_mismatch) when it does not match its pin.
    /// Custom builds and unpinned files are skipped (AI-03).
    /// </summary>
    public static void EnsureVerified(string path)
    {
        if (!ShouldCheck(path, out var full, out var fileName)) return;

        bool ok;
        lock (CheckLock)
        {
            if (!Verified.TryGetValue(full, out ok))
                ok = CheckNow(full, fileName);
        }

        if (!ok) throw Mismatch(fileName);
    }

    /// <summary>
    /// Log-only variant used by the helper's own pre-launch check. The
    /// pipeline gate (<see cref="EnsureVerified"/>) already blocks a swapped
    /// binary before a batch starts; this second line covers direct helper
    /// launches and reports the mismatch loudly without turning an installed
    /// helper into a batch failure (the check still runs before every first
    /// launch of the session — the AC of SEC-16).
    /// </summary>
    public static void VerifyAndLog(string path)
    {
        if (!ShouldCheck(path, out var full, out var fileName)) return;

        bool ok;
        bool fresh;
        lock (CheckLock)
        {
            fresh = !Verified.TryGetValue(full, out ok);
            // A cached failure already went through AssetIntegrity.Verify's
            // own logging — no repeat noise per file.
            if (fresh) ok = CheckNow(full, fileName);
        }

        if (fresh && !ok)
            LogService.Error(
                $"SEC-16: {fileName} does not match its pinned checksum; the processing " +
                "pipeline blocks this tool before a batch starts (see ImageProcessor).");
    }

    /// <summary>True for a file under the tools dir that has a pin on record.</summary>
    private static bool ShouldCheck(string? path, out string full, out string fileName)
    {
        full = "";
        fileName = "";
        if (string.IsNullOrWhiteSpace(path)) return false;

        full = Path.GetFullPath(path);
        fileName = Path.GetFileName(full);

        // AI-03: no pin on record (custom tool name) — never hash it.
        if (AssetIntegrity.ExpectedFor(fileName) is null) return false;

        // AI-03: the pins describe WallLift's own install only. Callers
        // reach this point after File.Exists, so GetFullPath cannot throw.
        var tools = Path.GetFullPath(AiAssetsService.ToolsDir);
        return full.StartsWith(tools + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);
    }

    private static bool CheckNow(string full, string fileName)
    {
        OnVerify?.Invoke(full);
        var ok = AssetIntegrity.Verify(full, fileName, out _, out _);
        Verified[full] = ok;
        return ok;
    }

    private static UserMessageException Mismatch(string fileName)
        => new("assets.error.hash_mismatch",
            ("name", fileName),
            ("expected", AssetIntegrity.ExpectedFor(fileName) ?? "?"));
}
