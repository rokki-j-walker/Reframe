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

    /// <summary>PERF-15: double-checked — read without the lock, written under it.</summary>
    private static volatile List<GpuOption>? _cache;

    /// <summary>The one in-flight enumeration (Task-cache, PERF-15).</summary>
    private static Task<List<GpuOption>>? _pending;

    /// <summary>
    /// PERF-15: bumped by <see cref="ResetCache"/> so a late result from an
    /// already-abandoned query can never repopulate a dropped list.
    /// </summary>
    private static int _generation;

    /// <summary>
    /// TST-07: test seam for the WMI query — <c>null</c> means "ask Windows".
    /// It exists so the index contract (AI-05), the empty-result fallback and
    /// the memoisation can be tested without a GPU or a WMI round-trip.
    /// </summary>
    internal static Func<IReadOnlyList<(string Name, long Ram)>>? EnumerationOverride;

    /// <summary>
    /// PERF-15: the longest a caller (possibly the UI thread) may wait for a
    /// WMI enumeration before it gets the fallback list. A hung WMI request
    /// therefore costs at most this much instead of freezing the window; the
    /// real list replaces the fallback as soon as the query completes.
    /// </summary>
    internal static TimeSpan EnumerationTimeout { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// PERF-15: seam for the WMI device-change watcher — the factory receives
    /// the invalidation callback and returns the subscription to dispose, so
    /// the wiring can be tested without real WMI events.
    /// </summary>
    internal static Func<Action, IDisposable>? DeviceWatcherFactory;

    private static IDisposable? _deviceWatcher;
    private static bool _watcherStarted;

    /// <summary>TST-07: drops the memoised list so a test can re-enumerate.</summary>
    internal static void ResetCache()
    {
        lock (CacheLock)
        {
            // PERF-15: a generation bump plus dropping the pending task means
            // the next GetOptions starts a fresh enumeration instead of
            // joining one that ResetCache just invalidated.
            _generation++;
            _cache = null;
            _pending = null;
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
    /// <remarks>
    /// PERF-15: the WMI query runs on a background task, never under
    /// <see cref="CacheLock"/>. A caller that arrives while the query is in
    /// flight waits at most <see cref="EnumerationTimeout"/> and otherwise
    /// gets the fallback list — opening the AI settings can no longer hang
    /// the UI thread on a stuck WMI request.
    /// </remarks>
    public static IReadOnlyList<GpuOption> GetOptions()
    {
        var cached = _cache;
        if (cached is not null) return cached;

        Task<List<GpuOption>> pending;
        lock (CacheLock)
        {
            cached = _cache;
            if (cached is not null) return cached;

            if (_pending is null)
            {
                var generation = _generation;
                _pending = Task.Run(() =>
                {
                    var list = Enumerate();
                    lock (CacheLock)
                    {
                        if (generation == _generation)
                        {
                            _cache = list;
                            _pending = null;
                        }
                    }
                    return list;
                });
            }
            pending = _pending;
        }

        // PERF-15: the lock is free while WMI works, and a stuck query only
        // costs the caller this bounded wait.
        try
        {
            if (pending.Wait(EnumerationTimeout)) return pending.Result;
        }
        catch (Exception ex)
        {
            LogService.Error("GPU enumeration failed", ex);
            lock (CacheLock)
            {
                // Let the next caller retry instead of joining a dead task.
                if (ReferenceEquals(_pending, pending)) _pending = null;
            }
            return FallbackOptions();
        }

        LogService.Warning(
            $"GPU enumeration still running after {EnumerationTimeout.TotalSeconds:0.#} s; " +
            "using the fallback list for now (PERF-15)");

        var fallback = FallbackOptions();
        lock (CacheLock)
        {
            // Publish it only while the same query is still in flight — the
            // completing task overwrites this with the real list, and a
            // ResetCache in between must stay respected. Caching keeps a
            // hung WMI request from charging the timeout on every call.
            if (ReferenceEquals(_pending, pending) && _cache is null)
                _cache = fallback;
        }
        return fallback;
    }

    /// <summary>The blocking WMI/fixture work — never called under the lock.</summary>
    private static List<GpuOption> Enumerate()
    {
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
                    catch (Exception ex)
                    {
                        // AdapterRAM is a display hint only (see AI-05): a
                        // broken value must not fail the whole enumeration.
                        LogService.Warning($"Cannot read AdapterRAM for '{name}': {ex.Message}");
                    }

                    names.Add((name, ram));
                }
            }
        }
        catch (Exception ex)
        {
            LogService.Error("Failed to enumerate GPUs", ex);
        }

        return BuildOptions(names);
    }

    private static List<GpuOption> BuildOptions(List<(string Name, long Ram)> names)
    {
        if (names.Count == 0)
            names.Add(("GPU 0", 0));

        // AI-05: Index comes straight from the system enumeration order.
        return names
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
    }

    private static List<GpuOption> FallbackOptions()
        => BuildOptions(new List<(string Name, long Ram)> { ("GPU 0", 0) });

    /// <summary>
    /// PERF-12: the first <see cref="GetOptions"/> runs a WMI query — warm
    /// the cache from a background thread at startup so opening the AI
    /// settings never blocks the UI thread on it. Also starts the
    /// device-change watcher (PERF-15).
    /// </summary>
    public static void Prefetch()
    {
        StartDeviceWatcher();
        _ = Task.Run(() =>
        {
            try { GetOptions(); }
            catch (Exception ex) { LogService.Error("GPU prefetch failed", ex); }
        });
    }

    /// <summary>
    /// PERF-15: subscribes to GPU add/remove events once (idempotent), so a
    /// cached list never outlives the hardware it describes — plugging an
    /// eGPU or swapping a driver drops the memoised list and the next
    /// <see cref="GetOptions"/> re-enumerates. Started from
    /// <see cref="Prefetch"/> (app startup); failures are logged and never
    /// break startup.
    /// </summary>
    internal static void StartDeviceWatcher()
    {
        lock (CacheLock)
        {
            if (_watcherStarted) return;
            _watcherStarted = true;
        }

        try
        {
            // The field keeps the subscription rooted for the process
            // lifetime (and is the read the compiler requires); a second
            // start is prevented by _watcherStarted above.
            _deviceWatcher?.Dispose();
            _deviceWatcher = DeviceWatcherFactory is { } factory
                ? factory(OnDevicesChanged)
                : new VideoControllerChangeWatcher(OnDevicesChanged);
        }
        catch (Exception ex)
        {
            LogService.Error(
                "GPU change watcher failed to start; the cached GPU list will not be " +
                "invalidated on device changes until the app is restarted", ex);
        }
    }

    private static void OnDevicesChanged()
    {
        LogService.Info("GPU set changed; dropping the cached GPU list (PERF-15)");
        ResetCache();
    }

    /// <summary>
    /// PERF-15: WMI events for video controllers appearing/disappearing —
    /// each subscription is created independently so one failing query does
    /// not take the other down or abort the startup wiring.
    /// </summary>
    private sealed class VideoControllerChangeWatcher : IDisposable
    {
        private readonly List<ManagementEventWatcher> _watchers = new();

        public VideoControllerChangeWatcher(Action onChanged)
        {
            Add("SELECT * FROM __InstanceCreationEvent WITHIN 2 " +
                "WHERE TargetInstance ISA \"Win32_VideoController\"", onChanged);
            Add("SELECT * FROM __InstanceDeletionEvent WITHIN 2 " +
                "WHERE TargetInstance ISA \"Win32_VideoController\"", onChanged);
        }

        private void Add(string query, Action onChanged)
        {
            try
            {
                var watcher = new ManagementEventWatcher(query);
                watcher.EventArrived += (_, _) => onChanged();
                watcher.Start();
                _watchers.Add(watcher);
            }
            catch (Exception ex)
            {
                LogService.Warning($"GPU change watcher query failed to start: {ex.Message}");
            }
        }

        public void Dispose()
        {
            foreach (var watcher in _watchers)
            {
                try { watcher.Stop(); }
                catch (Exception ex) { LogService.Warning($"GPU change watcher stop failed: {ex.Message}"); }
                watcher.Dispose();
            }
        }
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
