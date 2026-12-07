using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// BLD-22: infrastructure hygiene — <c>.gitattributes</c> (line-ending
/// normalization so a clean clone produces identical diffs),
/// <c>packages.lock.json</c> for both projects (reproducible restore) and
/// <c>TreatWarningsAsErrors</c> for Release (the release checklist demands
/// 0 warnings, and a new warning must fail CI instead of merely printing
/// itself). Everything here is structural on purpose: a clean clone must
/// not depend on the state of the machine that committed the code, and
/// none of these files may disappear in a "cleanup" commit.
/// </summary>
public class BuildHygieneTests
{
    private static string Root
    {
        get
        {
            var dir = AppContext.BaseDirectory;
            while (dir is not null && !File.Exists(Path.Combine(dir, "WallLift.csproj")))
                dir = Path.GetDirectoryName(dir);
            return dir ?? throw new InvalidOperationException("Project root not found.");
        }
    }

    private static string Read(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { Root }.Concat(parts).ToArray()));

    [Fact]
    public void GitAttributesNormalizesLineEndings()
    {
        // Without this file the index mixes CRLF and LF blobs (96 LF files
        // at the audit), so every fresh clone produced whole-file diffs.
        var attributes = Read(".gitattributes");

        Assert.Contains("* text=auto", attributes);
    }

    [Fact]
    public void LockFilesExistForBothProjectsAndAreWiredUp()
    {
        var mainLock = Path.Combine(Root, "packages.lock.json");
        var testsLock = Path.Combine(Root, "WallLift.Tests", "packages.lock.json");

        Assert.True(File.Exists(mainLock), "packages.lock.json for WallLift.csproj is missing");
        Assert.True(File.Exists(testsLock), "WallLift.Tests/packages.lock.json is missing");

        // The lock must pin the direct dependencies, including the SEC-18
        // access-control packages — an empty or stale file would restore
        // just as happily and defeat the whole point.
        var main = File.ReadAllText(mainLock);
        Assert.Contains("MaterialDesignThemes", main);
        Assert.Contains("System.IO.Pipes.AccessControl", main);
        Assert.Contains("System.Threading.AccessControl", main);
        Assert.Contains("xunit", File.ReadAllText(testsLock));

        // Both projects must opt in — the file alone is not a contract
        // until restore is told to keep it in sync.
        AssertLockFileEnabled(Path.Combine(Root, "WallLift.csproj"));
        AssertLockFileEnabled(Path.Combine(Root, "WallLift.Tests", "WallLift.Tests.csproj"));
    }

    [Fact]
    public void ReleaseBuildTreatsWarningsAsErrors()
    {
        // docs/release-checklist.md step 3: "0 warnings/errors". Debug must
        // stay warning-only, hence the Release condition that both asserts
        // below depend on.
        AssertReleaseWarningsAsErrors(Path.Combine(Root, "WallLift.csproj"));
        AssertReleaseWarningsAsErrors(Path.Combine(Root, "WallLift.Tests", "WallLift.Tests.csproj"));
    }

    private static void AssertLockFileEnabled(string csproj)
    {
        var doc = XDocument.Load(csproj);
        var enabled = doc.Descendants("RestorePackagesWithLockFile")
            .Any(e => string.Equals(e.Value.Trim(), "true", StringComparison.OrdinalIgnoreCase));

        Assert.True(enabled,
            Path.GetFileName(csproj) + " must set RestorePackagesWithLockFile=true (BLD-22)");
    }

    private static void AssertReleaseWarningsAsErrors(string csproj)
    {
        var doc = XDocument.Load(csproj);

        // The Release gate may sit on the property itself or on the whole
        // PropertyGroup — both are valid MSBuild; what must not happen is an
        // unconditional flag that also breaks Debug builds.
        var flag = doc.Descendants("TreatWarningsAsErrors")
            .Where(e => string.Equals(e.Value.Trim(), "true", StringComparison.OrdinalIgnoreCase))
            .Any(e =>
            {
                var own = e.Attribute("Condition")?.Value ?? "";
                var group = e.Parent?.Attribute("Condition")?.Value ?? "";
                const string releaseGate = "'$(Configuration)' == 'Release'";
                return own.Contains(releaseGate, StringComparison.Ordinal)
                    || group.Contains(releaseGate, StringComparison.Ordinal);
            });

        Assert.True(flag,
            "Release must fail on a new warning: a Release-gated TreatWarningsAsErrors=true " +
            "is missing in " + Path.GetFileName(csproj));
    }
}
