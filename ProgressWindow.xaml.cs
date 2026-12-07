using System;
using System.ComponentModel;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using MaterialDesignThemes.Wpf;
using WallLift.Models;
using WallLift.Services;
using WallLift.Views;

namespace WallLift;

public partial class ProgressWindow : Window
{
    private readonly ImageProcessor _processor;
    private bool _finished;
    private bool _closed;
    private bool _closeRequested;
    private bool _compact;
    private double _normalWidth = 860;
    private double _normalHeight = 600;
    private double _normalMinWidth = 720;
    private double _normalMinHeight = 500;
    private WindowState _normalState = WindowState.Normal;
    private Task? _runTask;

    public ProgressWindow(AppSettings settings, List<string> selectedFiles, string folder)
    {
        InitializeComponent();
        WindowChromeHelper.Attach(this);
        WindowPlacement.ApplyTestScreenIfRequested(this);
        // VIS-16: clamp the design size to the monitor's work area; for small
        // batches ApplyAdaptiveHeight shrinks it further on Loaded.
        SourceInitialized += (_, _) => WindowPlacement.FitToWorkArea(this);

        var sourceDir = selectedFiles.Count > 0
            ? Path.GetDirectoryName(selectedFiles[0]) ?? folder
            : folder;

        _processor = new ImageProcessor(sourceDir, settings, selectedFiles);

        StateText.Text = LocalizationService.T("progress.state.preparing");
        CompactStateText.Text = LocalizationService.T("progress.state.preparing");
        CurrentFileText.Text = LocalizationService.T("progress.initial.file");
        TotalText.Text = LocalizationService.T("progress.total", ("done", 0), ("total", 0), ("percent", 0));
        CurrentText.Text = LocalizationService.T("progress.current.percent", ("percent", 0));
        CompactProgressText.Text = "0 / " + _processor.Stats.TotalCount + " · 0%";
        ResultPathText.Text = LocalizationService.T("progress.folder", ("path", _processor.ResultDir));

        _processor.StatusChanged += status => RunOnUi(() =>
        {
            StateText.Text = status;
            CompactStateText.Text = status;
        });
        _processor.TotalProgressChanged += (done, total, percent) => RunOnUi(() =>
        {
            TotalBar.Value = percent;
            CompactBar.Value = percent;
            TotalText.Text = LocalizationService.T("progress.total",
                ("done", done), ("total", total), ("percent", percent));
            CompactProgressText.Text = LocalizationService.T("progress.compact_total",
                ("done", done), ("total", total), ("percent", percent));
        });
        _processor.CurrentProgressChanged += (percent, text) => RunOnUi(() =>
        {
            CurrentBar.Value = percent;
            CurrentText.Text = string.IsNullOrWhiteSpace(text)
                ? LocalizationService.T("progress.current.percent", ("percent", percent))
                : LocalizationService.T("progress.current.text", ("text", text));
        });
        _processor.FileStarted += file => RunOnUi(() =>
        {
            CurrentFileText.Text = LocalizationService.T("progress.file", ("filename", file));
            CurrentFileText.ToolTip = file;
            CompactFileText.Text = file;
            CompactFileText.ToolTip = file;
        });
        _processor.FileCopied += file => RunOnUi(() => AddItem(CopiedBox, file));
        _processor.FileProcessed += file => RunOnUi(() => AddItem(ProcessedBox, file));
        _processor.FileError += (file, summary, detail) => RunOnUi(() => AddError(file, summary, detail));
        _processor.AiFallback += (file, summary, detail) => RunOnUi(() => AddAiFallback(file, summary, detail));
        _processor.StatsChanged += stats => RunOnUi(() => UpdateStats(stats));
        _processor.Finished += (cancelled, errors, resultDir) => RunOnUi(() =>
            OnFinished(cancelled, errors, resultDir));

        Loaded += ProgressWindow_Loaded;
        SizeChanged += (_, _) => UpdateContentWidth();
        Closed += (_, _) =>
        {
            _closed = true;
            // REL-25: the processor owns a CTS and a pause event with a
            // kernel handle — release them with the window.
            _processor.Dispose();
        };
    }

    private void UpdateContentWidth()
    {
        if (ProgressContentGrid is null) return;
        var available = ActualWidth - 32;
        // VIS-26: never force the grid wider than the viewport — on a small
        // work area (high DPI) the fixed 600-dip floor used to clip it.
        ProgressContentGrid.Width = Math.Clamp(available, Math.Min(600, available), 1100);
    }

    /// <summary>
    /// Small batches do not need a 600-dip tall window: shrink it so the
    /// three lists are not almost empty (VIS-15). Large batches keep the
    /// default height and scroll inside MaxHeight-bounded lists.
    /// </summary>
    private void ApplyAdaptiveHeight()
    {
        // Re-fit first (VIS-16): the work area may be smaller than 420 DIP.
        WindowPlacement.FitToWorkArea(this);

        var total = _processor.Stats.TotalCount;
        if (total <= 0 || total > 3) return;
        if (WindowState != WindowState.Normal) return;

        // VIS-32: FitToWorkArea may already have relaxed MinHeight below the
        // 360 design value on a small work area — raising it back would push
        // the expanded window past the bottom edge.
        _normalMinHeight = Math.Min(360, MinHeight);
        MinHeight = Math.Min(_normalMinHeight, Height);
        Height = Math.Min(420, Height);
        _normalHeight = Height;
        UpdateContentWidth();
    }

    private async void ProgressWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (_compact) SetCompact(false);
        UpdateContentWidth();
        ApplyAdaptiveHeight();
        try
        {
            _runTask = _processor.RunAsync();
            await _runTask;
        }
        catch (Exception ex)
        {
            LogService.Error("Processing failed unexpectedly", ex);
            RunOnUi(() =>
            {
                if (_closed) return;
                _finished = true;
                // VIS-31: the counters never arrived (the event did not fire),
                // so "finished with errors: 1" contradicted the header that
                // still reads 0. Report the failure without a count.
                StateText.Text = LocalizationService.T("progress.failed");
                CompactStateText.Text = StateText.Text;
                ResultPathText.Text = LocalizationService.T("progress.result", ("path", _processor.ResultDir));
                ResultPathText.ToolTip = _processor.ResultDir;
                ErrorReportText.Text = LocalizationService.T("progress.failed");
                ErrorReportText.ToolTip = LogService.LogDir;
                ErrorReportText.Visibility = Visibility.Visible;
                // VIS-22: the failure path must reach the same end state as
                // OnFinished — including the compact layout, where Pause/Cancel
                // used to stay enabled and the Close button never appeared.
                ApplyFinishedControls();
            });
        }
    }

    private void UpdateStats(ProcessingStats stats)
    {
        // PERF-09: workers mutate the counters under lock(stats); read them
        // under the same lock so the three headers always show one
        // consistent cut instead of a mix of two moments.
        int copied, processed, errors, total;
        double copiedPercent, processedPercent, errorPercent;
        lock (stats)
        {
            copied = stats.CopiedCount;
            processed = stats.ProcessedCount;
            errors = stats.ErrorCount;
            total = stats.TotalCount;
            copiedPercent = stats.CopiedPercent;
            processedPercent = stats.ProcessedPercent;
            errorPercent = stats.ErrorPercent;
        }

        CopiedHeader.Text = LocalizationService.T("progress.copied",
            ("count", copied), ("total", total), ("percent", copiedPercent));
        ProcessedHeader.Text = LocalizationService.T("progress.processed",
            ("count", processed), ("total", total), ("percent", processedPercent));
        ErrorsHeader.Text = LocalizationService.T("progress.errors",
            ("count", errors), ("total", total), ("percent", errorPercent));
    }

    /// <summary>
    /// PERF-08: a scroll request on every insert makes large batches janky
    /// (up to 4 lists × 2000 items). Scroll on the first item and then only
    /// every <paramref name="interval"/>-th one.
    /// </summary>
    internal static bool ShouldScroll(int totalCount, int interval = 25)
    {
        if (totalCount <= 1) return true;
        if (interval <= 0) return true;
        return totalCount % interval == 0;
    }

    private static void AddItem(ListBox list, string file)
    {
        if (list.Items.Count >= 2000) return;
        // VIS-30: four columns leave ~170 px per cell, so the full path must
        // be readable on hover — the same rule AddError/AddAiFallback follow.
        var item = new ListBoxItem
        {
            Content = file,
            ToolTip = file,
            Padding = new Thickness(4, 2, 4, 2),
        };
        list.Items.Add(item);
        if (ShouldScroll(list.Items.Count)) list.ScrollIntoView(item);
    }

    private void AddError(string file, string summary, string detail)
    {
        if (ErrorsBox.Items.Count >= 2000) return;
        var item = new ListBoxItem
        {
            // LOC-02: localized summary in the list, raw detail on hover.
            Content = file + " — " + summary,
            ToolTip = string.IsNullOrWhiteSpace(detail) ? summary : detail,
            Foreground = TryFindResource("AppErrorBrush") as Brush ?? Brushes.OrangeRed,
            Padding = new Thickness(4, 2, 4, 2),
        };
        ErrorsBox.Items.Add(item);
        // PERF-08: errors are rarer, so they get a tighter interval.
        if (ShouldScroll(ErrorsBox.Items.Count, interval: 5))
            ErrorsBox.ScrollIntoView(item);
    }

    private void AddAiFallback(string file, string summary, string detail)
    {
        // VIS-18: warnings never go into ErrorsBox — the header says
        // "Errors: 0" while the list showed a row, which read as a bug.
        if (_closed || WarningsBox is null) return;
        // VIS-23: apply the cap *before* touching the header — otherwise the
        // count kept growing past the 2000 rows actually in the list.
        if (WarningsBox.Items.Count >= 2000) return;

        WarningsColumn.Width = new GridLength(1, GridUnitType.Star);
        WarningsCard.Visibility = Visibility.Visible;
        var item = new ListBoxItem
        {
            // LOC-02: localized summary in the list, raw detail on hover.
            Content = file + " — " + summary,
            ToolTip = string.IsNullOrWhiteSpace(detail) ? summary : detail,
            Foreground = TryFindResource("AppWarningBrush") as Brush ?? Brushes.Orange,
            Padding = new Thickness(4, 2, 4, 2),
        };
        WarningsBox.Items.Add(item);
        WarningsHeader.Text = LocalizationService.T("progress.warnings_header_count",
            ("count", WarningsBox.Items.Count));
        if (ShouldScroll(WarningsBox.Items.Count, interval: 5))
            WarningsBox.ScrollIntoView(item);
    }

    private void OnFinished(bool cancelled, int errors, string resultDir)
    {
        if (_closed) return;
        _finished = true;

        StateText.Text = cancelled
            ? LocalizationService.T("progress.finished_cancelled")
            : errors > 0
                ? LocalizationService.T("progress.finished_errors", ("count", errors))
                : LocalizationService.T("progress.finished_success");

        ResultPathText.Text = LocalizationService.T("progress.result", ("path", resultDir));
        ResultPathText.ToolTip = resultDir;
        if (!string.IsNullOrWhiteSpace(_processor.ErrorReportPath))
        {
            // VIS-20: warnings-only reports get a neutral label.
            ErrorReportText.Text = LocalizationService.T(
                _processor.ErrorReportWarningsOnly ? "progress.warning_report" : "progress.error_report",
                ("path", _processor.ErrorReportPath));
            ErrorReportText.ToolTip = _processor.ErrorReportPath;
            ErrorReportText.Visibility = Visibility.Visible;
        }

        ApplyFinishedControls();
        if (!cancelled)
        {
            CurrentBar.Value = 100;
            CompactBar.Value = 100;
            CurrentText.Text = LocalizationService.T("progress.current.percent", ("percent", 100));
        }

        if (_closeRequested) Close();
    }

    /// <summary>
    /// Shared end state for both layouts (VIS-22): normal and compact
    /// controls must switch together whether the run finished or the
    /// processor threw.
    /// </summary>
    private void ApplyFinishedControls()
    {
        PauseButton.IsEnabled = false;
        PauseButton.Content = LocalizationService.T("progress.pause_button");
        CancelButton.Visibility = Visibility.Collapsed;
        CloseButton.Visibility = Visibility.Visible;
        OpenResultButton.Visibility = Visibility.Visible;
        CompactPauseButton.IsEnabled = false;
        CompactPauseButton.Visibility = Visibility.Collapsed;
        CompactOpenResultButton.Visibility = Visibility.Visible;
        CompactCloseButton.Visibility = Visibility.Visible;
    }

    private void Pause_Click(object sender, RoutedEventArgs e)
    {
        if (_finished) return;

        if (_processor.IsPaused)
            _processor.Resume();
        else
            _processor.Pause();

        UpdatePauseButtons();
    }

    private void UpdatePauseButtons()
    {
        var paused = _processor.IsPaused;
        var text = LocalizationService.T(paused ? "progress.resume_button" : "progress.pause_button");
        var tooltip = LocalizationService.T(paused ? "progress.resume_tooltip" : "progress.pause_tooltip");
        PauseButton.Content = text;
        PauseButton.ToolTip = tooltip;
        CompactPauseButton.Content = text;
        CompactPauseButton.ToolTip = tooltip;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_finished) return;

        var answer = AppDialog.Show(this,
            LocalizationService.T("progress.cancel_message"),
            LocalizationService.T("progress.cancel_title"),
            MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        PauseButton.IsEnabled = false;
        CompactPauseButton.IsEnabled = false;
        CancelButton.IsEnabled = false;
        _processor.Cancel();
    }

    private void OpenResult_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!Directory.Exists(_processor.ResultDir)) return;
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_processor.ResultDir)
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            LogService.Error("Failed to open the result folder", ex);
            AppDialog.Show(this, ErrorLocalizer.Describe(ex), LocalizationService.T("common.error"),
                MessageBoxButton.OK, MessageBoxImage.Error, ErrorLocalizer.TechnicalDetails(ex));
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void TitleBarClose_Click(object sender, RoutedEventArgs e) => Close();

    private void Compact_Click(object sender, RoutedEventArgs e) => SetCompact(!_compact);

    private void Expand_Click(object sender, RoutedEventArgs e) => SetCompact(false);

    private void SetCompact(bool compact)
    {
        if (_compact == compact) return;

        if (compact)
        {
            _normalState = WindowState;
            var bounds = WindowState == WindowState.Normal
                ? new Rect(Left, Top, ActualWidth, ActualHeight)
                : RestoreBounds;
            _normalWidth = bounds.Width > 0 ? bounds.Width : Width;
            _normalHeight = bounds.Height > 0 ? bounds.Height : Height;
            _normalMinWidth = MinWidth;
            _normalMinHeight = MinHeight;

            if (WindowState == WindowState.Maximized)
                WindowState = WindowState.Normal;

            ResizeMode = ResizeMode.NoResize;
            MaximizeButton.Visibility = Visibility.Collapsed;
            MinWidth = 420;
            MinHeight = 110;
            Width = Math.Max(420, _normalWidth / 2);
            Height = 140;
            WindowChromeHelper.SetFixedSize(this, true);
            ProgressContentGrid.Visibility = Visibility.Collapsed;
            CompactContent.Visibility = Visibility.Visible;
            CompactPauseButton.Visibility = _finished ? Visibility.Collapsed : Visibility.Visible;
            CompactOpenResultButton.Visibility = _finished ? Visibility.Visible : Visibility.Collapsed;
            CompactCloseButton.Visibility = _finished ? Visibility.Visible : Visibility.Collapsed;
            if (!_finished) UpdatePauseButtons();
        }
        else
        {
            ResizeMode = ResizeMode.CanResize;
            MaximizeButton.Visibility = Visibility.Visible;
            WindowChromeHelper.SetFixedSize(this, false);
            ProgressContentGrid.Visibility = Visibility.Visible;
            CompactContent.Visibility = Visibility.Collapsed;
            MinWidth = _normalMinWidth;
            MinHeight = _normalMinHeight;
            Width = Math.Max(_normalMinWidth, _normalWidth);
            Height = Math.Max(_normalMinHeight, _normalHeight);

            if (_normalState == WindowState.Maximized)
                WindowState = WindowState.Maximized;
        }

        _compact = compact;
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_finished)
        {
            _closed = true;
            return;
        }

        if (_closeRequested)
        {
            e.Cancel = true;
            return;
        }

        var answer = AppDialog.Show(this,
            LocalizationService.T("progress.close_message"),
            LocalizationService.T("progress.close_title"),
            MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes)
        {
            e.Cancel = true;
            return;
        }

        e.Cancel = true;
        _closeRequested = true;
        PauseButton.IsEnabled = false;
        CompactPauseButton.IsEnabled = false;
        CancelButton.IsEnabled = false;
        _processor.Cancel();

        try
        {
            if (_runTask is not null) await _runTask;
        }
        catch (Exception ex)
        {
            LogService.Error("Error while waiting for processing to stop", ex);
        }

        _finished = true;
        _closed = true;
        Close();
    }

    private void RunOnUi(Action action)
    {
        if (_closed || Dispatcher.HasShutdownStarted) return;
        try
        {
            Dispatcher.Invoke(() =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    // REL-32: an exception from the update delegate itself is
                    // a real defect (e.g. touching a closed element) — log it
                    // instead of silently killing every later update.
                    LogService.Error("Progress UI update failed", ex);
                }
            });
        }
        catch (TaskCanceledException)
        {
            // Expected: the window/dispatcher went away between the check
            // and the call.
        }
        catch (InvalidOperationException)
        {
            // The dispatcher shut down between the check and the call.
        }
    }
}
