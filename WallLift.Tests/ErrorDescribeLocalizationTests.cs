using System;
using System.IO;
using System.Net.Http;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// LOC-15: <c>ErrorLocalizer.Describe</c> handled only
/// UserMessage/Localized/HttpRequest and showed the generic
/// common.error_unexpected for everything else — a full disk or a locked
/// file during an update became «Непредвиденная ошибка». It must reuse
/// <c>Summary</c>'s exception table so dialogs and lists localize the same
/// exceptions identically.
/// </summary>
[Collection(LocalizationCollection.Name)]
public class ErrorDescribeLocalizationTests : IDisposable
{
    public ErrorDescribeLocalizationTests() => LocalizationService.Load("en");

    // Other suites assume English; restore it after each test.
    public void Dispose() => LocalizationService.Load("en");

    [Fact]
    public void Describe_IoException_IsNotTheGenericFallback()
    {
        // AC of LOC-15, verbatim: Describe(new IOException(...)) must not
        // degrade to common.error_unexpected.
        var described = ErrorLocalizer.Describe(new IOException("The disk is full."));

        Assert.Equal(LocalizationService.T("common.error_io"), described);
        Assert.NotEqual(LocalizationService.T("common.error_unexpected"), described);
        Assert.DoesNotContain("The disk is full", described, StringComparison.Ordinal);
    }

    [Fact]
    public void Describe_RussianIoErrorIsLocalized()
    {
        LocalizationService.Load("ru");
        var described = ErrorLocalizer.Describe(new IOException("x"));

        Assert.Equal(LocalizationService.T("common.error_io"), described);
        Assert.NotEqual(LocalizationService.T("common.error_unexpected"), described);
    }

    [Fact]
    public void Describe_ShowsThePathForAMissingFile()
    {
        var described = ErrorLocalizer.Describe(
            new FileNotFoundException("Could not find file 'C:\\x\\y.png'", "C:\\x\\y.png"));

        Assert.Equal(LocalizationService.T("common.error_file_not_found", ("path", "C:\\x\\y.png")),
            described);
        Assert.DoesNotContain("Could not find file", described, StringComparison.Ordinal);
    }

    [Fact]
    public void Describe_MatchesSummaryForFileAndIoFailures()
    {
        // The unified table: whatever Summary localizes, Describe must show.
        Exception[] cases =
        {
            new DirectoryNotFoundException("The directory does not exist."),
            new UnauthorizedAccessException("Access to the path is denied."),
            new OutOfMemoryException("Out of memory."),
            new OperationCanceledException(),
            new FileNotFoundException("gone", "C:\\data\\file.png"),
            new IOException("The process cannot access the file."),
            new HttpRequestException("No such host is known."),
        };

        foreach (var ex in cases)
        {
            Assert.Equal(ErrorLocalizer.Summary(ex), ErrorLocalizer.Describe(ex));
            Assert.NotEqual(LocalizationService.T("common.error_unexpected"),
                ErrorLocalizer.Describe(ex));
        }
    }

    [Fact]
    public void Describe_KeepsTheMarkedReasonAndTheGenericFallback()
    {
        // LOC-05/LOC-04 must survive the LOC-15 unification: a marker still
        // shows its concrete reason, an unmarked framework exception still
        // gets the fallback (see ErrorSummaryLocalizationTests).
        var marker = new LocalizedMessageException("Output folder equals the source folder.");
        Assert.Equal("Output folder equals the source folder.", ErrorLocalizer.Describe(marker));

        Assert.Equal(LocalizationService.T("common.error_unexpected"),
            ErrorLocalizer.Describe(new InvalidOperationException("boom")));

        var user = new UserMessageException("assets.error.download_empty");
        Assert.Equal(LocalizationService.T("assets.error.download_empty"),
            ErrorLocalizer.Describe(user));
    }
}
