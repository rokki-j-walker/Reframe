using System;
using System.IO;
using System.Threading.Tasks;
using SkiaSharp;
using WallLift.Models;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// IMG-06: ReserveOutputPath only checks the destination at reservation time;
/// between that and the final rename an external actor may create the file.
/// All four writers must then honour OverwriteFiles instead of silently
/// replacing the foreign file (TOCTOU around File.Move(temp, path, true)).
/// </summary>
[Collection(LocalizationCollection.Name)]
public class OutputOverwriteTests : IDisposable
{
    public OutputOverwriteTests() => LocalizationService.Load("en");
    public void Dispose() => LocalizationService.Load("en");

    [Fact]
    public async Task ForeignFileCreatedDuringProcessing_IsPreserved_WhenOverwriteIsOff()
    {
        var (root, source, outDir) = CreateWorkspace();
        try
        {
            var settings = CreateSettings(root, overwriteFiles: false);
            var output = Path.Combine(outDir, "image.png");
            var intruded = false;

            var processor = new ImageProcessor(source, settings);
            // The rename happens at "Saving …" (85%): drop a foreign file on
            // the reserved path right between reservation and the move.
            processor.CurrentProgressChanged += (percent, _) =>
            {
                if (percent != 85 || intruded) return;
                intruded = true;
                File.WriteAllText(output, "INTRUDER");
            };

            await processor.RunAsync();

            Assert.True(intruded, "the injection hook never fired — the test setup is broken");
            var diagnostic = $"errors=[{string.Join(" | ", processor.Errors)}]";
            Assert.True(processor.Stats.ErrorCount == 1, diagnostic);
            // AC: the foreign file survives untouched...
            Assert.Equal("INTRUDER", File.ReadAllText(output));
            // ...and the processing is an error with a concrete localized reason.
            var expected = LocalizationService.T("processor.error.output_conflict", ("path", output));
            Assert.Contains(expected, string.Join("\n", processor.Errors), StringComparison.Ordinal);
            // The temp file of the failed move is cleaned up.
            Assert.Empty(Directory.GetFiles(outDir, "*.tmp-*"));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task ForeignFileCreatedDuringProcessing_IsReplaced_WhenOverwriteIsOn()
    {
        var (root, source, outDir) = CreateWorkspace();
        try
        {
            var settings = CreateSettings(root, overwriteFiles: true);
            var output = Path.Combine(outDir, "image.png");
            var intruded = false;

            var processor = new ImageProcessor(source, settings);
            processor.CurrentProgressChanged += (percent, _) =>
            {
                if (percent != 85 || intruded) return;
                intruded = true;
                File.WriteAllText(output, "INTRUDER");
            };

            await processor.RunAsync();

            Assert.True(intruded, "the injection hook never fired — the test setup is broken");
            var diagnostic = $"errors=[{string.Join(" | ", processor.Errors)}]";
            Assert.True(processor.Stats.ErrorCount == 0, diagnostic);
            Assert.True(processor.Stats.ProcessedCount == 1, diagnostic);
            // AC: with OverwriteFiles=true the overwrite behaves as before.
            Assert.NotEqual("INTRUDER", File.ReadAllText(output));
            using var decoded = SKBitmap.Decode(output);
            Assert.NotNull(decoded);
            Assert.Equal(128, decoded!.Width);
            Assert.Empty(Directory.GetFiles(outDir, "*.tmp-*"));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void AllFourWritersGoThroughTheOverwriteAwareMove()
    {
        // Source-level guard: the raw unconditional rename must be gone from
        // the four destination writers (the AI temp move stays unconditional).
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "WallLift.csproj")))
            dir = Path.GetDirectoryName(dir);
        var code = File.ReadAllText(Path.Combine(dir!, "Services", "ImageProcessor.cs"));

        Assert.Equal(3, CountOccurrences(code, "MoveIntoPlace(temp, path);"));
        Assert.Contains("MoveIntoPlace(temp, destination);", code);
        Assert.Contains("File.Move(temp, destination, Settings.OverwriteFiles)", code);
        // Этап 2: the AI result is encoded straight into %TEMP% — it is not
        // a destination write and must never go through MoveIntoPlace.
        Assert.DoesNotContain("MoveIntoPlace(outputFromAi", code);
    }

    private static (string Root, string Source, string OutDir) CreateWorkspace()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "walllift_img06_" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "source");
        Directory.CreateDirectory(source);
        var outDir = Path.Combine(root, "out");
        Directory.CreateDirectory(outDir);

        using var bitmap = new SKBitmap(new SKImageInfo(64, 48));
        using (var canvas = new SKCanvas(bitmap))
            canvas.Clear(SKColors.Plum);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100)!;
        using var stream = File.Create(Path.Combine(source, "image.png"));
        data.SaveTo(stream);
        return (root, source, outDir);
    }

    private static AppSettings CreateSettings(string root, bool overwriteFiles) => new()
    {
        MinWidth = 128,
        MinHeight = 96,
        OutputFormat = "png",
        OutputFolderName = "out",
        OutputBaseDir = root,
        KeepOriginalIfNoResize = false,
        OverwriteFiles = overwriteFiles,
        UseThreads = false,
    };

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = text.IndexOf(value, StringComparison.Ordinal);
        while (index >= 0)
        {
            count++;
            index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal);
        }

        return count;
    }

    private static void TryDelete(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { }
    }
}
