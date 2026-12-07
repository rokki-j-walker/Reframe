using System;
using System.IO;
using System.Text.Json;
using SkiaSharp;
using WallLift;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// IMG-04: a typo'd min_width (25600) passes the settings-load sanity check
/// (min_width×min_height ≤ MaxPixels is validated in isolation) but projects
/// every source file past the 200 MP guard — the start preflight must refuse
/// it with one dialog instead of failing the whole batch file by file.
/// </summary>
public class TargetSizePreflightTests
{
    [Fact]
    public void TypoInMinWidth_IsDetectedBeforeStart()
    {
        var path = CreateSourcePng(1920, 1080);
        try
        {
            // The audit example: 25600×(1080×25600/1920) = 25600×14400 = 368 MP.
            var target = MainWindow.FindOversizedTarget(new[] { path }, 25600, 1);

            Assert.NotNull(target);
            Assert.True((long)target!.Value.Width * target.Value.Height > ImageProcessor.MaxPixels,
                $"projected {target.Value.Width}x{target.Value.Height} must exceed the budget");
            Assert.True(target.Value.Width >= 25600, "the projected width keeps the requested minimum");
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public void ValidTargets_Including8K_AreNotBlocked()
    {
        var path = CreateSourcePng(1920, 1080);
        try
        {
            // AC: 8K and normal targets stay untouched.
            Assert.Null(MainWindow.FindOversizedTarget(new[] { path }, 7680, 4320));
            Assert.Null(MainWindow.FindOversizedTarget(new[] { path }, 1920, 1080));
            Assert.Null(MainWindow.FindOversizedTarget(new[] { path }, 1, 1));
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public void PreflightIsWiredIntoStartAndItsDialogKeyExists()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "WallLift.csproj")))
            dir = Path.GetDirectoryName(dir);
        var root = dir!;
        var code = File.ReadAllText(Path.Combine(root, "MainWindow.xaml.cs"));

        Assert.Contains("FindOversizedTarget(sampleFiles", code);
        Assert.Contains("settings.dialog.target_too_large", code);

        foreach (var language in new[] { "en", "ru" })
        {
            using var document = JsonDocument.Parse(
                File.ReadAllText(Path.Combine(root, "lang", language + ".json")));
            var found = false;
            foreach (var property in document.RootElement.EnumerateObject())
                if (property.Name == "settings.dialog.target_too_large") found = true;
            Assert.True(found, $"settings.dialog.target_too_large missing in lang/{language}.json");
        }
    }

    private static string CreateSourcePng(int width, int height)
    {
        var path = Path.Combine(Path.GetTempPath(),
            "walllift_img04_" + Guid.NewGuid().ToString("N") + ".png");
        using var bitmap = new SKBitmap(new SKImageInfo(width, height));
        using (var canvas = new SKCanvas(bitmap))
            canvas.Clear(SKColors.SteelBlue);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100)!;
        using var stream = File.Create(path);
        data.SaveTo(stream);
        return path;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
