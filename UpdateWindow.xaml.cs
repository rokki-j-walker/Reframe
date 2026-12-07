using System;
using System.IO;
using System.Threading;
using System.Windows;
using WallLift.Services;
using WallLift.Views;

namespace WallLift;

public partial class UpdateWindow : Window
{
    private readonly CancellationTokenSource _cts = new();
    private UpdateInfo? _update;
    private string? _installerPath;
    private string? _downloadedHash;
    private bool _signatureOk = true;
    private string _signatureSubject = "";
    private string _signatureError = "";
    private string _signatureThumbprint = "";
    private bool _revocationOffline;
    private bool _revocationNotConfigured;
    private bool _downloading;

    public UpdateWindow()
    {
        InitializeComponent();
        WindowChromeHelper.Attach(this, fixedSize: true);
        // VIS-29: NoResize dialog - the release notes and the button row must
        // stay reachable on small work areas (1366x768 @200% = 683x360 DIP).
        SourceInitialized += (_, _) => WindowPlacement.FitToWorkArea(this);
        CurrentVersionText.Text = LocalizationService.T("update.current", ("version", UpdateChecker.CurrentVersion));
        StatusText.Text = LocalizationService.T("update.checking");
        Loaded += UpdateWindow_Loaded;
    }

    private async void UpdateWindow_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            _update = await UpdateChecker.FetchLatestAsync(_cts.Token);
            if (_update is null)
            {
                StatusText.Text = LocalizationService.T("settings.update.none",
                    ("version", UpdateChecker.CurrentVersion));
                CurrentVersionText.Text = "";
                return;
            }

            StatusText.Text = LocalizationService.T("update.available", ("version", _update.Version));
            LatestVersionText.Text = LocalizationService.T("update.latest", ("version", _update.Version));

            if (string.IsNullOrWhiteSpace(_update.DownloadUrl))
            {
                ErrorText.Text = LocalizationService.T("update.no_installer");
                return;
            }

            if (_update.Size > 0)
                LatestVersionText.Text += " · " + FormatSize(_update.Size);

            if (!string.IsNullOrWhiteSpace(_update.ReleaseNotes))
            {
                // VIS-28: show the notes in full - the window content scrolls,
                // so nothing is hidden behind the old 1200-character cut.
                NotesText.Text = _update.ReleaseNotes;
            }

            // SEC-02: without a pinned SHA256 the update cannot be verified,
            // so the download is refused up front instead of after the fact.
            if (string.IsNullOrWhiteSpace(_update.ExpectedSha256))
            {
                ErrorText.Text = LocalizationService.T("update.reject.no_hash");
                LogService.Warning($"Update {_update.Version} refused: no pinned SHA256 " +
                                   $"(url={_update.DownloadUrl})");
                return;
            }

            DownloadButton.Visibility = Visibility.Visible;
            HashSourceText.Text = LocalizationService.T(_update.HashSource switch
            {
                "asset-digest" => "update.hash_from_asset",
                "checksums-file" => "update.hash_from_sums",
                _ => "update.hash_from_notes",
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            LogService.Error("Update check failed", ex);
            StatusText.Text = LocalizationService.T("update.check_failed");
            ErrorText.Text = ErrorLocalizer.Describe(ex);
            ErrorText.ToolTip = ErrorLocalizer.TechnicalDetails(ex);
        }
    }

    private async void Download_Click(object sender, RoutedEventArgs e)
    {
        if (_downloading || _update is null || string.IsNullOrWhiteSpace(_update.DownloadUrl)) return;

        _downloading = true;
        DownloadButton.IsEnabled = false;
        CloseButton.IsEnabled = false;
        ProgressPanel.Visibility = Visibility.Visible;
        DownloadBar.Value = 0;
        ErrorText.Text = "";
        StatusText.Text = LocalizationService.T("settings.update.downloading", ("version", _update.Version));

        var destination = Path.Combine(Path.GetTempPath(),
            $"WallLift-{Sanitize(_update.Version)}-setup-windows-x64.exe");

        try
        {
            var progress = new Progress<double>(value =>
            {
                DownloadBar.Value = Math.Clamp(value, 0, 100);
                ProgressText.Text = $"{DownloadBar.Value:0}%";
            });

            await UpdateChecker.DownloadInstallerAsync(_update, destination, progress, _cts.Token);

            _downloadedHash = UpdateChecker.ComputeSha256(destination);

            var signature = AuthenticodeService.Verify(destination);
            _signatureOk = signature.Ok;
            _signatureSubject = signature.Subject;
            _signatureError = signature.Error;
            _revocationOffline = signature.RevocationOffline;
            _revocationNotConfigured = signature.RevocationNotConfigured;
            _signatureThumbprint = signature.Thumbprint;

            var verdict = UpdateChecker.ValidateInstaller(
                _update.ExpectedSha256, _downloadedHash, _signatureOk, _signatureSubject,
                _signatureThumbprint);

            if (!verdict.Ok)
            {
                // Fail closed: drop the file and explain why it was rejected.
                try { File.Delete(destination); } catch { }
                _installerPath = null;
                LogService.Warning($"Update {_update.Version} rejected: {verdict.Key} " +
                                   $"(hash={_downloadedHash}, expected={_update.ExpectedSha256 ?? "none"}, " +
                                   $"signed={_signatureOk}, subject={_signatureSubject})");
                StatusText.Text = LocalizationService.T("update.rejected");
                ErrorText.Text = LocalizationService.T(verdict.Key);
                ErrorText.ToolTip = LocalizationService.T("update.hash_details",
                    ("hash", _downloadedHash),
                    ("expected", _update.ExpectedSha256 ?? "-"));
                DownloadButton.Visibility = Visibility.Visible;
                DownloadButton.IsEnabled = true;
                return;
            }

            _installerPath = destination;
            StatusText.Text = LocalizationService.T("update.downloaded");
            ProgressText.Text = LocalizationService.T("update.hash_ok", ("hash", _downloadedHash));
            ErrorText.Text = LocalizationService.T("update.signed_by", ("subject", _signatureSubject));
            if (_revocationOffline)
            {
                // SEC-05: the revocation server was unreachable — the user
                // still has to confirm the launch below, now with a reason.
                ErrorText.Text += "\n" + LocalizationService.T("update.revocation_offline");
                ErrorText.ToolTip = _signatureError;
            }
            if (_revocationNotConfigured)
            {
                // SEC-13: a certificate without revocation endpoints gets its
                // own explicit notice instead of the "offline" wording.
                ErrorText.Text += "\n" + LocalizationService.T("update.revocation_not_configured");
                ErrorText.ToolTip = _signatureError;
            }

            LaunchButton.Visibility = Visibility.Visible;
            DownloadButton.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = LocalizationService.T("update.cancelled");
        }
        catch (Exception ex)
        {
            LogService.Error("Update download failed", ex);
            StatusText.Text = LocalizationService.T("update.download_failed");
            ErrorText.Text = ErrorLocalizer.Describe(ex);
            ErrorText.ToolTip = ErrorLocalizer.TechnicalDetails(ex);
            DownloadButton.IsEnabled = true;
        }
        finally
        {
            _downloading = false;
            CloseButton.IsEnabled = true;
        }
    }

    /// <summary>
    /// SEC-10/SEC-15: re-hash and re-validate the installer on disk. Called
    /// once before the confirmation dialog (fail fast) and again *after* it,
    /// immediately before <c>Process.Start</c> — the dialog is modal and can
    /// stay open indefinitely, so a check performed before it proves nothing
    /// about the file that is actually launched.
    /// </summary>
    /// <returns>false when the installer must not be started.</returns>
    private bool TryRevalidateInstaller(string stage)
    {
        if (_installerPath is null || !File.Exists(_installerPath)) return false;

        try
        {
            var current = UpdateChecker.ComputeSha256(_installerPath);
            var recheck = UpdateChecker.ValidateInstaller(
                _update?.ExpectedSha256, current, _signatureOk, _signatureSubject,
                _signatureThumbprint);
            if (!recheck.Ok)
            {
                LogService.Warning(
                    $"Update installer failed re-validation ({stage}): {recheck.Key}");
                try { File.Delete(_installerPath); } catch { }
                _installerPath = null;
                StatusText.Text = LocalizationService.T("update.rejected");
                ErrorText.Text = LocalizationService.T(recheck.Key);
                LaunchButton.Visibility = Visibility.Collapsed;
                DownloadButton.Visibility = Visibility.Visible;
                DownloadButton.IsEnabled = true;
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            LogService.Error($"Failed to re-validate the installer ({stage})", ex);
            ErrorText.Text = ErrorLocalizer.Describe(ex);
            ErrorText.ToolTip = ErrorLocalizer.TechnicalDetails(ex);
            return false;
        }
    }

    private void Launch_Click(object sender, RoutedEventArgs e)
    {
        // _installerPath is only set after ValidateInstaller passed, so the
        // hash and publisher are already verified (SEC-02).
        if (_installerPath is null || !File.Exists(_installerPath)) return;

        // SEC-10: the file sat in %TEMP% between download and launch, where
        // other local processes can write too — re-hash and re-validate so a
        // swap after the original check is detected.
        if (!TryRevalidateInstaller("before-confirmation")) return;

        var answer = AppDialog.Show(this,
            LocalizationService.T("update.launch_confirm"),
            LocalizationService.T("settings.update.title"),
            MessageBoxButton.YesNo, MessageBoxImage.Question,
            LocalizationService.T("update.signed_by", ("subject", _signatureSubject)));
        if (answer != MessageBoxResult.Yes) return;

        // SEC-15: re-validate again *after* the dialog and immediately before
        // Process.Start — the confirmation can sit open for an arbitrary time,
        // so the earlier check does not cover the file we are about to run.
        if (!TryRevalidateInstaller("after-confirmation")) return;

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_installerPath)
            {
                UseShellExecute = true,
            });

            // UPD-01: the installer must not fight a running WallLift for its
            // own exe. Closing here (after a successful start) lets Inno Setup
            // replace the files; closing is skipped when Process.Start failed.
            Close();
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            LogService.Error("Failed to launch the installer", ex);
            ErrorText.Text = LocalizationService.T("settings.update.launch_failed",
                ("error", ErrorLocalizer.Describe(ex)));
            ErrorText.ToolTip = ErrorLocalizer.TechnicalDetails(ex);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _cts.Cancel();
    }

    private static string Sanitize(string value)
    {
        foreach (var c in Path.GetInvalidFileNameChars())
            value = value.Replace(c, '_');
        return value;
    }

    private static string FormatSize(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024)
            return (bytes / (1024.0 * 1024 * 1024)).ToString("0.0") + " GB";
        return (bytes / (1024.0 * 1024)).ToString("0") + " MB";
    }
}
