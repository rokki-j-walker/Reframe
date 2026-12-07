using System;
using System.Linq;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// TST-07: GpuService had no tests at all — the WMI enumeration, the index
/// contract (AI-05), the empty-result fallback and the memoisation were all
/// unguarded. <see cref="GpuService.EnumerationOverride"/> supplies fixtures
/// so none of it needs a real GPU.
/// </summary>
public class GpuServiceTests : IDisposable
{
    private readonly Func<IReadOnlyList<(string Name, long Ram)>>? _originalOverride;

    public GpuServiceTests()
    {
        _originalOverride = GpuService.EnumerationOverride;
        GpuService.ResetCache();
    }

    public void Dispose()
    {
        GpuService.EnumerationOverride = _originalOverride;
        GpuService.ResetCache();
    }

    [Fact]
    public void EmptyEnumerationFallsBackToASingleGpu0()
    {
        GpuService.EnumerationOverride = () => Array.Empty<(string, long)>();

        var options = GpuService.GetOptions();

        var only = Assert.Single(options);
        Assert.Equal(0, only.Index);
        Assert.Equal("GPU 0", only.Name);
    }

    [Fact]
    public void IndexFollowsSystemOrderWhileDisplayPrefersTheDiscreteAdapter()
    {
        // AI-05: -g takes the *Vulkan* index, which we proxy with the system
        // enumeration order — display sorting must never renumber it.
        GpuService.EnumerationOverride = () => new (string, long)[]
        {
            ("Intel(R) UHD Graphics", 1L * 1024 * 1024 * 1024),
            ("NVIDIA GeForce RTX 4080", 8L * 1024 * 1024 * 1024),
        };

        var options = GpuService.GetOptions();

        Assert.Equal(2, options.Count);

        // Display order: the discrete adapter comes first (its Index stays 1),
        // the integrated one follows with its original Index 0.
        Assert.Equal("NVIDIA GeForce RTX 4080", options[0].Name);
        Assert.Equal(1, options[0].Index);
        Assert.False(options[0].IsIntegrated);

        Assert.Equal("Intel(R) UHD Graphics", options[1].Name);
        Assert.Equal(0, options[1].Index);
        Assert.True(options[1].IsIntegrated);
    }

    [Fact]
    public void BlankAndDuplicateNamesAreSkipped()
    {
        GpuService.EnumerationOverride = () => new (string, long)[]
        {
            ("  ", 0),
            ("NVIDIA GeForce", 100),
            ("nvidia geforce", 200), // case-insensitive duplicate
        };

        var options = GpuService.GetOptions();

        var only = Assert.Single(options);
        Assert.Equal("NVIDIA GeForce", only.Name);
        Assert.Equal(100, only.AdapterRam);
    }

    [Fact]
    public void EnumerationIsMemoised()
    {
        var calls = 0;
        GpuService.EnumerationOverride = () =>
        {
            calls++;
            return new (string, long)[] { ("GPU 0", 0) };
        };

        _ = GpuService.GetOptions();
        _ = GpuService.GetOptions();
        _ = GpuService.Resolve(0);

        Assert.Equal(1, calls);
        // The memoised instance is handed out as-is (PERF-12 relies on it).
        Assert.Same(GpuService.GetOptions(), GpuService.GetOptions());
    }

    [Fact]
    public void ResolveFallsBackToTheTechnicalNameForAnUnknownIndex()
    {
        GpuService.EnumerationOverride = () => new (string, long)[] { ("GPU 0", 0) };

        var resolved = GpuService.Resolve(7);

        Assert.Equal(7, resolved.Index);
        // LOC-12: "GPU <id>" is a deliberately non-localized technical id.
        Assert.Equal("GPU 7", resolved.Name);

        var known = GpuService.Resolve(0);
        Assert.Equal("GPU 0", known.Name);
    }

    [Theory]
    [InlineData("Intel(R) UHD Graphics", true)]
    [InlineData("Intel(R) HD Graphics 4600", true)]
    [InlineData("Intel(R) Iris(R) Xe Graphics", true)]
    [InlineData("Radeon(TM) Graphics", true)]
    [InlineData("Microsoft Basic Display Adapter", true)]
    [InlineData("NVIDIA GeForce RTX 4080", false)]
    [InlineData("AMD Radeon RX 7900 XTX", false)]
    public void IntegratedAdaptersAreClassified(string name, bool expected)
    {
        Assert.Equal(expected, GpuService.IsIntegratedName(name));
    }

    [Fact]
    public void ClassificationIsUsedByTheDisplayOrder()
    {
        GpuService.EnumerationOverride = () => new (string, long)[]
        {
            ("Intel(R) UHD Graphics", 8L * 1024 * 1024 * 1024),
            ("NVIDIA GeForce RTX 4080", 1L * 1024 * 1024 * 1024),
        };

        var options = GpuService.GetOptions();

        // The integrated one has more RAM, yet the discrete adapter wins the
        // display order — classification has priority over the RAM tiebreak.
        Assert.Equal("NVIDIA GeForce RTX 4080", options[0].Name);
        Assert.Equal(0, options[1].Index);
    }
}
