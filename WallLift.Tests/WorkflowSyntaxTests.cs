using System;
using System.IO;
using System.Linq;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// BLD-19/BLD-20: the workflow used to be rejected by GitHub outright
/// (<c>//</c> instead of <c>#</c> in a comment) and, even once parsed, the
/// Test step's implicit restore stripped the win-x64 RID so
/// <c>publish --no-restore</c> died with NETSDK1047. Both were reproduced
/// locally: `npx js-yaml` exited 1, and the CI step sequence failed at
/// publish. GitHub cannot run a validation step inside a file it refuses to
/// parse, so these guards run offline on every <c>dotnet test</c>.
/// </summary>
public class WorkflowSyntaxTests
{
    private static string Workflow
    {
        get
        {
            var dir = AppContext.BaseDirectory;
            while (dir is not null && !File.Exists(Path.Combine(dir, "WallLift.csproj")))
                dir = Path.GetDirectoryName(dir);
            return Path.Combine(dir!, ".github", "workflows", "ci.yml");
        }
    }

    [Fact]
    public void NoLineStartsWithCppCommentSyntax()
    {
        // BLD-19: a `//` at line start is not a YAML comment - GitHub shows
        // "Invalid workflow file" and runs no job at all.
        var lines = File.ReadAllLines(Workflow);
        var offenders = lines
            .Select((line, index) => (line, index))
            .Where(x => x.line.TrimStart().StartsWith("//", StringComparison.Ordinal))
            .Select(x => $"line {x.index + 1}: {x.line.Trim()}")
            .ToList();

        Assert.True(offenders.Count == 0,
            "invalid YAML comment(s), GitHub would reject the workflow:\n" +
            string.Join("\n", offenders));
    }

    [Fact]
    public void PublishNeverUsesNoRestore()
    {
        // BLD-20: the Test step's implicit restore rewrites
        // obj/project.assets.json without the publish RID, so publishing
        // without restoring fails NETSDK1047.
        var lines = File.ReadAllLines(Workflow);
        var publish = lines.Where(l => l.Contains("dotnet publish WallLift.csproj")).ToList();

        Assert.NotEmpty(publish);
        Assert.All(publish, line =>
            Assert.DoesNotContain("--no-restore", line));
    }

    [Fact]
    public void RestoreKeepsThePublishProfile()
    {
        // BLD-13: without the RID the assets file has no win-x64 target.
        var text = File.ReadAllText(Workflow);

        Assert.Contains("dotnet restore WallLift.csproj -p:PublishProfile=win-x64", text);
    }

    [Fact]
    public void PushTriggerMatchesTheActualBranch()
    {
        // BLD-14: the repository's branch is `main` while the local working
        // branch is `master` (pushed to `main`). A trigger naming only one of
        // them silently never runs - exactly what happened after the first
        // push: the workflow registered fine and produced no run at all.
        var text = File.ReadAllText(Workflow);

        Assert.Contains("branches: [ main, master ]", text);
        Assert.Contains("branches: [ main", text);
    }

    [Fact]
    public void WorkflowIsValidatableOffline()
    {
        // Belt and braces: the file must exist and be non-trivial, so a path
        // mistake in the guards above cannot pass silently.
        Assert.True(File.Exists(Workflow), $"missing workflow at {Workflow}");
        Assert.True(File.ReadAllLines(Workflow).Length > 50, "workflow looks truncated");
    }

    // ---- BLD-21: signing hygiene + pinned Inno Setup ----

    [Fact]
    public void SigningCertificateIsRemovedEvenWhenSigningThrows()
    {
        var text = File.ReadAllText(Workflow);

        // Scope to the signing step: the file has other `finally` blocks
        // (e.g. Pop-Location in "Build installer") that would mask it.
        var start = text.IndexOf("id: sign", StringComparison.Ordinal);
        Assert.True(start >= 0, "the signing step is missing");
        var end = text.IndexOf("- name: Verify signature", start, StringComparison.Ordinal);
        Assert.True(end > start, "the step after signing was not found");
        var signing = text[start..end];

        Assert.Contains("try {", signing);

        var finallyIndex = signing.IndexOf("finally {", StringComparison.Ordinal);
        Assert.True(finallyIndex > 0,
            "BLD-21: the signing step has no finally — a throw would leave the PFX behind");

        var remove = signing.IndexOf("Remove-Item $certPath", finallyIndex, StringComparison.Ordinal);
        Assert.True(remove > finallyIndex,
            "BLD-21: Remove-Item $certPath must sit inside the finally block");

        // Exactly one cleanup, and it is the one in finally.
        Assert.Equal(1, signing.Split("Remove-Item $certPath").Length - 1);
    }

    [Fact]
    public void SigningNeverMarksTheKeyExportable()
    {
        // Set-AuthenticodeSignature uses the key in place; an exportable
        // private key is a bigger blast radius for no benefit. (The comment
        // mentions the flag, so match the actual usage.)
        Assert.DoesNotContain("X509KeyStorageFlags]::Exportable", File.ReadAllText(Workflow));
    }

    [Fact]
    public void InstallerIsInstalledFromAHashPinnedPackageNotFromChoco()
    {
        var text = File.ReadAllText(Workflow);

        Assert.DoesNotContain("choco install innosetup", text);
        // nupkg and the vendor installer inside it - the installer hash was
        // cross-checked against the checksum published by files.jrsoftware.org.
        Assert.Contains("A0DAD33DB33099D9CD2B89AC2D08B5D70C589B15118CED3B95F469F044F99950", text);
        Assert.Contains("4D11E8050B6185E0D49BD9E8CC661A7A59F44959A621D31D11033124C4E8A7B0", text);
        Assert.Contains("Get-FileHash", text);
        // Both hashes must actually be compared, not just present as comments.
        Assert.Contains("package hash mismatch", text);
        Assert.Contains("installer hash mismatch", text);
    }
}
