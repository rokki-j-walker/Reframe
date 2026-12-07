using System;
using System.Diagnostics;
using System.IO;

namespace WallLift.Tests;

/// <summary>
/// Builds a tiny helper executable for tests that need a *real* external
/// process (IMG-01/02/07). Same approach as AiFallbackAfterReleaseTests, but
/// parameterised so several suites can compile their own program into their
/// own folder (marker files next to the exe stay private to one test class).
/// </summary>
internal static class StubExeBuilder
{
    /// <summary>
    /// Writes <paramref name="program"/> into <paramref name="workDir"/>,
    /// runs <c>dotnet build -c Release</c> there and returns the exe path.
    /// </summary>
    public static string Build(string workDir, string assemblyName, string program)
    {
        Directory.CreateDirectory(workDir);

        File.WriteAllText(Path.Combine(workDir, "stub.csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net8.0</TargetFramework>
                <AssemblyName>{assemblyName}</AssemblyName>
                <Nullable>disable</Nullable>
                <ImplicitUsings>disable</ImplicitUsings>
                <InvariantGlobalization>true</InvariantGlobalization>
              </PropertyGroup>
            </Project>
            """);

        File.WriteAllText(Path.Combine(workDir, "Program.cs"), program);

        var psi = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = workDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("build");
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("Release");
        psi.ArgumentList.Add("--nologo");
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("q");

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("cannot start dotnet build for the stub");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(180_000))
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException("dotnet build for the stub timed out");
        }

        var exe = Path.Combine(workDir, "bin", "Release", "net8.0", assemblyName + ".exe");
        if (process.ExitCode != 0 || !File.Exists(exe))
            throw new InvalidOperationException(
                $"stub build failed ({process.ExitCode}): {stdout.Result}\n{stderr.Result}");
        return exe;
    }
}
