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
    private bool _downloading;

    public UpdateWindow()
    {
        InitializeComponent();
        WindowChromeHelper.Attach(this, fixedSize: true);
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
                NotesText.Text = _update.ReleaseNotes.Length > 1200
                    ? _update.ReleaseNotes[..1200] + "…"
                    : _update.ReleaseNotes;

            DownloadButton.Visibility = Visibility.Visible;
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
            if (!string.IsNullOrWhiteSpace(_update.ExpectedSha256) &&
                !string.Equals(_downloadedHash, _update.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(destination); } catch { }
                _installerPath = null;
                StatusText.Text = LocalizationService.T("update.hash_mismatch");
                ErrorText.Text = LocalizationService.T("update.hash_details",
                    ("hash", _downloadedHash), ("expected", _update.ExpectedSha256));
                DownloadButton.Visibility = Visibility.Visible;
                DownloadButton.IsEnabled = true;
                return;
            }

            var signature = AuthenticodeService.Verify(destination);
            _signatureOk = signature.Ok;
            _signatureSubject = signature.Subject;
            _signatureError = signature.Error;
            _installerPath = destination;
            StatusText.Text = LocalizationService.T("update.downloaded");
            ProgressText.Text = LocalizationService.T("update.hash_ok", ("hash", _downloadedHash));
            if (!_signatureOk)
            {
                ErrorText.Text = LocalizationService.T("update.unsigned_short");
                StatusText.Text = LocalizationService.T("update.downloaded_unsigned");
            }
            else if (!string.IsNullOrWhiteSpace(_signatureSubject))
            {
                ErrorText.Text = LocalizationService.T("update.signed_by", ("subject", _signatureSubject));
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

    private void Launch_Click(object sender, RoutedEventArgs e)
    {
        if (_installerPath is null || !File.Exists(_installerPath)) return;

        if (!_signatureOk)
        {
            var warning = AppDialog.Show(this,
                LocalizationService.T("update.unsigned_warning"),
                LocalizationService.T("settings.update.title"),
                MessageBoxButton.YesNo, MessageBoxImage.Warning,
                string.IsNullOrWhiteSpace(_signatureError) ? null : _signatureError);
            if (warning != MessageBoxResult.Yes) return;
        }

        var answer = AppDialog.Show(this,
            LocalizationService.T("update.launch_confirm"),
            LocalizationService.T("settings.update.title"),
            MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_installerPath)
            {
                UseShellExecute = true,
            });
            Close();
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
