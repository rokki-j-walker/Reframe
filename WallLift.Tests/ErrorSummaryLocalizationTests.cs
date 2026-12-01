using System;
using System.IO;
using System.Net.Http;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// LOC-02: the summary shown in RU error/warning lists must be localized —
/// the raw (often English) exception text is reserved for tooltips and logs.
/// </summary>
[Collection(LocalizationCollection.Name)]
public class ErrorSummaryLocalizationTests : IDisposable
{
    public ErrorSummaryLocalizationTests()
    {
        LocalizationService.Load("ru");
    }

    // Other suites assume English; restore it after each test.
    public void Dispose() => LocalizationService.Load("en");

    private static bool ContainsAsciiWord(string text)
        => System.Text.RegularExpressions.Regex.IsMatch(text, @"\b[A-Za-z]{4,}\b");

    [Fact]
    public void RussianSummaryForMissingFileIsLocalized()
    {
        var summary = ErrorLocalizer.Summary(
            new FileNotFoundException("Could not find file 'C:\\x\\y.png'", "C:\\x\\y.png"));

        Assert.StartsWith("Файл или папка не найдены", summary);
        Assert.Contains("y.png", summary);
        Assert.DoesNotContain("Could not find file", summary);
    }

    [Fact]
    public void RussianSummaryForAccessDeniedIsLocalized()
    {
        var summary = ErrorLocalizer.Summary(new UnauthorizedAccessException("Access to the path is denied."));
        Assert.Equal(LocalizationService.T("common.error_access_denied"), summary);
        Assert.DoesNotContain("Access", summary);
    }

    [Fact]
    public void RussianSummaryForOutOfMemoryIsLocalized()
    {
        var summary = ErrorLocalizer.Summary(new OutOfMemoryException("Out of memory."));
        Assert.Equal(LocalizationService.T("common.error_out_of_memory"), summary);
    }

    [Fact]
    public void RussianSummaryForNetworkErrorIsLocalized()
    {
        var summary = ErrorLocalizer.Summary(new HttpRequestException("No such host is known."));
        Assert.Equal(LocalizationService.T("common.network_error", ("status", "?")), summary);
        Assert.DoesNotContain("host", summary);
    }

    [Fact]
    public void UserMessageExceptionKeepsItsLocalizedMessage()
    {
        var ex = new UserMessageException("assets.error.download_empty");
        Assert.Equal(LocalizationService.T("assets.error.download_empty"), ErrorLocalizer.Summary(ex));
    }

    [Fact]
    public void TechnicalDetailKeepsTheRawText()
    {
        // The summary is localized, but the raw detail must stay available
        // for the tooltip/log (LOC-02).
        var ex = new FileNotFoundException("Could not find file 'C:\\x\\y.png'", "C:\\x\\y.png");
        Assert.Equal("Could not find file 'C:\\x\\y.png'", ErrorLocalizer.TechnicalDetails(ex));

        var user = new UserMessageException("assets.error.download_empty",
            new IOException("raw inner"));
        Assert.Equal("raw inner", ErrorLocalizer.TechnicalDetails(user));
    }

    [Fact]
    public void WallLiftInvalidOperationExceptionKeepsItsMessage()
    {
        // WallLift throws InvalidOperationException with an already localized
        // text, so Summary must not replace it with a generic fallback.
        LocalizationService.Load("ru");
        var localized = LocalizationService.T("processor.error.decode");
        var summary = ErrorLocalizer.Summary(new InvalidOperationException(localized));
        Assert.Equal(localized, summary);
        LocalizationService.Load("en");
    }

    [Fact]
    public void RawFrameworkInvalidOperationExceptionIsNotUsedAsSummary()
    {
        // LOC-04: a WPF/Skia message is English — it must not become the RU
        // summary even though the exception type matches WallLift's own.
        LocalizationService.Load("ru");
        var summary = ErrorLocalizer.Summary(
            new InvalidOperationException("Index was outside the bounds of the array."));

        Assert.NotEqual("Index was outside the bounds of the array.", summary);
        Assert.Equal(LocalizationService.T("common.error_unexpected"), summary);
        LocalizationService.Load("en");
    }

    [Fact]
    public void MarkedExceptionIsAlwaysUsedAsSummary()
    {
        // LOC-04: the marker guarantees the text came from WallLift — even
        // one that is not (yet) part of the language pack must be shown.
        LocalizationService.Load("ru");
        var marker = new LocalizedMessageException("Нестандартное сообщение WallLift");

        Assert.Equal("Нестандартное сообщение WallLift", ErrorLocalizer.Summary(marker));
        // The marker is still an InvalidOperationException for existing catches.
        Assert.IsAssignableFrom<InvalidOperationException>(marker);
        LocalizationService.Load("en");
    }

    [Fact]
    public void MarkedExceptionPassesThroughUserMessageBranch()
    {
        LocalizationService.Load("en");
        var marker = new LocalizedMessageException("WallLift text");
        Assert.Equal("WallLift text", ErrorLocalizer.Summary(marker));
    }

    [Fact]
    public void CrashDialogUsesLocalizedSummaryAndKeepsRawDetails()
    {
        // LOC-03: App.xaml.cs must route through ErrorLocalizer, not ex.Message.
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "WallLift.csproj")))
            dir = Path.GetDirectoryName(dir);
        var code = File.ReadAllText(Path.Combine(dir!, "App.xaml.cs"));

        Assert.Contains("ErrorLocalizer.Summary(e.Exception)", code);
        Assert.Contains("ErrorLocalizer.TechnicalDetails(e.Exception)", code);
        Assert.DoesNotContain("(\"error\", e.Exception.Message)", code);
    }

    [Fact]
    public void UnknownExceptionGetsGenericLocalizedSummary()
    {
        var summary = ErrorLocalizer.Summary(new Exception("boom happened"));
        Assert.Equal(LocalizationService.T("common.error_unexpected"), summary);
        Assert.DoesNotContain("boom", summary);
    }

    [Fact]
    public void AllSummaryKeysExistInBothLanguages()
    {
        LocalizationService.Load("en");
        var en = LocalizationService.T("common.error_file_not_found", ("path", "p"));
        LocalizationService.Load("ru");
        var ru = LocalizationService.T("common.error_file_not_found", ("path", "p"));

        Assert.NotEqual(en, ru);           // actually translated
        Assert.NotEqual("common.error_file_not_found", ru);
        Assert.Contains("p", ru);
    }
}
