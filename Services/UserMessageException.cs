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
/// Marker for exceptions whose <see cref="Exception.Message"/> is already
/// localized by WallLift (LOC-04). Framework/Skia code throws plain
/// <see cref="InvalidOperationException"/> with English text; only this type
/// is trusted as a localized summary.
/// </summary>
public sealed class LocalizedMessageException : InvalidOperationException
{
    public LocalizedMessageException(string localizedMessage)
        : base(localizedMessage)
    {
    }

    public LocalizedMessageException(string localizedMessage, Exception innerException)
        : base(localizedMessage, innerException)
    {
    }
}

/// <summary>
/// Converts exceptions into localized user-facing text. Raw exception
/// messages stay in the log or in the dialog "details" area.
/// </summary>
public static class ErrorLocalizer
{
    /// <summary>
    /// Localized text for a dialog body / error text. LOC-15: this used to
    /// know only UserMessage/Localized/HttpRequest and showed "unexpected
    /// error" for a full disk or a locked file — it now shares
    /// <see cref="Summary"/>'s exception table, so dialogs and lists always
    /// say the same thing for the same exception.
    /// </summary>
    public static string Describe(Exception ex, string fallbackKey = "common.error_unexpected")
        => Summary(ex, fallbackKey);

    /// <summary>Technical detail for the log or the dialog details pane.</summary>
    public static string? TechnicalDetails(Exception ex)
        => ex switch
        {
            UserMessageException user => user.InnerException?.Message,
            // The marker's own text is already localized; prefer its raw
            // detail payload (LOC-06), then its inner exception.
            LocalizedMessageException { InnerException: { } inner } => inner.Message,
            _ => ex.Message,
        };

    /// <summary>
    /// Localized one-line summary for UI lists (LOC-02). The raw English
    /// text never becomes the summary — it goes to the tooltip/log instead.
    /// (LOC-10: the former MessageOrKey helper was dead code and is gone.)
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
                // LOC-06/LOC-08: an already-localized message must never be
                // injected into {path} of another key, and a raw framework
                // message must never become the summary.
                return !string.IsNullOrWhiteSpace(fnf.FileName)
                    ? LocalizationService.T("common.error_file_not_found", ("path", fnf.FileName))
                    : LocalizationService.T("common.error_path_not_found");
            case DirectoryNotFoundException:
                // LOC-08: dnfe.Message is raw framework English.
                return LocalizationService.T("common.error_path_not_found");
            case UnauthorizedAccessException:
                return LocalizationService.T("common.error_access_denied");
            case OutOfMemoryException:
                return LocalizationService.T("common.error_out_of_memory");
            case OperationCanceledException:
                return LocalizationService.T("common.error_cancelled_or_timeout");
            case LocalizedMessageException localized:
                // LOC-04: an explicit marker — WallLift produced this text.
                // LOC-05: Describe() routes here too, so a failed start
                // shows the marker's concrete reason, not a generic error.
                return localized.Message;
            case InvalidOperationException:
                // LOC-04: an unmarked InvalidOperationException may come from
                // WPF/Skia in English. Only accept it when its text is in the
                // current language pack; otherwise show a generic summary.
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
