using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Threading.Tasks;

namespace WallLift.Services;

public sealed class GpuOption
{
    public int Index { get; init; }
    public string Name { get; init; } = "";
    public long AdapterRam { get; init; }
    public bool IsIntegrated { get; init; }
    public string Display => $"{Index} — {Name}";

    public override string ToString() => Display;
}

public static class GpuService
{
    private static readonly object CacheLock = new();
    private static List<GpuOption>? _cache;

    /// <summary>
    /// TST-07: test seam for the WMI query — <c>null</c> means "ask Windows".
    /// It exists so the index contract (AI-05), the empty-result fallback and
    /// the memoisation can be tested without a GPU or a WMI round-trip.
    /// </summary>
    internal static Func<IReadOnlyList<(string Name, long Ram)>>? EnumerationOverride;

    /// <summary>TST-07: drops the memoised list so a test can re-enumerate.</summary>
    internal static void ResetCache()
    {
        lock (CacheLock)
        {
            _cache = null;
        }
    }

    /// <summary>
    /// AI-05: <see cref="GpuOption.Index"/> is what ImageProcessor passes to
    /// Real-ESRGAN as <c>-g</c>. The tool numbers its devices in *Vulkan*
    /// enumeration order; without a Vulkan runtime we cannot query that
    /// order, so the index follows the system (WMI/PnP) enumeration order —
    /// the closest available proxy — and is never renumbered by our
    /// display sorting below. A driver that still enumerates differently is
    /// caught at runtime: the tool rejects the index and
    /// <c>ImageProcessor.BuildAiAttempts</c> retries the other candidates
    /// (self-healing).
    /// NOTE: <c>Win32_VideoController.AdapterRAM</c> is uint32 and truncates
    /// values above 4 GB — RAM is a display hint only, never an identity.
    /// </summary>
    public static IReadOnlyList<GpuOption> GetOptions()
    {
        lock (CacheLock)
        {
            if (_cache is not null) return _cache;

            var names = new List<(string Name, long Ram)>();
            try
            {
                if (EnumerationOverride is { } fixture)
                {
                    // TST-07: same filtering rules as the WMI path, minus the
                    // ManagementObject plumbing.
                    foreach (var (rawName, ram) in fixture())
                    {
                        var name = rawName?.Trim();
                        if (string.IsNullOrWhiteSpace(name) ||
                            names.Any(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)))
                            continue;
                        names.Add((name, ram));
                    }
                }
                else
                {
                    using var searcher = new ManagementObjectSearcher(
                        "SELECT Name, AdapterRAM FROM Win32_VideoController");
                    foreach (var item in searcher.Get())
                    {
                        var name = item["Name"]?.ToString()?.Trim();
                        if (string.IsNullOrWhiteSpace(name) ||
                            names.Any(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)))
                            continue;

                        long ram = 0;
                        try
                        {
                            var raw = item["AdapterRAM"];
                            if (raw is not null && long.TryParse(raw.ToString(), out var parsed)) ram = parsed;
                        }
                        catch { }

                        names.Add((name, ram));
                    }
                }
            }
            catch (Exception ex)
            {
                LogService.Error("Failed to enumerate GPUs", ex);
            }

            if (names.Count == 0)
                names.Add(("GPU 0", 0));

            // AI-05: Index comes straight from the system enumeration order.
            _cache = names
                .Select((item, index) => new GpuOption
                {
                    Index = index,
                    Name = item.Name,
                    AdapterRam = item.Ram,
                    IsIntegrated = IsIntegratedName(item.Name),
                })
                // Display/preference order only — it never renumbers Index:
                // show the discrete adapter first so the natural choice is
                // the powerful one.
                .OrderBy(x => x.IsIntegrated ? 1 : 0)
                .ThenByDescending(x => x.AdapterRam)
                .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            return _cache;
        }
    }

    /// <summary>
    /// PERF-12: the first <see cref="GetOptions"/> runs a WMI query — warm
    /// the cache from a background thread at startup so opening the AI
    /// settings never blocks the UI thread on it.
    /// </summary>
    public static void Prefetch()
    {
        _ = Task.Run(() =>
        {
            try { GetOptions(); }
            catch (Exception ex) { LogService.Error("GPU prefetch failed", ex); }
        });
    }

    public static bool IsIntegratedName(string name) =>
        name.Contains("Radeon(TM) Graphics", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("Intel(R) HD", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("Intel(R) UHD", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("Intel(R) Iris", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("Microsoft Basic", StringComparison.OrdinalIgnoreCase);

    public static GpuOption Resolve(int index)
    {
        var options = GetOptions();
        return options.FirstOrDefault(x => x.Index == index)
               ?? new GpuOption { Index = index, Name = $"GPU {index}" };
    }
}
