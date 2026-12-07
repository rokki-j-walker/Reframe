using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// DOC-13…DOC-16: the documentation must only reference things that exist.
///
/// The 2026-12-07 audit found README launching a gitignored .lnk (so step one
/// of «Запуск» failed on a clean clone), a release checklist pointing at a
/// non-existent processing harness, a CHANGELOG whose [0.3.0] date preceded
/// its content, and docs missing <c>output_base_dir</c>, the warnings report
/// and the local /DMyAppVersion wiring. These tests pin the corrected facts,
/// in the spirit of <c>BackupRestoreDocTests</c>.
/// </summary>
public class DocsConsistencyTests
{
    private static readonly string Root = FindRepoRoot();

    /// <summary>Docs whose every file/command reference must resolve (DOC-14).</summary>
    private static readonly string[] ReferenceDocs =
    {
        Path.Combine("docs", "developer-guide.md"),
        Path.Combine("docs", "release-checklist.md"),
    };

    private static readonly string[] PathExtensions =
        { ".csproj", ".ps1", ".iss", ".md", ".yml", ".yaml", ".json", ".txt", ".exe", ".pubxml" };

    private static string FindRepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "WallLift.csproj")))
            dir = Path.GetDirectoryName(dir);
        return dir ?? throw new InvalidOperationException("WallLift.csproj not found above " + AppContext.BaseDirectory);
    }

    private static string Read(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { Root }.Concat(parts).ToArray()));

    private static string TargetFramework()
    {
        var m = Regex.Match(Read("WallLift.csproj"), "<TargetFramework>([^<]+)</TargetFramework>");
        Assert.True(m.Success, "WallLift.csproj must declare <TargetFramework>");
        return m.Groups[1].Value;
    }

    // ---------------------------------------------------------------- DOC-13

    [Fact]
    public void ReadmeLaunchInstructionsWorkOnACleanClone()
    {
        var readme = Read("README.md");
        var gitignore = Read(".gitignore");

        // The old first launch command pointed at a shortcut that *.lnk
        // keeps out of the repository: "Cannot find path" on every clone.
        Assert.DoesNotContain(".\\WallLift.lnk", readme);
        RequireContains("*.lnk", gitignore, "the shortcut stays ignored; the README must not depend on it");
        RequireContains("`.gitignore`", readme, "README must explain why no shortcut ships");

        // The documented start must build first and must name a path that
        // actually exists for this project's TargetFramework.
        Assert.Contains("dotnet build WallLift.csproj", readme);
        var tfm = TargetFramework();
        Assert.Contains($".\\bin\\Debug\\{tfm}\\WallLift.exe", readme);

        // Both publish profiles exist — the README used to claim x64 only.
        Assert.Contains("win-arm64", readme);
        Assert.True(File.Exists(Path.Combine(Root, "Properties", "PublishProfiles", "win-arm64.pubxml")));
        Assert.True(File.Exists(Path.Combine(Root, "Properties", "PublishProfiles", "win-x64.pubxml")));
    }

    // ---------------------------------------------------------------- DOC-14

    [Fact]
    public void DeveloperGuideAndReleaseChecklistOnlyReferenceExistingFiles()
    {
        foreach (var relative in ReferenceDocs)
        {
            var text = Read(relative.Split(Path.DirectorySeparatorChar));

            // The removed defect: a glob that matched nothing at all.
            Assert.DoesNotContain("**/*harness*", text);
            Assert.DoesNotContain("Harness обработки", text);

            // Commands in fenced blocks and inline: check their path tokens.
            foreach (var line in text.Split('\n'))
            {
                var trimmed = line.Trim();
                if (trimmed.StartsWith("dotnet ", StringComparison.Ordinal) ||
                    trimmed.StartsWith("npx ", StringComparison.Ordinal))
                    AssertCommandReferences(trimmed, relative);
            }

            // Backticked references outside code fences.
            var withoutFences = Regex.Replace(text, @"```[\s\S]*?```", " ");
            foreach (Match match in Regex.Matches(withoutFences, "`([^`\n]+)`"))
            {
                var span = match.Groups[1].Value;

                if (span.Contains(' '))
                {
                    if (span.StartsWith("dotnet ", StringComparison.Ordinal) ||
                        span.StartsWith("npx ", StringComparison.Ordinal))
                        AssertCommandReferences(span, relative);
                    continue;
                }

                if (span == "WallLift.Tests")
                {
                    Assert.True(Directory.Exists(Path.Combine(Root, "WallLift.Tests")),
                        relative + ": WallLift.Tests directory is missing");
                    continue;
                }

                // A test class name must be a real test file.
                if (Regex.IsMatch(span, "^[A-Za-z][A-Za-z0-9_]*Tests$"))
                {
                    Assert.True(File.Exists(Path.Combine(Root, "WallLift.Tests", span + ".cs")),
                        relative + $": test class {span} has no file");
                    continue;
                }

                if (LooksLikePath(span))
                    AssertReferenceExists(span, relative);
            }
        }
    }

    [Fact]
    public void ChecklistCommandsPointAtRealTestClasses()
    {
        // Step 5 of the checklist and the Тесты section must name the
        // classes that actually cover EXIF/formats/TIFF/AI.
        var expected = new[] { "ExifOrientationTests", "FormatAndScaleTests", "ImageProcessorIntegrationTests" };

        foreach (var relative in ReferenceDocs)
        {
            var text = Read(relative.Split(Path.DirectorySeparatorChar));
            foreach (var name in expected)
            {
                Assert.Contains(name, text);
                Assert.True(File.Exists(Path.Combine(Root, "WallLift.Tests", name + ".cs")),
                    $"{relative}: {name}.cs is missing");
            }

            // Every --filter the docs hand out must resolve to a test file.
            foreach (Match m in Regex.Matches(text, "FullyQualifiedName~([A-Za-z0-9_]+)"))
            {
                var name = m.Groups[1].Value;
                Assert.True(File.Exists(Path.Combine(Root, "WallLift.Tests", name + ".cs")),
                    $"{relative}: --filter names {name}, which has no file");
            }
        }
    }

    // ---------------------------------------------------------------- DOC-15

    [Fact]
    public void ChangelogStructureAndClaimsMatchTheRepository()
    {
        var changelog = Read("CHANGELOG.md");
        var checklist = Read("docs", "release-checklist.md");

        var unreleased = changelog.IndexOf("## [Unreleased]", StringComparison.Ordinal);
        var v030 = changelog.IndexOf("## [0.3.0]", StringComparison.Ordinal);
        var v020 = changelog.IndexOf("## [0.2.0]", StringComparison.Ordinal);
        Assert.True(unreleased >= 0, "CHANGELOG must have an [Unreleased] section");
        Assert.True(v030 > unreleased, "[Unreleased] must come before the released [0.3.0]");
        Assert.True(v020 > v030, "[0.3.0] must come before [0.2.0]");

        var unreleasedSection = changelog.Substring(unreleased, v030 - unreleased);
        var v030Section = changelog.Substring(v030, v020 - v030);

        // Sprint 10 closed on 2026-12-05 — after the 2026-12-01 release date.
        Assert.DoesNotContain("Sprint 10", v030Section);
        Assert.Contains("Sprint 10 (audit 2026-12-04, closed 2026-12-05", unreleasedSection);

        // The missing entries the audit asked for.
        RequireContains("REG-03", v030Section, "the schema 2 -> 3 legacy archive is part of 0.3.0");
        RequireContains("REL-30", unreleasedSection, "Shutdown(1) on a pre-window crash is a sprint 10 fix");

        // The false claims must be conditional or corrected.
        Assert.DoesNotContain("re-hashed right before launch (`SEC-10`)", changelog);
        RequireContains("SEC-15", unreleasedSection, "the launch-side re-hash is SEC-15, sprint 11");
        RequireContains("BLD-19", changelog, "the CI claim must carry the condition (workflow never ran)");
        RequireContains("Условно", v030Section, "the CI/signing claim must be marked conditional");

        // Tags exist only with an actual release — the repo has none yet,
        // so both documents must say so instead of implying a tag is there.
        Assert.Contains("тег", changelog.ToLowerInvariant());
        Assert.Contains("Теги", changelog);
        Assert.Contains("создание тегов", checklist);
    }

    // ---------------------------------------------------------------- DOC-16

    [Fact]
    public void SettingsSchemaTableMatchesSettingsStorage()
    {
        var schema = Read("docs", "settings-schema.md");
        var source = Read("Services", "SettingsStorage.cs");

        var sourceKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in Regex.Matches(
            source, @"root\[""(?<k>[a-z0-9_]+)""\]|root\.Remove\(""(?<k>[a-z0-9_]+)""\)|\(root,\s*""(?<k>[a-z0-9_]+)"""))
            sourceKeys.Add(m.Groups["k"].Value);

        var docKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match row in Regex.Matches(schema, @"(?m)^\|\s*(?<cell>[^|]*)\|"))
        {
            foreach (Match key in Regex.Matches(row.Groups["cell"].Value, "`([a-z0-9_]+)`"))
                docKeys.Add(key.Groups[1].Value);
        }

        Assert.NotEmpty(sourceKeys);
        Assert.NotEmpty(docKeys);

        var undocumented = sourceKeys.Except(docKeys).OrderBy(k => k).ToList();
        var unknown = docKeys.Except(sourceKeys).OrderBy(k => k).ToList();
        Assert.True(undocumented.Count == 0 && unknown.Count == 0,
            "settings-schema.md is not 1:1 with SettingsStorage — " +
            $"undocumented: [{string.Join(", ", undocumented)}], " +
            $"not read/written by SettingsStorage: [{string.Join(", ", unknown)}]");

        // The specific gap from the audit: read unconditionally, dropped on save.
        Assert.Contains("output_base_dir", docKeys);
        Assert.Contains("root.Remove(\"output_base_dir\")", source);
        Assert.Contains("`output_base_dir`", schema);
    }

    [Fact]
    public void UserGuideCoversWarningsReportAndSecondInstance()
    {
        var guide = Read("docs", "user-guide.md");

        // VIS-20: a warnings-only run writes processing-warnings-*.txt.
        Assert.Contains("processing-warnings-", guide);
        Assert.Contains("processing-errors-", guide);

        // The second instance shows a notice instead of a silent exit.
        Assert.Contains("уже запущен", guide);
        var lang = Read("lang", "en.json");
        Assert.Contains("\"app.already_running\"", lang);
        Assert.Contains("WallLift is already running", lang);
    }

    [Fact]
    public void InstallerBuildPassesTheCsprojVersion()
    {
        var script = Read("scripts", "build-installer.ps1");
        var iss = Read("installer", "WallLift.iss");
        var checklist = Read("docs", "release-checklist.md");

        // BLD-17 only wired this in CI; the local build used the literal.
        Assert.Contains("/DMyAppVersion=$version", script);
        Assert.Contains("WallLift.csproj", script);
        RequireContains("#ifndef MyAppVersion", iss, "the .iss literal must stay behind a guard");

        // The checklist must tell the releaser to rebuild, not trust Output.
        Assert.Contains("Удалить `installer\\Output`", checklist);
        Assert.Contains("scripts/build-installer.ps1", checklist);
    }

    // ------------------------------------------------------------- plumbing

    private static void RequireContains(string expected, string actual, string context) =>
        Assert.True(actual.Contains(expected, StringComparison.Ordinal),
            context + " — missing: " + expected);

    private static bool LooksLikePath(string value) =>
        value.Contains('/') || value.Contains('\\') ||
        PathExtensions.Any(e => value.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    private static void AssertCommandReferences(string command, string origin)
    {
        foreach (var raw in command.Split(' ', '\t'))
        {
            var token = raw.Trim('"');
            if (token.Length == 0 || token.StartsWith("-", StringComparison.Ordinal)) continue;
            if (!LooksLikePath(token)) continue;
            AssertReferenceExists(token, origin + " (command: " + command + ")");
        }
    }

    private static void AssertReferenceExists(string reference, string origin)
    {
        var p = reference.Replace('\\', '/');
        if (p.StartsWith("./", StringComparison.Ordinal)) p = p.Substring(2);

        // ISCC/MSVC switches like /DMyAppVersion are options, not paths.
        if (p.StartsWith("/", StringComparison.Ordinal)) return;

        // Generated at release time / created by the build — never in a clone.
        if (p is "installer/Output" or "SHA256SUMS.txt") return;

        // The README/docs paths for the built exe: verify the TFM, not the
        // artifact (a clean clone has no bin/ yet).
        if (p.StartsWith("bin/", StringComparison.OrdinalIgnoreCase))
        {
            var parts = p.Split('/');
            Assert.True(parts.Length >= 3, origin + ": unexpected bin path " + reference);
            Assert.Equal(TargetFramework(), parts[2]);
            return;
        }

        var full = Path.Combine(Root, p.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(full) || Directory.Exists(full)) return;

        var dir = Path.GetDirectoryName(full) ?? Root;
        var name = Path.GetFileName(full);
        if (Directory.Exists(dir))
        {
            // Glob like docs/* or Themes/*.xaml.
            if (name.Contains('*'))
            {
                if (Directory.GetFiles(dir, name).Length > 0) return;
            }
            // Prefix like Views/AiSettingsPanel (the type has .xaml/.cs).
            else if (Directory.GetFiles(dir, name + "*").Length > 0) return;
        }

        Assert.Fail(origin + ": referenced path does not exist: " + reference);
    }
}
