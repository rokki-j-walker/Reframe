using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;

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
    private static List<GpuOption>? _cache;

    public static IReadOnlyList<GpuOption> GetOptions()
    {
        if (_cache is not null) return _cache;

        var names = new List<(string Name, long Ram)>();
        try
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
        catch (Exception ex)
        {
            LogService.Error("Failed to enumerate GPUs", ex);
        }

        if (names.Count == 0)
            names.Add(("GPU 0", 0));

        // Real-ESRGAN/Vulkan usually enumerates the discrete adapter first.
        // WMI often returns the integrated GPU first, so order by type/memory.
        _cache = names
            .OrderBy(x => IsIntegratedName(x.Name) ? 1 : 0)
            .ThenByDescending(x => x.Ram)
            .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select((item, index) => new GpuOption
            {
                Index = index,
                Name = item.Name,
                AdapterRam = item.Ram,
                IsIntegrated = IsIntegratedName(item.Name),
            })
            .ToList();
        return _cache;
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
