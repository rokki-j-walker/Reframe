using System;
using System.IO;
using System.Runtime.CompilerServices;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// TST-08: the test host must never write into the user's real profile.
///
/// Before this existed, a plain <c>dotnet test</c> wrote test output into the
/// production <c>%APPDATA%\WallLift\logs\*.log</c> (99+ lines next to real
/// ones, plus log retention deleting real logs) and even overwrote the real
/// <c>settings.json</c>: <c>ImageProcessor.PersistAiFallbackSettings</c>
/// (REG-06) saves the in-memory settings during an AI-fallback run, so an
/// unsandboxed test stored a temporary <c>ai_exe_path</c> there and broke
/// auto-detection for the user.
///
/// The redirect happens in a module initializer, which the CLR guarantees to
/// run before the first access to any type of this assembly — therefore it is
/// already in effect when the static fields that capture "the real APPDATA"
/// (ClipRepairTests, PinnedInstallRepairTests, VerifyAsyncAndCustomPathTests,
/// CloseSaveRegressionTests) are initialized, and they restore the sandbox
/// rather than the profile.
/// </summary>
internal static class TestProfileSandbox
{
    /// <summary>Directory prefix that identifies a sandbox owned by this run.</summary>
    public const string Prefix = "walllift-test-appdata-";

    /// <summary>The sandbox this test run redirects <c>APPDATA</c> to.</summary>
    public static string Root { get; private set; } = string.Empty;

    /// <summary>The user's real roaming APPDATA, captured before the redirect.</summary>
    public static string RealAppData { get; private set; } = string.Empty;

    [ModuleInitializer]
    internal static void Initialize()
    {
        RealAppData = Environment.GetEnvironmentVariable("APPDATA") ?? string.Empty;

        Root = Path.Combine(Path.GetTempPath(), Prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        Environment.SetEnvironmentVariable("APPDATA", Root);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                if (!string.IsNullOrEmpty(Root) && Directory.Exists(Root))
                    Directory.Delete(Root, recursive: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        };
    }
}

/// <summary>
/// Guards TST-08: if the redirect ever stops working, these fail instead of
/// silently corrupting the user's settings and logs again.
/// </summary>
public class ProfileIsolationTests
{
    [Fact]
    public void TestRunRedirectsAppDataOutOfTheRealProfile()
    {
        Assert.False(string.IsNullOrEmpty(TestProfileSandbox.Root));
        Assert.NotEqual(TestProfileSandbox.RealAppData, TestProfileSandbox.Root);

        var current = Environment.GetEnvironmentVariable("APPDATA");
        Assert.False(string.IsNullOrEmpty(current), "APPDATA must be set for the test run");
        Assert.False(
            string.Equals(TestProfileSandbox.RealAppData, current, StringComparison.OrdinalIgnoreCase),
            $"APPDATA still points at the real profile: {current}");
    }

    [Fact]
    public void SettingsLiveInTheSandboxNotInTheRealProfile()
    {
        var realSettingsDir = Path.Combine(TestProfileSandbox.RealAppData, "WallLift");
        var realSettingsFile = Path.Combine(realSettingsDir, "settings.json");

        var actual = SettingsStorage.SettingsDir;
        Assert.False(
            string.Equals(realSettingsDir, actual, StringComparison.OrdinalIgnoreCase),
            $"Settings dir escaped the sandbox: {actual}");
        Assert.False(
            string.Equals(realSettingsFile, SettingsStorage.SettingsFile, StringComparison.OrdinalIgnoreCase),
            $"Settings file escaped the sandbox: {SettingsStorage.SettingsFile}");

        // Whatever APPDATA currently is (this sandbox or a per-test sandbox),
        // it must stay outside the real profile root.
        Assert.StartsWith(Path.GetTempPath(), actual, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LogsLiveInTheSandboxNotInTheRealProfile()
    {
        var realLogDir = Path.Combine(TestProfileSandbox.RealAppData, "WallLift", "logs");

        Assert.False(
            string.Equals(realLogDir, LogService.LogDir, StringComparison.OrdinalIgnoreCase),
            $"Log dir escaped the sandbox: {LogService.LogDir}");
        Assert.StartsWith(Path.GetTempPath(), LogService.LogDir, StringComparison.OrdinalIgnoreCase);
    }
}
