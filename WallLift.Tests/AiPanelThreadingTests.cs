using System;
using System.IO;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// UI-affinity regression for the AI panel: reading a WPF DependencyObject
/// (ComboBox.SelectedItem) inside a Task.Run lambda throws
/// InvalidOperationException ("the calling thread cannot access this object
/// because a different thread owns it") on the worker before any work runs.
/// Live repro 2026-12-08: clicking "Verify AI files" failed with exactly that
/// stack (AiSettingsPanel.Verify_Click -> GetValue -> VerifyAccess) while the
/// asset checks themselves were fine. The reads must be hoisted to the UI
/// thread BEFORE the background call.
/// </summary>
public class AiPanelThreadingTests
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

    private static string PanelCode =>
        File.ReadAllText(Path.Combine(Root, "Views", "AiSettingsPanel.xaml.cs")).Replace("\r\n", "\n");

    /// <summary>Slice a handler body between two member markers.</summary>
    private static string BodyBetween(string startMarker, string endMarker)
    {
        var code = PanelCode;
        var start = code.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.True(start >= 0, $"{startMarker} not found");
        var end = code.IndexOf(endMarker, start, StringComparison.Ordinal);
        Assert.True(end > start, $"the end marker {endMarker} was not found");
        return code[start..end];
    }

    /// <summary>
    /// After the first `await Task.Run` in a handler no control may be read:
    /// everything past that point belongs to background lambdas or to
    /// continuations, and a control read inside a lambda runs on a worker.
    /// </summary>
    private static void NoControlReadsInsideBackgroundWork(string body, string handler)
    {
        var work = body.IndexOf("await Task.Run", StringComparison.Ordinal);
        Assert.True(work >= 0, $"{handler}: no background work found");

        var tail = body[work..];
        Assert.DoesNotContain(".SelectedItem", tail);
    }

    [Fact]
    public void VerifyClickReadsTheCombosOnTheUiThread()
    {
        var body = BodyBetween(
            "private async void Verify_Click",
            "private void CancelVerify_Click");

        var work = body.IndexOf("await Task.Run", StringComparison.Ordinal);
        Assert.True(work >= 0, "Verify_Click: no background work found");

        // Both combo reads must be hoisted in front of Task.Run...
        foreach (var marker in new[] { "ModelCombo.SelectedItem", "ScaleCombo.SelectedItem" })
        {
            var at = body.IndexOf(marker, StringComparison.Ordinal);
            Assert.True(at >= 0, $"expected {marker} to be read by the handler");
            Assert.True(at < work,
                $"{marker} is read after `await Task.Run` - hoist it to the UI thread " +
                "(cross-thread InvalidOperationException on the worker)");
        }

        // ...and nothing control-related may appear inside the lambda region.
        NoControlReadsInsideBackgroundWork(body, "Verify_Click");
    }

    [Fact]
    public void DownloadClickHasNoControlReadsInsideBackgroundWork()
    {
        var body = BodyBetween(
            "private async void Download_Click",
            "private void ShowInfo(");

        NoControlReadsInsideBackgroundWork(body, "Download_Click");
    }
}
