using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;

namespace WallLift.Services;

public sealed class GpuOption
{
    public int Index { get; init; }
    public string Name { get; init; } = "";
    public string Display => $"{Index} — {Name}";

    public override string ToString() => Display;
}

public static class GpuService
{
    private static List<GpuOption>? _cache;

    public static IReadOnlyList<GpuOption> GetOptions()
    {
        if (_cache is not null) return _cache;

        var names = new List<string>();
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController");
            foreach (var item in searcher.Get())
            {
                var name = item["Name"]?.ToString()?.Trim();
                if (!string.IsNullOrWhiteSpace(name) &&
                    !names.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    names.Add(name);
                }
            }
        }
        catch (Exception ex)
        {
            LogService.Error("Failed to enumerate GPUs", ex);
        }

        if (names.Count == 0)
            names.Add("GPU 0");

        _cache = names
            .Select((name, index) => new GpuOption { Index = index, Name = name })
            .ToList();
        return _cache;
    }

    public static GpuOption Resolve(int index)
    {
        var options = GetOptions();
        return options.FirstOrDefault(x => x.Index == index)
               ?? new GpuOption { Index = index, Name = $"GPU {index}" };
    }
}
