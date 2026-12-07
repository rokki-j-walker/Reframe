using System;
using System.IO;
using WallLift;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// FUN-29: command-line arguments used to be forwarded only to an already
/// running instance (the pipe path). The cold-started instance ignored
/// <c>e.Args</c> entirely, so <c>WallLift.exe "D:\Photos"</c> did nothing.
/// The wiring itself lives in App.OnStartup and cannot be exercised without
/// booting WPF, hence the source-level assertions at the bottom — the same
/// approach as <see cref="CloseSaveRegressionTests"/>.
/// </summary>
public class ExternalArgumentTests
{
    private static string ProjectRoot
    {
        get
        {
            var dir = AppContext.BaseDirectory;
            while (dir is not null && !File.Exists(Path.Combine(dir, "WallLift.csproj")))
                dir = Path.GetDirectoryName(dir);
            return dir ?? throw new InvalidOperationException("Project root not found.");
        }
    }

    // ---- pure parsing (no window required) ----

    [Fact]
    public void ExistingFolderIsResolvedWithoutQuotes()
    {
        var dir = CreateTempDirectory();
        try
        {
            var resolved = MainWindow.ResolveExternalArguments(new[] { $"\"{dir}\"" });

            var only = Assert.Single(resolved);
            Assert.False(only.IsFile);
            Assert.Equal(dir, only.Path);
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [Fact]
    public void ExistingFileIsResolvedAsFile()
    {
        var dir = CreateTempDirectory();
        try
        {
            var file = Path.Combine(dir, "photo.jpg");
            File.WriteAllText(file, "x");

            var resolved = MainWindow.ResolveExternalArguments(new[] { file });

            var only = Assert.Single(resolved);
            Assert.True(only.IsFile);
            Assert.Equal(file, only.Path);
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [Fact]
    public void MissingAndBlankArgumentsAreIgnored()
    {
        var missing = Path.Combine(Path.GetTempPath(), "walllift_missing_" + Guid.NewGuid().ToString("N"));

        var resolved = MainWindow.ResolveExternalArguments(
            new[] { "", "   ", missing, ".jpg", "--flag" });

        Assert.Empty(resolved);
    }

    [Fact]
    public void ArgumentOrderIsPreserved()
    {
        // The last recognised argument decides the source mode, so the order
        // must survive resolution exactly as given on the command line.
        var dir = CreateTempDirectory();
        try
        {
            var file = Path.Combine(dir, "a.png");
            File.WriteAllText(file, "x");

            var resolved = MainWindow.ResolveExternalArguments(new[] { file, dir });

            Assert.Equal(2, resolved.Count);
            Assert.True(resolved[0].IsFile);
            Assert.False(resolved[1].IsFile);
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [Fact]
    public void NothingIsResolvedWithoutArguments()
    {
        Assert.Empty(MainWindow.ResolveExternalArguments(Array.Empty<string>()));
    }

    // ---- wiring: App.OnStartup must apply its own command line (FUN-29) ----

    [Fact]
    public void ColdStartAppliesItsOwnCommandLine()
    {
        var code = File.ReadAllText(Path.Combine(ProjectRoot, "App.xaml.cs"));

        var showIndex = code.IndexOf("window.Show();", StringComparison.Ordinal);
        var applyIndex = code.IndexOf("window.ApplyExternalArguments(e.Args)", StringComparison.Ordinal);

        Assert.True(showIndex >= 0, "window.Show() not found");
        Assert.True(applyIndex >= 0,
            "cold-start arguments are not applied — WallLift.exe <path> would be silently ignored (FUN-29)");
        Assert.True(applyIndex > showIndex,
            "arguments must be applied to the already created main window");
    }

    [Fact]
    public void ColdStartAndPipeActivationShareOneCodePath()
    {
        // AC: a repeat launch must behave exactly like the pipe route.
        var code = File.ReadAllText(Path.Combine(ProjectRoot, "App.xaml.cs"));

        Assert.Contains("window.ApplyExternalArguments(e.Args)", code);
        Assert.Contains("main.ApplyExternalArguments(args)", code);
    }

    [Fact]
    public void BufferedArgumentsAreAppendedNotOverwritten()
    {
        // A cold-start command line buffered before Loaded must not be lost
        // when a pipe activation lands while the window is still loading.
        var code = File.ReadAllText(Path.Combine(ProjectRoot, "MainWindow.xaml.cs"));

        Assert.Contains("buffered.Concat(args).ToArray()", code);
    }

    [Fact]
    public void StartupGuardSkipsEmptyArgumentLists()
    {
        var code = File.ReadAllText(Path.Combine(ProjectRoot, "App.xaml.cs"));
        var guard = code.IndexOf("if (e.Args.Length > 0)", StringComparison.Ordinal);
        var apply = code.IndexOf("window.ApplyExternalArguments(e.Args)", StringComparison.Ordinal);

        Assert.True(guard >= 0, "missing e.Args.Length guard");
        Assert.True(apply > guard, "the guard must precede the call it protects");
    }

    private static string CreateTempDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "walllift_args_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
