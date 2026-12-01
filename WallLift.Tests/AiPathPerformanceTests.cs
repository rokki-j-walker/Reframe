using System;
using System.IO;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// PERF-07: the AI path must reuse the already-decoded source instead of
/// decoding the input a second time, and must not duplicate the 4x output.
/// </summary>
public class AiPathPerformanceTests
{
    private static string ReadImageProcessor()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "WallLift.csproj")))
            dir = Path.GetDirectoryName(dir);
        var path = Path.Combine(dir ?? "", "Services", "ImageProcessor.cs");
        return File.ReadAllText(path);
    }

    [Fact]
    public void RunAiUpscaleTakesTheDecodedSource()
    {
        var code = ReadImageProcessor();

        Assert.Contains("RunAiUpscaleAsync(string file, string model, SKBitmap source)", code);
        // The method must not decode the input file again.
        var body = code[code.IndexOf("RunAiUpscaleAsync(string file", StringComparison.Ordinal)..];
        var end = body.IndexOf("BuildAiAttempts", StringComparison.Ordinal);
        Assert.True(end > 0, "RunAiUpscaleAsync body not found");
        Assert.DoesNotContain("DecodeOriented(file)", body[..end]);
    }

    [Fact]
    public void AiOutputIsMovedNotCopied()
    {
        var code = ReadImageProcessor();
        // A move avoids duplicating a multi-megabyte 4x PNG on disk.
        Assert.Contains("File.Move(outputFromAi, finalOutput, true)", code);
    }

    [Fact]
    public void SourceIsReleasedBeforeDecodingAiOutput()
    {
        var code = ReadImageProcessor();

        var release = code.IndexOf("inputReleased = true;", StringComparison.Ordinal);
        var decode = code.IndexOf("SKBitmap.Decode(aiPath)", StringComparison.Ordinal);

        Assert.True(release >= 0, "input release not found");
        Assert.True(decode > release,
            "the decoded source must be released before the AI output is allocated");

        // ...and the standard-resize path must be able to re-read it.
        Assert.Contains("if (inputReleased)", code);
    }
}
