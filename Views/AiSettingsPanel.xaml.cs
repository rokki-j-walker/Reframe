using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using WallLift.Models;
using WallLift.Services;

namespace WallLift.Views;

public partial class AiSettingsPanel : UserControl
{
    private AppSettings _draft = new();
    private CancellationTokenSource? _downloadCts;
    private CancellationTokenSource? _verifyCts;
    private bool _closed;
    private bool _isInline;

    public AiSettingsPanel()
    {
        InitializeComponent();
        // LOC-13: the three status lines are painted imperatively (they are
        // not loc:Loc bindings), so they have to be re-rendered when the
        // language pack swaps while this panel is on screen.
        Loaded += (_, _) =>
        {
            if (_languageHooked) return;
            _languageHooked = true;
            LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
        };
        Unloaded += (_, _) =>
        {
            // LOC-13 AC: after Unloaded there must be no subscription left.
            if (_languageHooked)
            {
                _languageHooked = false;
                LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
            }
            _closed = true;
            _downloadCts?.Cancel();
            _verifyCts?.Cancel();
        };
    }

    private bool _languageHooked;

    private void OnLanguageChanged()
    {
        if (_closed || AssetStatusText is null || ExePathBox is null) return;

        // The validation line holds an already-translated sentence with no
        // stored key — drop it rather than keep it in the old language.
        if (ValidationText is not null) ValidationText.Text = "";

        if (_downloadStatusKey.Length > 0 && DownloadStatusText is not null)
            DownloadStatusText.Text = LocalizationService.T(_downloadStatusKey, _downloadStatusArgs);

        RefreshAssetStatus();
    }

    /// <summary>Last download/verify status, remembered so LOC-13 can re-render it.</summary>
    private string _downloadStatusKey = "";
    private (string Key, object? Value)[] _downloadStatusArgs = Array.Empty<(string, object?)>();

    private void SetDownloadStatus(string key, params (string Key, object? Value)[] args)
    {
        _downloadStatusKey = key;
        _downloadStatusArgs = args;
        if (DownloadStatusText is not null)
            DownloadStatusText.Text = LocalizationService.T(key, args);
    }

    public bool IsInline
    {
        get => _isInline;
        set
        {
            _isInline = value;
            if (CloseButton is not null)
                CloseButton.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            if (HeaderRow is not null)
                HeaderRow.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            if (HeaderRowDefinition is not null)
                HeaderRowDefinition.Height = value ? new GridLength(0) : new GridLength(40);
            if (FooterRow is not null)
                FooterRow.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            if (PanelBorder is not null)
            {
                PanelBorder.BorderThickness = value ? new Thickness(0) : new Thickness(1);
                if (value)
                    PanelBorder.Background = System.Windows.Media.Brushes.Transparent;
                else
                    PanelBorder.SetResourceReference(Border.BackgroundProperty, "AppSurfaceBrush");
            }
        }
    }

    public event EventHandler? Saved;
    public event EventHandler? Cancelled;

    /// <summary>REG-11: true while a Verify/Download is running.</summary>
    public bool IsBusy { get; private set; }

    /// <summary>REG-11: raised whenever <see cref="IsBusy"/> changes.</summary>
    public event EventHandler<bool>? BusyChanged;

    public AppSettings Result => _draft;

    public void LoadSettings(AppSettings settings)
    {
        _closed = false;
        _draft = settings.Clone();

        var models = new[]
        {
            "realesrgan-x4plus", "realesrnet-x4plus",
            "realesrgan-x4plus-anime", "realesr-animevideov3",
        }.ToList();
        if (!string.IsNullOrWhiteSpace(_draft.AiModel) && !models.Contains(_draft.AiModel))
            models.Add(_draft.AiModel);
        ModelCombo.ItemsSource = models;
        ModelCombo.SelectedItem = _draft.AiModel;

        var scales = new[] { "2", "3", "4" }.ToList();
        var scale = _draft.AiScale.ToString(CultureInfo.InvariantCulture);
        if (!scales.Contains(scale)) scales.Add(scale);
        ScaleCombo.ItemsSource = scales;
        ScaleCombo.SelectedItem = scale;

        AutoStyleCheck.IsChecked = _draft.AutoStyleAnalysis;

        var gpus = GpuService.GetOptions().ToList();
        if (!gpus.Any(g => g.Index == _draft.AiGpuId))
            // LOC-12: "GPU <id>" is a technical identifier for an adapter the
            // system could not name — deliberately not localized.
            gpus.Add(new GpuOption { Index = _draft.AiGpuId, Name = $"GPU {_draft.AiGpuId}" });
        GpuCombo.ItemsSource = gpus;
        GpuCombo.SelectedItem = gpus.First(g => g.Index == _draft.AiGpuId);

        var tiles = new[] { "0", "64", "96", "128", "160", "192", "256", "320", "384", "512" }.ToList();
        var tile = _draft.AiTileSize.ToString(CultureInfo.InvariantCulture);
        if (!tiles.Contains(tile)) tiles.Add(tile);
        TileCombo.ItemsSource = tiles;
        TileCombo.SelectedItem = tile;

        var threads = new[] { "1:1:1", "1:2:1", "1:2:2", "2:2:2", "2:3:2" }.ToList();
        if (!threads.Contains(_draft.AiThreadConfig)) threads.Add(_draft.AiThreadConfig);
        ThreadCombo.ItemsSource = threads;
        ThreadCombo.SelectedItem = _draft.AiThreadConfig;

        var cooldowns = new[] { "0", "0.2", "0.5", "1", "2", "3", "5" }.ToList();
        var cooldown = _draft.AiCooldownSeconds.ToString(CultureInfo.InvariantCulture);
        if (!cooldowns.Contains(cooldown)) cooldowns.Add(cooldown);
        CooldownCombo.ItemsSource = cooldowns;
        CooldownCombo.SelectedItem = cooldown;

        ExePathBox.Text = string.IsNullOrWhiteSpace(_draft.AiExePath)
            ? (File.Exists(AiAssetsService.RealEsrganExe) ? AiAssetsService.RealEsrganExe : "")
            : _draft.AiExePath;

        DownloadPanel.Visibility = Visibility.Collapsed;
        ValidationText.Text = "";
        RefreshAssetStatus();
        ContentScroll.ScrollToTop();
    }

    private Window? OwnerWindow => Window.GetWindow(this);

    private void RefreshAssetStatus()
    {
        var exe = ExePathBox.Text.Trim();
        var exeOk = !string.IsNullOrWhiteSpace(exe) && File.Exists(exe);
        // AI-01: status must reflect the model/scale chosen in this panel.
        var model = ModelCombo.SelectedItem?.ToString();
        var scale = int.TryParse(ScaleCombo.SelectedItem?.ToString(), out var s) ? s : 4;
        var modelsOk = exeOk && AiAssetsService.HasModelsFor(exe, model, scale);
        var clipOk = AiAssetsService.IsClipModelAvailable();
        var styleOk = AiAssetsService.IsStyleAnalyzerAvailable();

        AssetStatusText.Text = string.Join(Environment.NewLine, new[]
        {
            LocalizationService.T(exeOk && modelsOk ? "ai.status.realesrgan_ok" : "ai.status.realesrgan_missing"),
            LocalizationService.T(clipOk ? "ai.status.clip_ok" : "ai.status.clip_missing"),
            LocalizationService.T(styleOk ? "ai.status.style_ok" : "ai.status.style_missing"),
        });
    }

    private void BrowseExe_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = LocalizationService.T("settings.dialog.choose_exe"),
            // LOC-12: the second category is user-facing and must follow the
            // language pack ("Файлы EXE" in ru); "Real-ESRGAN" is a product
            // name and stays as is.
            Filter = "Real-ESRGAN|realesrgan-ncnn-vulkan.exe|" +
                    LocalizationService.T("settings.dialog.exe_files") + "|*.exe",
            CheckFileExists = true,
        };
        var owner = OwnerWindow;
        var result = owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
        if (result == true)
        {
            ExePathBox.Text = dialog.FileName;
            RefreshAssetStatus();
        }
    }

    private async void Verify_Click(object sender, RoutedEventArgs e)
    {
        // PERF-06: hashing ~1 GB on the UI thread froze the panel; run it in
        // the background with progress and a cancel button.
        if (_verifyCts is not null) return;

        var exe = ExePathBox.Text.Trim();
        // UI-affinity: the combos are DependencyObjects - read them HERE,
        // on the UI thread. Inside the Task.Run lambda this threw
        // InvalidOperationException ("a different thread owns this object")
        // on the worker before VerifyAll even started (live repro 2026-12-08).
        var model = ModelCombo.SelectedItem?.ToString();
        var scale = int.TryParse(ScaleCombo.SelectedItem?.ToString(), out var sc) ? sc : 4;
        _verifyCts = new CancellationTokenSource();
        var token = _verifyCts.Token;
        SetBusy(true);
        DownloadPanel.Visibility = Visibility.Visible;
        CancelVerifyButton.Visibility = Visibility.Visible;
        DownloadProgressBar.Value = 0;
        SetDownloadStatus("ai.verifying");

        try
        {
            var progress = new Progress<AssetProgress>(p =>
            {
                if (_closed) return;
                // Total is unknown up front: show a file counter instead.
                SetDownloadStatus("ai.verifying_progress", ("count", p.Done));
            });

            var report = await Task.Run(
                () => AiAssetsService.VerifyAll(exe, deep: true, progress, token, model, scale),
                token);
            if (_closed) return;

            SetDownloadStatus("ai.verify_done");
            var details = AiAssetsService.FormatReportForDialog(report.Messages);
            var message = LocalizationService.T(report.Ok ? "assets.verify.ok" : "assets.verify.problems");
            var title = LocalizationService.T("assets.verify.title");
            AppDialog.Show(OwnerWindow, message, title, MessageBoxButton.OK,
                report.Ok ? MessageBoxImage.Information : MessageBoxImage.Warning, details);
        }
        catch (OperationCanceledException)
        {
            if (!_closed) SetDownloadStatus("ai.verify_cancelled");
        }
        catch (Exception ex)
        {
            LogService.Error("AI assets verification failed", ex);
            if (!_closed)
            {
                SetDownloadStatus("ai.verify_failed");
                AppDialog.Show(OwnerWindow,
                    LocalizationService.T("assets.download.failed", ("error", ErrorLocalizer.Describe(ex))),
                    LocalizationService.T("common.error"), MessageBoxButton.OK,
                    MessageBoxImage.Error, ErrorLocalizer.TechnicalDetails(ex));
            }
        }
        finally
        {
            _verifyCts?.Dispose();
            _verifyCts = null;
            if (!_closed)
            {
                CancelVerifyButton.Visibility = Visibility.Collapsed;
                SetBusy(false);
            }
        }
    }

    private void CancelVerify_Click(object sender, RoutedEventArgs e)
    {
        _verifyCts?.Cancel();
        SetDownloadStatus("ai.verify_cancelling");
    }

    private async void Download_Click(object sender, RoutedEventArgs e)
    {
        var includeStyle = AutoStyleCheck.IsChecked == true;

        // SEC-07: Download performs the deep check, so a size-valid but
        // corrupted exe/model is detected here instead of being reported as
        // "already present" (the repair itself happens in DownloadMissingAsync).
        // PERF-10: those deep checks hash hundreds of MB — run them off the
        // UI thread with the buttons disabled (same pattern as Verify_Click).
        SetBusy(true);
        DownloadPanel.Visibility = Visibility.Visible;
        DownloadProgressBar.Value = 0;
        SetDownloadStatus("ai.verifying");

        try
        {
            var (needReal, needStyle) = await Task.Run(() =>
            {
                var real = !AiAssetsService.IsRealEsrganAvailable(deep: true);
                // SEC-06/SEC-07: Download re-hashes CLIP and the style
                // analyzer so a corrupt-but-full file is repaired rather
                // than skipped.
                var style = includeStyle &&
                            (!AiAssetsService.IsStyleAnalyzerAvailable(deep: true) ||
                             !AiAssetsService.IsClipModelAvailable(deep: true));
                return (real, style);
            });
            if (_closed) return;

            if (!needReal && !needStyle)
            {
                ShowInfo("ai.nothing_to_download");
                return;
            }

            var size = (needReal ? 120_000_000L : 0) + (needStyle ? 200_000_000L + AiAssetsService.ClipDownloadSize : 0);
            var text = LocalizationService.T("ai.download_confirm", ("size", SizeFormatter.Format(size)));
            var title = LocalizationService.T("assets.ai_components.title");
            var answer = AppDialog.Show(OwnerWindow, text, title, MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes || _closed) return;

            _downloadCts = new CancellationTokenSource();
            var downloadToken = _downloadCts.Token;
            DownloadProgressBar.Value = 0;
            SetDownloadStatus("assets.download.starting");

            var progress = new Progress<AssetProgress>(p =>
            {
                if (_closed) return;
                var percent = p.Total > 0 ? (int)Math.Clamp(p.Done * 100 / p.Total, 0, 100) : 0;
                DownloadProgressBar.Value = percent;
                SetDownloadStatus("ai.downloading", ("percent", percent));
            });

            // PERF-13: DownloadMissingAsync deep-hashes hundreds of MB and
            // unzips archives synchronously before its first real await, so
            // awaiting it directly froze the panel for seconds. Same
            // background treatment as the pre-check above (PERF-10).
            var repaired = await Task.Run(() =>
                AiAssetsService.DownloadMissingAsync(includeStyle, progress, downloadToken));
            if (_closed) return;
            ExePathBox.Text = AiAssetsService.RealEsrganExe;
            RefreshAssetStatus();
            if (repaired > 0)
            {
                // SEC-07: tell the user that corrupt files were replaced.
                LogService.Info($"AI assets download repaired {repaired} corrupt file(s)");
                AppDialog.Show(OwnerWindow,
                    LocalizationService.T("assets.download.repaired", ("count", repaired)),
                    LocalizationService.T("assets.ai_components.title"),
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                ShowInfo("ai.download_done");
            }
        }
        catch (OperationCanceledException)
        {
            if (!_closed) SetDownloadStatus("assets.download.cancelled");
        }
        catch (Exception ex)
        {
            LogService.Error("AI assets download failed", ex);
            if (!_closed)
            {
                var errorText = LocalizationService.T("assets.download.failed",
                    ("error", ErrorLocalizer.Describe(ex)));
                var errorTitle = LocalizationService.T("common.error");
                AppDialog.Show(OwnerWindow, errorText, errorTitle, MessageBoxButton.OK,
                    MessageBoxImage.Error, ErrorLocalizer.TechnicalDetails(ex));
            }
        }
        finally
        {
            _downloadCts?.Dispose();
            _downloadCts = null;
            if (!_closed) SetBusy(false);
        }
    }

    private void ShowInfo(string key)
    {
        AppDialog.Show(OwnerWindow, LocalizationService.T(key),
            LocalizationService.T("assets.ai_components.title"),
            MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void SetBusy(bool busy)
    {
        // REG-11: tell the owner so Start can be disabled too — a run started
        // mid-download would hide the window under a task that keeps going.
        IsBusy = busy;
        BusyChanged?.Invoke(this, busy);

        VerifyButton.IsEnabled = !busy;
        DownloadButton.IsEnabled = !busy;
        ModelCombo.IsEnabled = !busy;
        ScaleCombo.IsEnabled = !busy;
        AutoStyleCheck.IsEnabled = !busy;
        ExePathBox.IsEnabled = !busy;
        GpuCombo.IsEnabled = !busy;
        TileCombo.IsEnabled = !busy;
        ThreadCombo.IsEnabled = !busy;
        CooldownCombo.IsEnabled = !busy;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        ApplyTo(_draft);
        Saved?.Invoke(this, EventArgs.Empty);
    }

    public void ApplyTo(AppSettings target)
    {
        target.AiModel = ModelCombo.SelectedItem?.ToString() ?? target.AiModel;
        if (int.TryParse(ScaleCombo.SelectedItem?.ToString(), out var scale)) target.AiScale = scale;
        target.AutoStyleAnalysis = AutoStyleCheck.IsChecked == true;
        if (GpuCombo.SelectedItem is GpuOption gpu) target.AiGpuId = gpu.Index;
        if (int.TryParse(TileCombo.SelectedItem?.ToString(), out var tile)) target.AiTileSize = tile;
        target.AiThreadConfig = ThreadCombo.SelectedItem?.ToString() ?? target.AiThreadConfig;
        if (double.TryParse(CooldownCombo.SelectedItem?.ToString(), NumberStyles.Float,
                CultureInfo.InvariantCulture, out var cooldown)) target.AiCooldownSeconds = cooldown;
        target.AiExePath = ExePathBox.Text.Trim();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _downloadCts?.Cancel();
        Cancelled?.Invoke(this, EventArgs.Empty);
    }
}
