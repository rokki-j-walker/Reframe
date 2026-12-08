using System;
using System.IO;
using System.Linq;
using Xunit;
using Xunit.Abstractions;

namespace WallLift.Tests;

public class ClipStyleAnalyzerTests(ITestOutputHelper output)
{
    private static string? Env(string n) =>
        Environment.GetEnvironmentVariable(n);

    [Fact]
    public void BakedTokenTableIsSevenRowsOfEight()
    {
        var t = typeof(WallLift.Services.ClipStyleAnalyzer);
        var f = System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Static;
        var ids = (long[])t.GetField("TokenIds", f)!.GetValue(null)!;
        var mask = (long[])t.GetField("AttentionMask", f)!.GetValue(null)!;
        Assert.Equal(56, ids.Length);
        Assert.Equal(56, mask.Length);
        for (var r = 0; r < 7; r++)
        {
            Assert.Equal(49406, ids[r * 8]);
            var ones = 0;
            while (ones < 8 && mask[r * 8 + ones] == 1) ones++;
            Assert.True(ones >= 3, "row too short");
            Assert.Equal(49407, ids[r * 8 + ones - 1]);
            var zeros = ones;
            while (zeros < 8 && mask[r * 8 + zeros] == 0) zeros++;
            Assert.Equal(8, zeros);
        }
    }

    [Fact]
    public void GoldenClassificationReproducesPythonRun()
    {
        var image = Env("WALLLIFT_CLIP_GOLDEN_IMAGE");
        var expected = Env("WALLLIFT_CLIP_GOLDEN_STYLE");
        if (image is null || expected is null) return; // opt-in, CI has no model
        var model = WallLift.Services.ClipStyleAnalyzer.ModelPath;
        if (!File.Exists(model))
        {
            // tests run with a sandboxed APPDATA: copy the model from the
            // real profile (downloaded by the app) into the sandbox path.
            var source = Path.Combine(TestProfileSandbox.RealAppData, "Reframe",
                "ai", "models", "clip-vit-base-patch32", "model_quantized.onnx");
            Assert.True(File.Exists(source), "model not found: " + source);
            Directory.CreateDirectory(Path.GetDirectoryName(model)!);
            File.Copy(source, model);
        }
        var res = WallLift.Services.ClipStyleAnalyzer.Classify(image);
        output.WriteLine(res.Style + " p=" + res.BestProbability.ToString("F4"));
        Assert.Equal(7, res.Probabilities.Length);
        Assert.Equal(1.0, res.Probabilities.Sum(), 3);
        Assert.Equal(expected, res.Style);
    }
}
