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
        // BLD-14: the repository branch is `master`, not `main`.
        var text = File.ReadAllText(Workflow);

        Assert.Contains("branches: [ master ]", text);
        Assert.DoesNotContain("branches: [ main ]", text);
    }

    [Fact]
    public void WorkflowIsValidatableOffline()
    {
        // Belt and braces: the file must exist and be non-trivial, so a path
        // mistake in the guards above cannot pass silently.
        Assert.True(File.Exists(Workflow), $"missing workflow at {Workflow}");
        Assert.True(File.ReadAllLines(Workflow).Length > 50, "workflow looks truncated");
    }
}
