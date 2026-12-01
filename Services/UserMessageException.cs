using System;
using System.IO;
using System.Net.Http;

namespace WallLift.Services;

/// <summary>
/// Exception whose message is a localization key. The UI shows
/// <see cref="LocalizedMessage"/>; the key stays in the log as a technical
/// marker, and <see cref="Exception.InnerException"/> keeps the raw detail.
/// </summary>
public sealed class UserMessageException : Exception
{
    public string Key { get; }
    public (string Key, object? Value)[] Args { get; }

    public UserMessageException(string key, params (string Key, object? Value)[] args)
        : base(key)
    {
        Key = key;
        Args = args;
    }

    public UserMessageException(string key, Exception innerException, params (string Key, object? Value)[] args)
        : base(key, innerException)
    {
        Key = key;
        Args = args;
    }

    public string LocalizedMessage => LocalizationService.T(Key, Args);
}

/// <summary>
/// Converts exceptions into localized user-facing text. Raw exception
/// messages stay in the log or in the dialog "details" area.
/// </summary>
public static class ErrorLocalizer
{
    public static string Describe(Exception ex, string fallbackKey = "common.error_unexpected")
    {
        if (ex is UserMessageException user) return user.LocalizedMessage;
        if (ex is HttpRequestException http)
        {
            var status = http.StatusCode is { } code ? ((int)code).ToString() : "?";
            return LocalizationService.T("common.network_error", ("status", status));
        }

        return LocalizationService.T(fallbackKey);
    }

    /// <summary>Technical detail for the log or the dialog details pane.</summary>
    public static string? TechnicalDetails(Exception ex)
        => ex is UserMessageException user ? user.InnerException?.Message : ex.Message;

    /// <summary>
    /// Like <see cref="Describe"/> but keeps the original message as a
    /// fallback, for logs where detail matters.
    /// </summary>
    public static string MessageOrKey(Exception ex)
        => ex is UserMessageException user ? user.LocalizedMessage : ex.Message;

    /// <summary>
    /// Localized one-line summary for UI lists (LOC-02). The raw English
    /// text never becomes the summary — it goes to the tooltip/log instead.
    /// </summary>
    public static string Summary(Exception ex, string fallbackKey = "common.error_unexpected")
    {
        switch (ex)
        {
            case UserMessageException user:
                return user.LocalizedMessage;
            case HttpRequestException http:
            {
                var status = http.StatusCode is { } code ? ((int)code).ToString() : "?";
                return LocalizationService.T("common.network_error", ("status", status));
            }
            case FileNotFoundException fnf:
                return LocalizationService.T("common.error_file_not_found",
                    ("path", string.IsNullOrWhiteSpace(fnf.FileName) ? fnf.Message : fnf.FileName));
            case DirectoryNotFoundException dnfe:
                return LocalizationService.T("common.error_file_not_found",
                    ("path", dnfe.Message));
            case UnauthorizedAccessException:
                return LocalizationService.T("common.error_access_denied");
            case OutOfMemoryException:
                return LocalizationService.T("common.error_out_of_memory");
            case OperationCanceledException:
                return LocalizationService.T("common.error_cancelled_or_timeout");
            case InvalidOperationException:
                // LOC-03: WallLift throws InvalidOperationException with an
                // already-localized message (LocalizationService.T); a raw
                // framework/Skia message is English, so fall back instead of
                // showing it as the summary.
                return LocalizationService.IsKnownMessage(ex.Message)
                    ? ex.Message
                    : LocalizationService.T(fallbackKey);
            case IOException:
                return LocalizationService.T("common.error_io");
            default:
                return LocalizationService.T(fallbackKey);
        }
    }
}
