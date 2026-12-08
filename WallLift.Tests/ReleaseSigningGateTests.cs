using System;
using System.IO;
using System.Linq;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// SEC-17: the thumbprint pin (<c>UpdateChecker.ExpectedPublisherThumbprint</c>)
/// was a declaration nobody assigned, CI verified only <c>$sig.Status</c> and
/// the release checklist mentioned neither the required subject nor the step of
/// writing the thumbprint in. The only working pin was therefore the subject —
/// which any CA can issue — so a release signed with a foreign certificate
/// would have been published and *every* client would have started rejecting
/// updates from then on.
/// </summary>
public class ReleaseSigningGateTests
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

    private static string VerifyStep
    {
        get
        {
            var text = Read(".github", "workflows", "ci.yml");
            var start = text.IndexOf("- name: Verify signature", StringComparison.Ordinal);
            Assert.True(start >= 0, "the Verify signature step is missing");
            var end = text.IndexOf("- name: SHA256 checksum", start, StringComparison.Ordinal);
            Assert.True(end > start, "the step after Verify signature was not found");
            return text[start..end];
        }
    }

    // ----------------------------------------------------------------- CI

    [Fact]
    public void CiFailsWhenTheSignerSubjectIsNotWallLift()
    {
        // AC of SEC-17: CI must fall if the installer's subject is not
        // WallLift. The script parses CN/O the same way the client does and
        // throws when neither matches exactly.
        var step = VerifyStep;

        Assert.Contains("SignerCertificate.Subject", step);
        Assert.Contains("$subjectOk", step);
        Assert.Contains("-ieq \"WallLift\"", step);
        Assert.Contains("throw \"SEC-17:", step);
        Assert.Contains("CN=WallLift or O=WallLift", step);
    }

    [Fact]
    public void TheSubjectCheckRunsOnlyForASignedInstaller()
    {
        // An unsigned build (no certificate secrets) keeps its existing
        // warning-and-skip behaviour; a signed one must be validated hard.
        var step = VerifyStep;

        Assert.Contains("steps.sign.outputs.signed", step);
        var guard = step.IndexOf("if (-not $subjectOk)", StringComparison.Ordinal);
        var signatureGuard = step.IndexOf("if ($sig.Status -ne \"Valid\")", StringComparison.Ordinal);
        Assert.True(signatureGuard >= 0, "the Valid check must stay");
        Assert.True(guard > signatureGuard, "the subject check must sit inside the signed branch");
    }

    [Fact]
    public void TheSubjectCheckIsInsideTheSignedBranch()
    {
        var step = VerifyStep;
        var branch = step.IndexOf("if (\"${{ steps.sign.outputs.signed }}\" -eq \"true\") {",
            StringComparison.Ordinal);
        Assert.True(branch >= 0, "the signed-only branch is missing");
        Assert.True(step.IndexOf("if (-not $subjectOk)", StringComparison.Ordinal) > branch,
            "SEC-17: the subject check must be unreachable for an unsigned installer");
    }

    // ------------------------------------------------------------ checklist

    [Fact]
    public void ChecklistRequiresTheWallLiftSubject()
    {
        var checklist = Read("docs", "release-checklist.md");

        Assert.Contains("CN=WallLift", checklist);
        Assert.Contains("O=WallLift", checklist);
        Assert.Contains("SignerCertificate.Subject", checklist);
        // The consequence has to be spelled out, not implied.
        Assert.Contains("все клиенты", checklist);
    }

    [Fact]
    public void ChecklistHasTheThumbprintStep()
    {
        var checklist = Read("docs", "release-checklist.md");

        Assert.Contains("ExpectedPublisherThumbprint", checklist);
        Assert.Contains("SignerCertificate.Thumbprint", checklist);
        Assert.Contains("Services/UpdateChecker.cs", checklist);
    }

    [Fact]
    public void BothStepsArePresentTogether()
    {
        // SEC-17 needs *both*: subject requirement and pin activation.
        var checklist = Read("docs", "release-checklist.md");
        var subject = checklist.IndexOf("CN=WallLift", StringComparison.Ordinal);
        var thumbprint = checklist.IndexOf("ExpectedPublisherThumbprint", StringComparison.Ordinal);

        Assert.True(subject >= 0, "the subject step is missing");
        Assert.True(thumbprint > subject,
            "the thumbprint step must follow the subject requirement");
    }

    [Fact]
    public void TheThumbprintPinStillExistsInCode()
    {
        var code = Read("Services", "UpdateChecker.cs");

        Assert.Contains("internal static string? ExpectedPublisherThumbprint;", code);
        Assert.Contains("SEC-17", code);
        // The pin must stay enforced during validation.
        Assert.Contains("update.reject.thumbprint", code);
    }
}
