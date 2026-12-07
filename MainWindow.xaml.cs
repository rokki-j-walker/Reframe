using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.Win32;
using WallLift.Models;
using WallLift.Services;
using WallLift.Views;

namespace WallLift;

public partial class MainWindow : Window
{
    private static readonly string[] SupportedExtensions =
        { ".jpg", ".jpeg", ".png", ".webp", ".bmp", ".tif", ".tiff" };

    private readonly AppSettings _settings;
    private readonly List<string> _selectedFiles = new();
    private readonly List<SizePreset> _presets;
    private readonly List<FormatOption> _formats;

    private bool _initializing = true;
    private bool _suppressPresetChange;
    private bool _busy;
    private bool _inlineAiLayout;
    private ProgressWindow? _progressWindow;
    /// <summary>Activation args that arrived before Loaded ran (FUN-28).</summary>
    private string[]? _pendingExternalArguments;

    public MainWindow(AppSettings settings)
    {
        _settings = settings;
        _presets = BuildPresets();
        _formats = BuildFormats();

        InitializeComponent();
        Loaded += MainWindow_Loaded;
        StateChanged += MainWindow_StateChanged;
        SizeChanged += (_, _) =>
        {
            UpdateContentWidth();
            UpdateResponsiveLayout();
        };
        WindowChromeHelper.Attach(this);
        WindowPlacement.ApplyTestScreenIfRequested(this);
        // VIS-17: re-evaluate when the window moves to another monitor, and
        // force a re-check when the DPI changes.
        LocationChanged += (_, _) => ApplyWorkAreaLimits();
        DpiChanged += (_, _) =>
        {
            _limitsMonitor = IntPtr.Zero;
            ApplyWorkAreaLimits(force: true);
        };
        PreviewKeyDown += MainWindow_PreviewKeyDown;

        // REG-11: while the inline AI panel verifies or downloads, a run must
        // not start — the window would hide under a task that keeps going and
        // its result dialog would appear over a hidden owner.
        AiInlinePanel.BusyChanged += (_, busy) =>
        {
            if (_busy) return;
            if (StartButton is not null) StartButton.IsEnabled = !busy;
        };
    }

    public void ApplyExternalArguments(string[] args)
    {
        if (_progressWindow is not null)
        {
            _progressWindow.Activate();
            return;
        }

        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Show();
        Activate();

        // FUN-28: MainWindow_Loaded writes the saved folder/mode and would
        // overwrite arguments that land before it runs — buffer them and
        // apply after Loaded instead. FUN-29: a cold-start command line and a
        // pipe activation may both arrive before Loaded, so append instead of
        // overwriting — dropping either one would lose the user's intent.
        if (!IsLoaded)
        {
            _pendingExternalArguments = _pendingExternalArguments is { } buffered
                ? buffered.Concat(args).ToArray()
                : args;
            return;
        }

        ApplyArgumentsCore(args);
    }

    /// <summary>
    /// One argument that resolved to something on disk (FUN-29).
    /// </summary>
    public sealed record ExternalArgument(string Path, bool IsFile);

    /// <summary>
    /// Pure, UI-free part of the argument handling: keeps the arguments that
    /// point at an existing folder or file, in the order they were given, and
    /// ignores everything else. Extracted so FUN-29 can be covered by tests
    /// that never create a window.
    /// </summary>
    public static IReadOnlyList<ExternalArgument> ResolveExternalArguments(IEnumerable<string> args)
    {
        var resolved = new List<ExternalArgument>();
        foreach (var raw in args)
        {
            var path = raw.Trim().Trim('"');
            if (Directory.Exists(path))
                resolved.Add(new ExternalArgument(path, IsFile: false));
            else if (File.Exists(path))
                resolved.Add(new ExternalArgument(path, IsFile: true));
        }

        return resolved;
    }

    private void ApplyArgumentsCore(string[] args)
    {
        foreach (var argument in ResolveExternalArguments(args))
        {
            if (argument.IsFile)
            {
                if (!_selectedFiles.Contains(argument.Path, StringComparer.OrdinalIgnoreCase))
                    _selectedFiles.Add(argument.Path);
                FilesModeRadio.IsChecked = true;
                RefreshFilesCount();
            }
            else
            {
                FolderBox.Text = argument.Path;
                FolderModeRadio.IsChecked = true;
            }
        }
    }

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            BrowseFolder_Click(sender, e);
        }
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            Start_Click(sender, e);
        }
        else if (e.Key == Key.F1)
        {
            e.Handled = true;
            AppDialog.Show(this, LocalizationService.T("app.shortcuts"),
                LocalizationService.T("app.brand"),
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private static List<SizePreset> BuildPresets() => new()
    {
        new SizePreset("hd", "HD 1280×720", 1280, 720),
        new SizePreset("full_hd", "Full HD 1920×1080", 1920, 1080),
        new SizePreset("wfhd", "WFHD 2560×1080", 2560, 1080),
        new SizePreset("qhd", "2K / QHD 2560×1440", 2560, 1440),
        new SizePreset("uwqhd", "UWQHD 3440×1440", 3440, 1440),
        new SizePreset("4k", "4K 3840×2160", 3840, 2160),
        new SizePreset("8k", "8K 7680×4320", 7680, 4320),
        new SizePreset("custom", "", null, null),
    };

    private static List<FormatOption> BuildFormats() => new()
    {
        new FormatOption("keep", ""),
        new FormatOption("jpg", "JPG"),
        new FormatOption("png", "PNG"),
        new FormatOption("webp", "WEBP"),
        new FormatOption("bmp", "BMP"),
        new FormatOption("tiff", "TIFF"),
    };

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        // IMG-03: a killed or crashed run skips the per-run %TEMP% cleanup, so
        // its walllift_ai_* folders and result PNGs pile up. Sweep the stale
        // ones (older than an hour) in the background; a parallel WallLift
        // instance keeps its fresh temp entries untouched.
        _ = Task.Run(() => ImageProcessor.SweepStaleTempFiles(TimeSpan.FromHours(1)));

        _initializing = true;

        VersionText.Text = "v" + UpdateChecker.CurrentVersion;

        var languages = LocalizationService.ListLanguages();
        if (languages.Count == 0)
            languages.Add(new LanguageOption { Code = "en", Name = "English" });
        LanguageCombo.ItemsSource = languages;
        LanguageCombo.SelectedItem =
            languages.FirstOrDefault(x => string.Equals(x.Code, _settings.Language, StringComparison.OrdinalIgnoreCase))
            ?? languages[0];

        PresetCombo.ItemsSource = _presets;
        FormatCombo.ItemsSource = _formats;

        WidthBox.Text = _settings.MinWidth.ToString(CultureInfo.InvariantCulture);
        HeightBox.Text = _settings.MinHeight.ToString(CultureInfo.InvariantCulture);
        QualityBox.Text = _settings.JpegQuality.ToString(CultureInfo.InvariantCulture);
        OutputFolderBox.Text = _settings.OutputFolderName;
        FolderBox.Text = _settings.LastFolder;

        KeepOriginalCheck.IsChecked = _settings.KeepOriginalIfNoResize;
        OverwriteCheck.IsChecked = _settings.OverwriteFiles;
        AdvancedMonitoringCheck.IsChecked = _settings.AdvancedMonitoring;
        SaveSettingsCheck.IsChecked = _settings.SaveSettings;

        FolderModeRadio.IsChecked = _settings.SourceMode != "files";
        FilesModeRadio.IsChecked = _settings.SourceMode == "files";
        UpdateSourcePanels();

        var preset = _presets.FirstOrDefault(p => p.Id == _settings.SizePresetId) ??
                     _presets.First(p => p.Id == "custom");
        PresetCombo.SelectedItem = preset;

        var format = _formats.FirstOrDefault(f => f.Id == _settings.OutputFormat) ??
                     _formats.First(f => f.Id == "jpg");
        FormatCombo.SelectedItem = format;

        var workerValues = new List<string> { "1", "2", "3", "4", "6", "8", "12", "16" };
        var worker = _settings.MaxWorkers.ToString(CultureInfo.InvariantCulture);
        if (!workerValues.Contains(worker)) workerValues.Add(worker);
        WorkersCombo.ItemsSource = workerValues;
        WorkersCombo.SelectedItem = worker;

        if (_settings.UseAi) AiModeRadio.IsChecked = true;
        else if (!_settings.UseThreads) NormalModeRadio.IsChecked = true;
        else ThreadsModeRadio.IsChecked = true;

        UpdateQualityState();
        UpdateModeState(applyDefaults: false);
        RefreshFilesCount();
        UpdateMaximizeUi();

        RestoreWindowPlacement();
        ApplyWorkAreaLimits();

        _initializing = false;
        UpdateContentWidth();
        UpdateResponsiveLayout();

        // A11Y-02: activation used to leave focus on the language combo in the
        // title bar, so the first Tab walked Design -> Update -> Min -> Max ->
        // Close before reaching any content. Start in the source path instead:
        // Tab continues into the content, Shift+Tab walks back to Close, F1
        // still opens the shortcut list.
        FolderBox?.Focus();

        // FUN-28: now that the saved folder/mode are in place, apply the
        // activation arguments that arrived before Loaded.
        if (_pendingExternalArguments is { } pending)
        {
            _pendingExternalArguments = null;
            ApplyArgumentsCore(pending);
        }
    }

    private void UpdateContentWidth()
    {
        if (MainContentGrid is null) return;
        var available = ActualWidth - 24;
        // Never force the content wider than the viewport: the ScrollViewer
        // (VIS-13) must not need a horizontal scrollbar on small screens.
        // VIS-27: Math.Min can never produce a negative width (the old
        // Math.Clamp form could, in theory, on a degenerate viewport).
        MainContentGrid.Width = Math.Max(0, Math.Min(available, 1540));
    }

    private void UpdateResponsiveLayout()
    {
        if (!IsLoaded || AiInlinePanel is null || AiInlineCard is null || AiSettingsButton is null) return;

        // Enough room for the normal settings plus the full AI section below.
        var inline = ActualWidth >= 1200 && ActualHeight >= 880;
        if (inline == _inlineAiLayout) return;

        if (_inlineAiLayout && !inline)
            AiInlinePanel.ApplyTo(_settings);

        _inlineAiLayout = inline;
        AiInlineCard.Visibility = inline ? Visibility.Visible : Visibility.Collapsed;
        AiSettingsButton.Visibility = inline ? Visibility.Collapsed : Visibility.Visible;

        if (inline)
        {
            AiInlinePanel.IsInline = true;
            AiInlinePanel.LoadSettings(_settings);
        }
    }

    private void RestoreWindowPlacement()
    {
        var width = Math.Max(MinWidth, _settings.WindowWidth);
        var height = Math.Max(MinHeight, _settings.WindowHeight);
        Width = Math.Min(width, Math.Max(MinWidth, SystemParameters.VirtualScreenWidth));
        Height = Math.Min(height, Math.Max(MinHeight, SystemParameters.VirtualScreenHeight));
        if (double.IsFinite(_settings.WindowLeft) && double.IsFinite(_settings.WindowTop))
        {
            var left = Math.Clamp(_settings.WindowLeft, SystemParameters.VirtualScreenLeft,
                SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 120);
            var top = Math.Clamp(_settings.WindowTop, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 80);
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = left;
            Top = top;
        }

        if (_settings.WindowMaximized)
            WindowState = WindowState.Maximized;
    }

    // Keep the window usable on small/hi-DPI screens: the minimum size never
    // exceeds the work area of the current monitor, and the saved size and
    // position are clamped into it (1366×768 @ 150% case, VIS-13).
    private const double DesignMinWidth = 920;
    private const double DesignMinHeight = 580;

    /// <summary>
    /// Pure clamp math for <see cref="ApplyWorkAreaLimits"/> so it can be unit
    /// tested without a window handle.
    /// </summary>
    internal static (double MinWidth, double MinHeight, double Width, double Height, double Left, double Top)
        ClampToWorkArea(double workLeft, double workTop, double workWidth, double workHeight,
            double minWidth, double minHeight, double width, double height, double left, double top)
    {
        if (workWidth <= 0 || workHeight <= 0)
            return (minWidth, minHeight, width, height, left, top);

        var newMinWidth = Math.Min(minWidth, Math.Min(DesignMinWidth, Math.Max(640, workWidth)));
        var newMinHeight = Math.Min(minHeight, Math.Min(DesignMinHeight, Math.Max(400, workHeight)));
        newMinWidth = Math.Min(newMinWidth, workWidth);
        newMinHeight = Math.Min(newMinHeight, workHeight);

        if (width > workWidth) width = Math.Max(newMinWidth, workWidth);
        if (height > workHeight) height = Math.Max(newMinHeight, workHeight);

        var maxLeft = workLeft + workWidth - Math.Min(width, workWidth);
        var maxTop = workTop + workHeight - Math.Min(height, workHeight);
        left = Math.Clamp(left, workLeft, Math.Max(workLeft, maxLeft));
        top = Math.Clamp(top, workTop, Math.Max(workTop, maxTop));

        return (newMinWidth, newMinHeight, width, height, left, top);
    }

    /// <summary>Monitor the limits were last computed for (VIS-17).</summary>
    private IntPtr _limitsMonitor;

    private void ApplyWorkAreaLimits(bool force = false)
    {
        try
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero) return;

            // The same monitor with the same DPI needs no re-clamp; without
            // this guard LocationChanged would loop on our own Left/Top write.
            var monitor = WindowPlacement.GetMonitorForWindow(handle);
            if (!force && monitor != IntPtr.Zero && monitor == _limitsMonitor) return;

            var work = WindowPlacement.GetWorkAreaDip(handle);
            if (work.Width <= 0 || work.Height <= 0) return;

            var (minW, minH, w, h, l, t) = ClampToWorkArea(
                work.Left, work.Top, work.Width, work.Height,
                MinWidth, MinHeight, Width, Height, Left, Top);

            MinWidth = minW;
            MinHeight = minH;

            if (WindowState == WindowState.Normal)
            {
                Width = w;
                Height = h;
                Left = l;
                Top = t;
            }

            _limitsMonitor = monitor;
        }
        catch (Exception ex)
        {
            LogService.Error("Failed to apply work-area limits", ex);
        }
    }

    private void LanguageCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_initializing || LanguageCombo.SelectedItem is not LanguageOption option) return;

        _settings.Language = option.Code;
        LocalizationService.Load(option.Code);
        foreach (var preset in _presets) preset.RefreshLabel();
        foreach (var format in _formats) format.RefreshLabel();
        RefreshFilesCount();
        UpdateMaximizeUi();

        try
        {
            SettingsStorage.SetValue("language", option.Code);
        }
        catch (Exception ex)
        {
            LogService.Error("Failed to save the selected language", ex);
        }
    }

    private void SourceMode_Changed(object sender, RoutedEventArgs e)
    {
        if (FolderPanel is null || FilesPanel is null) return;
        UpdateSourcePanels();
        if (!_initializing)
            _settings.SourceMode = FilesModeRadio.IsChecked == true ? "files" : "folder";
    }

    private void UpdateSourcePanels()
    {
        var isFolder = FolderModeRadio.IsChecked != false;
        FolderPanel.Visibility = isFolder ? Visibility.Visible : Visibility.Collapsed;
        FilesPanel.Visibility = isFolder ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RefreshFilesCount()
    {
        // LOC-10/FUN-06: real Russian pluralization (1 файл / 2 файла /
        // 5 файлов) instead of one count-neutral string.
        SelectedFilesCount.Text = _selectedFiles.Count == 0
            ? LocalizationService.T("settings.folder.no_files")
            : LocalizationService.Plural(_selectedFiles.Count,
                "settings.folder.files_one",
                "settings.folder.files_few",
                "settings.folder.files_many");
    }

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = LocalizationService.T("settings.dialog.choose_folder"),
            Multiselect = false,
        };
        if (dialog.ShowDialog(this) == true)
            FolderBox.Text = dialog.FolderName;
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var path = FolderBox.Text.Trim();
        if (!Directory.Exists(path))
        {
            AppDialog.Show(this, LocalizationService.T("settings.dialog.folder_not_found"),
                LocalizationService.T("common.error"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            LogService.Error("Failed to open source folder", ex);
            AppDialog.Show(this, LocalizationService.T("settings.dialog.open_folder_error",
                    ("error", ErrorLocalizer.Describe(ex))),
                LocalizationService.T("common.error"), MessageBoxButton.OK, MessageBoxImage.Error,
                ErrorLocalizer.TechnicalDetails(ex));
        }
    }

    private void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = LocalizationService.T("settings.dialog.choose_files"),
            Multiselect = true,
            Filter = $"{LocalizationService.T("settings.dialog.image_files")}|*.jpg;*.jpeg;*.png;*.webp;*.bmp;*.tif;*.tiff|" +
                     $"{LocalizationService.T("settings.dialog.all_files")}|*.*",
        };
        if (dialog.ShowDialog(this) != true) return;

        foreach (var file in dialog.FileNames)
        {
            if (!_selectedFiles.Contains(file, StringComparer.OrdinalIgnoreCase))
                _selectedFiles.Add(file);
        }
        RefreshFilesCount();
    }

    private void ClearFiles_Click(object sender, RoutedEventArgs e)
    {
        _selectedFiles.Clear();
        RefreshFilesCount();
    }

    private void PresetCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_initializing || _suppressPresetChange || PresetCombo.SelectedItem is not SizePreset preset) return;

        _settings.SizePresetId = preset.Id;
        if (preset.Width.HasValue && preset.Height.HasValue)
        {
            _suppressPresetChange = true;
            WidthBox.Text = preset.Width.Value.ToString(CultureInfo.InvariantCulture);
            HeightBox.Text = preset.Height.Value.ToString(CultureInfo.InvariantCulture);
            _suppressPresetChange = false;
        }
    }

    private void SizeBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (_initializing || _suppressPresetChange) return;

        var selected = PresetCombo.SelectedItem as SizePreset;
        if (selected is not null && !selected.IsCustom &&
            int.TryParse(WidthBox.Text.Trim(), out var w) &&
            int.TryParse(HeightBox.Text.Trim(), out var h) &&
            selected.Width == w && selected.Height == h)
            return;

        var custom = _presets.First(p => p.Id == "custom");
        if (!ReferenceEquals(PresetCombo.SelectedItem, custom))
        {
            _suppressPresetChange = true;
            PresetCombo.SelectedItem = custom;
            _suppressPresetChange = false;
        }
        _settings.SizePresetId = "custom";
    }

    private void FormatCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (FormatCombo.SelectedItem is not FormatOption option) return;
        _settings.OutputFormat = option.Id;
        UpdateQualityState();
    }

    private void UpdateQualityState()
    {
        if (QualityBox is null) return;
        var format = (FormatCombo.SelectedItem as FormatOption)?.Id ?? "jpg";
        var usesQuality = format is "jpg" or "webp" or "keep";
        QualityBox.IsEnabled = usesQuality;
        if (QualityNote is not null)
            QualityNote.Opacity = usesQuality ? 1.0 : 0.6;
    }

    private void DefaultFolder_Click(object sender, RoutedEventArgs e)
    {
        OutputFolderBox.Text = "WallLift_result";
    }

    private void Mode_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        UpdateModeState(applyDefaults: true);
    }

    private void UpdateModeState(bool applyDefaults)
    {
        if (WorkersCombo is null) return;
        var ai = AiModeRadio.IsChecked == true;
        var threads = ThreadsModeRadio.IsChecked == true && !ai;
        WorkersCombo.IsEnabled = ai || threads;

        if (!applyDefaults) return;
        if (!ai && !threads)
        {
            WorkersCombo.SelectedItem = "1";
        }
        else if (threads && WorkersCombo.SelectedItem is not null &&
                 WorkersCombo.SelectedItem.ToString() == "1")
        {
            WorkersCombo.SelectedItem = "4";
        }
    }

    private void AiSettings_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new AiSettingsWindow(_settings.Clone())
        {
            Owner = this,
        };
        if (dialog.ShowDialog() == true)
        {
            ApplyAiSettings(dialog.Result);
            SaveSettingsToDisk();
        }
    }

    private void ApplyAiSettings(AppSettings source)
    {
        _settings.AiModel = source.AiModel;
        _settings.AiScale = source.AiScale;
        _settings.AiGpuId = source.AiGpuId;
        _settings.AiTileSize = source.AiTileSize;
        _settings.AiThreadConfig = source.AiThreadConfig;
        _settings.AiCooldownSeconds = source.AiCooldownSeconds;
        _settings.AiExePath = source.AiExePath;
        _settings.AutoStyleAnalysis = source.AutoStyleAnalysis;
    }

    private void Design_Click(object sender, RoutedEventArgs e)
    {
        LogService.Info("Design dialog requested");
        try
        {
            var dialog = new DesignWindow(_settings.AppearanceMode)
            {
                Owner = this,
            };
            var result = dialog.ShowDialog();
            LogService.Info("Design dialog result=" + result);
            if (result == true)
            {
                _settings.AppearanceMode = dialog.SelectedMode;
                try { SettingsStorage.SetValue("appearance_mode", _settings.AppearanceMode); }
                catch (Exception ex) { LogService.Error("Failed to save appearance mode", ex); }
            }
        }
        catch (Exception ex)
        {
            LogService.Error("Design dialog failed", ex);
            AppDialog.Show(this, ErrorLocalizer.Describe(ex), LocalizationService.T("common.error"),
                MessageBoxButton.OK, MessageBoxImage.Error, ErrorLocalizer.TechnicalDetails(ex));
        }
    }

    private void Update_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new UpdateWindow
        {
            Owner = this,
        };
        dialog.ShowDialog();
    }

    private void OpenSettingsFolder_Click(object sender, RoutedEventArgs e)
    {
        SettingsStorage.OpenFolder();
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        var result = AppDialog.Show(this,
            LocalizationService.T("settings.dialog.reset_message"),
            LocalizationService.T("settings.dialog.reset_title"),
            MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (result != MessageBoxResult.Yes) return;

        _initializing = true;
        WidthBox.Text = "2560";
        HeightBox.Text = "1080";
        QualityBox.Text = "100";
        OutputFolderBox.Text = "WallLift_result";
        KeepOriginalCheck.IsChecked = true;
        OverwriteCheck.IsChecked = false;
        AdvancedMonitoringCheck.IsChecked = true;
        SaveSettingsCheck.IsChecked = true;
        ThreadsModeRadio.IsChecked = true;
        NormalModeRadio.IsChecked = false;
        AiModeRadio.IsChecked = false;
        WorkersCombo.SelectedItem = "4";
        PresetCombo.SelectedItem = _presets.First(p => p.Id == "wfhd");
        FormatCombo.SelectedItem = _formats.First(f => f.Id == "jpg");
        _settings.SizePresetId = "wfhd";
        _settings.OutputFormat = "jpg";
        _initializing = false;

        UpdateQualityState();
        UpdateModeState(applyDefaults: false);
        SaveSettingsToDisk();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        UpdateMaximizeUi();
        UpdateResponsiveLayout();
    }

    private void UpdateMaximizeUi()
    {
        if (MaximizeIcon is null || MaximizeButton is null) return;
        var maximized = WindowState == WindowState.Maximized;
        MaximizeIcon.Kind = maximized
            ? MaterialDesignThemes.Wpf.PackIconKind.WindowRestore
            : MaterialDesignThemes.Wpf.PackIconKind.WindowMaximize;
        var text = LocalizationService.T(maximized ? "titlebar.restore" : "titlebar.maximize");
        MaximizeButton.ToolTip = text;
        AutomationProperties.SetName(MaximizeButton, text);
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        // FUN-24: claim the busy flag before the first await — a double
        // click or a second Ctrl+Enter used to reach the preflight of a
        // second run while the first was still awaiting, producing two
        // ProgressWindows writing into the same folder.
        if (_busy) return;

        // REG-11: the inline AI panel may be mid-verify/mid-download (the
        // keyboard shortcut reaches here even with the button disabled).
        if (AiInlinePanel is { IsBusy: true }) return;

        _busy = true;
        if (StartButton is not null) StartButton.IsEnabled = false;

        bool started;
        try
        {
            started = await StartProcessingAsync();
        }
        catch (Exception ex)
        {
            // Safety net: StartProcessingAsync reports its own failures, but
            // an unexpected one must not leave the button disabled forever.
            started = false;
            LogService.Error("Unexpected start failure", ex);
            AppDialog.Show(this, LocalizationService.T("settings.dialog.start_failed",
                    ("error", ErrorLocalizer.Describe(ex))),
                LocalizationService.T("common.error"), MessageBoxButton.OK, MessageBoxImage.Error,
                ErrorLocalizer.TechnicalDetails(ex));
        }

        if (!started)
        {
            _busy = false;
            if (StartButton is not null) StartButton.IsEnabled = true;
        }
    }

    /// <summary>
    /// Start preflight and window hand-off. Returns true once the progress
    /// window owns the run; every validation failure returns false so the
    /// caller can release the busy flag (FUN-24).
    /// </summary>
    private async Task<bool> StartProcessingAsync()
    {
        if (!TryCollectSettings(showErrors: true, out var settings)) return false;

        var isFiles = FilesModeRadio.IsChecked == true;
        var selectedFiles = isFiles ? _selectedFiles.ToList() : new List<string>();
        var sourceFolder = FolderBox.Text.Trim();

        if (isFiles)
        {
            selectedFiles = selectedFiles.Where(File.Exists).ToList();
            if (selectedFiles.Count == 0)
            {
                AppDialog.Show(this, LocalizationService.T("settings.dialog.select_files"),
                    LocalizationService.T("common.error"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
        }
        else
        {
            if (!Directory.Exists(sourceFolder))
            {
                AppDialog.Show(this, LocalizationService.T("settings.dialog.select_valid_folder"),
                    LocalizationService.T("common.error"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            var hasImages = await Task.Run(() =>
                Directory.EnumerateFiles(sourceFolder)
                    .Any(path => SupportedExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)));
            if (!hasImages)
            {
                AppDialog.Show(this, LocalizationService.T("settings.dialog.select_valid_folder"),
                    LocalizationService.T("common.error"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
        }

        settings.OutputFolderName = settings.OutputFolderName.Trim();
        if (!IsValidFolderName(settings.OutputFolderName))
        {
            AppDialog.Show(this, LocalizationService.T("settings.dialog.invalid_output"),
                LocalizationService.T("common.error"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        var folderNames = isFiles
            ? selectedFiles.Select(Path.GetDirectoryName).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            : new List<string?> { sourceFolder };

        string baseDir;
        if (folderNames.Count == 1)
        {
            baseDir = folderNames[0]!;
        }
        else
        {
            var dialog = new OpenFolderDialog
            {
                Title = LocalizationService.T("settings.dialog.choose_output_folder"),
                Multiselect = false,
            };
            if (dialog.ShowDialog(this) != true) return false;
            baseDir = dialog.FolderName;
        }

        settings.OutputBaseDir = baseDir;
        var resultDir = Path.Combine(baseDir, settings.OutputFolderName);

        if (isFiles)
        {
            var sourceDirs = folderNames.Where(x => x is not null)
                .Select(x => Path.GetFullPath(x!)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (sourceDirs.Contains(Path.GetFullPath(resultDir)))
            {
                AppDialog.Show(this, LocalizationService.T("settings.dialog.output_equals_source"),
                    LocalizationService.T("common.error"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
        }

        // Overwrite confirmation.
        if (settings.OverwriteFiles && Directory.Exists(resultDir))
        {
            var hasFiles = Directory.EnumerateFiles(resultDir).Any();
            if (hasFiles)
            {
                var answer = AppDialog.Show(this,
                    LocalizationService.T("settings.dialog.overwrite_message", ("path", resultDir)),
                    LocalizationService.T("settings.dialog.overwrite_title"),
                    MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (answer != MessageBoxResult.Yes) return false;
            }
        }

        // Preflight: directory, write access, free space.
        try
        {
            Directory.CreateDirectory(resultDir);
            var probe = Path.Combine(resultDir, ".walllift_write_test");
            await File.WriteAllTextAsync(probe, "");
            File.Delete(probe);
        }
        catch (Exception ex)
        {
            LogService.Error("Output folder is not writable", ex);
            AppDialog.Show(this, LocalizationService.T("settings.dialog.no_write",
                    ("path", resultDir), ("error", ErrorLocalizer.Describe(ex))),
                LocalizationService.T("common.error"), MessageBoxButton.OK, MessageBoxImage.Error,
                ErrorLocalizer.TechnicalDetails(ex));
            return false;
        }

        try
        {
            var inputFiles = await Task.Run(() =>
            {
                if (isFiles) return selectedFiles;
                return Directory.EnumerateFiles(sourceFolder)
                    .Where(path => SupportedExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
                    .ToList();
            });

            // IMG-08: read every header once — the estimate must be based on
            // the pixels that will be written, not on the compressed source
            // bytes (a small JPEG can decode into a PNG several times larger).
            long maxSingleBytes = 0;
            long maxSinglePixels = 0;
            var estimateInputs = new List<ImageProcessor.EstimateInput>();
            foreach (var file in inputFiles)
            {
                try
                {
                    var length = new FileInfo(file).Length;
                    if (length > maxSingleBytes) maxSingleBytes = length;

                    var size = ImageProcessor.TryReadImageSize(file);
                    var pixels = size is { } s ? (long)s.Width * s.Height : 0;
                    if (pixels > maxSinglePixels) maxSinglePixels = pixels;

                    estimateInputs.Add(new ImageProcessor.EstimateInput(
                        file, length, size?.Width ?? 0, size?.Height ?? 0));
                }
                catch (Exception ex)
                {
                    LogService.Warning($"Cannot measure {file} for the free space check: {ex.Message}");
                }
            }

            // REL-17: estimate the output (format/scale) and the AI temp
            // volume, and check both the result and the %TEMP% drives.
            var outputNeeded = ImageProcessor.EstimateOutputBytesFromPixels(
                estimateInputs, settings.OutputFormat, settings.MinWidth, settings.MinHeight);
            if (!HasFreeSpace(resultDir, outputNeeded, out var outputDetail))
            {
                AppDialog.Show(this,
                    LocalizationService.T("settings.dialog.low_disk"),
                    LocalizationService.T("common.error"),
                    MessageBoxButton.OK, MessageBoxImage.Warning,
                    LocalizationService.T("settings.dialog.low_disk_details", ("info", outputDetail)));
                return false;
            }

            if (settings.UseAi)
            {
                var aiScale = Math.Max(1, settings.AiScale);
                // IMG-08: the AI temp stage writes decoded PNGs — bound it by
                // pixels; fall back to the legacy byte-based figure when no
                // header could be read at all.
                var tempNeeded = maxSinglePixels > 0
                    ? ImageProcessor.EstimateAiTempBytesFromPixels(
                        maxSinglePixels, aiScale, settings.MaxWorkers)
                    : ImageProcessor.EstimateAiTempBytes(maxSingleBytes, aiScale, settings.MaxWorkers);
                if (!HasFreeSpace(Path.GetTempPath(), tempNeeded, out var tempDetail))
                {
                    AppDialog.Show(this,
                        LocalizationService.T("settings.dialog.low_disk_ai"),
                        LocalizationService.T("common.error"),
                        MessageBoxButton.OK, MessageBoxImage.Warning,
                        LocalizationService.T("settings.dialog.low_disk_details", ("info", tempDetail)));
                    return false;
                }
            }
        }
        catch (Exception ex)
        {
            LogService.Error("Free space check failed", ex);
        }

        // IMG-04: a typo'd min_width (e.g. 25600) projects every file far
        // past the 200 MP guard, so the batch would fail file by file with
        // "too_large" instead of one dialog here.
        try
        {
            var sampleFiles = isFiles
                ? selectedFiles
                : Directory.EnumerateFiles(sourceFolder)
                    .Where(path => SupportedExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
                    .ToList();
            var oversized = FindOversizedTarget(sampleFiles, settings.MinWidth, settings.MinHeight);
            if (oversized is { } target)
            {
                AppDialog.Show(this, LocalizationService.T("settings.dialog.target_too_large",
                        ("width", target.Width), ("height", target.Height)),
                    LocalizationService.T("common.error"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
        }
        catch (Exception ex)
        {
            // A failed projection must not block the start — the per-file
            // MaxPixels guard still applies inside the run.
            LogService.Error("Target size preflight failed", ex);
        }

        // AI preflight.
        if (settings.UseAi)
        {
            if (string.IsNullOrWhiteSpace(settings.AiExePath) && File.Exists(AiAssetsService.RealEsrganExe))
                settings.AiExePath = AiAssetsService.RealEsrganExe;

            var exeOk = !string.IsNullOrWhiteSpace(settings.AiExePath) && File.Exists(settings.AiExePath);
            // AI-01: verify the model that is actually selected, not only the
            // default one, so a missing anime/video model fails before start.
            var modelsOk = exeOk && AiAssetsService.HasModelsFor(
                settings.AiExePath, settings.AiModel, settings.AiScale);
            if (!exeOk || !modelsOk)
            {
                var reason = LocalizationService.T(
                    exeOk ? "settings.dialog.ai_model_missing" : "settings.dialog.ai_missing",
                    ("model", settings.AiModel));
                var answer = AppDialog.Show(this, reason,
                    LocalizationService.T("common.error"), MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (answer == MessageBoxResult.Yes)
                {
                    if (_inlineAiLayout)
                    {
                        AiInlinePanel.LoadSettings(_settings);
                        AiInlinePanel.Focus();
                    }
                    else
                    {
                        var dialog = new AiSettingsWindow(_settings.Clone()) { Owner = this };
                        if (dialog.ShowDialog() == true)
                        {
                            ApplyAiSettings(dialog.Result);
                            SaveSettingsToDisk();
                        }
                    }
                }
                return false;
            }
        }

        // REG-07: a failing settings write must show the localized
        // save-warning (like SaveSettingsToDisk) and abort the start cleanly
        // instead of reaching DispatcherUnhandledException.
        try
        {
            if (settings.SaveSettings)
            {
                _settings.OutputBaseDir = settings.OutputBaseDir;
                SettingsStorage.SaveSettings(settings, saveProcessing: true);
            }
            else
            {
                SettingsStorage.SaveSettings(settings, saveProcessing: false);
            }
        }
        catch (Exception ex)
        {
            LogService.Error("Failed to save settings before start", ex);
            AppDialog.Show(this, LocalizationService.T("settings.dialog.save_warning_message",
                    ("error", ErrorLocalizer.Describe(ex))),
                LocalizationService.T("settings.dialog.save_warning"), MessageBoxButton.OK, MessageBoxImage.Error,
                ErrorLocalizer.TechnicalDetails(ex));
            return false;
        }

        try
        {
            var progress = new ProgressWindow(settings, selectedFiles, isFiles ? (folderNames[0] ?? "") : sourceFolder);
            _progressWindow = progress;
            progress.Closed += ProgressWindow_Closed;
            // REL-14: show the progress window *before* hiding this one, so a
            // failing Show() can never leave the app invisible.
            progress.Show();
            Hide();
            return true;
        }
        catch (Exception ex)
        {
            _progressWindow = null;
            LogService.Error("Failed to start processing", ex);
            // REL-14: make sure the main window is visible again even when the
            // failure happened after Hide().
            if (!IsVisible)
            {
                Show();
                Activate();
            }
            AppDialog.Show(this, LocalizationService.T("settings.dialog.start_failed",
                    ("error", ErrorLocalizer.Describe(ex))),
                LocalizationService.T("common.error"), MessageBoxButton.OK, MessageBoxImage.Error,
                ErrorLocalizer.TechnicalDetails(ex));
            return false;
        }
    }

    private void ProgressWindow_Closed(object? sender, EventArgs e)
    {
        _progressWindow = null;
        _busy = false;
        if (StartButton is not null) StartButton.IsEnabled = true;
        Show();
        Activate();
    }

    private static bool IsValidFolderName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or "..") return false;
        return name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
    }

    /// <summary>
    /// IMG-04: projects the target size for the first files of the batch and
    /// returns the first one that would exceed the pixel budget. A single
    /// typo in min_width otherwise passes the LoadSettings sanity check (it
    /// only validates min_width×min_height ≤ MaxPixels in isolation) and then
    /// fails *every* file of the run with processor.error.too_large.
    /// Sample-only by design: for folder mode with thousands of files the
    /// per-file guard still applies, this just fails fast for the common case.
    /// </summary>
    internal static (int Width, int Height)? FindOversizedTarget(
        IEnumerable<string> files, int minWidth, int minHeight, int sampleSize = 2)
    {
        foreach (var file in files.Take(sampleSize))
        {
            try
            {
                var size = ImageProcessor.TryReadImageSize(file);
                if (size is null) continue;

                var target = ImageProcessor.CalculateNewSize(
                    size.Value.Width, size.Value.Height, minWidth, minHeight);
                if ((long)target.Width * target.Height > ImageProcessor.MaxPixels)
                    return target;
            }
            catch (Exception ex)
            {
                LogService.Warning($"IMG-04: cannot project the target size of {file}: {ex.Message}");
            }
        }

        return null;
    }

    /// <summary>
    /// Checks one location against a requirement (REL-17). The path may be on
    /// a different drive than the source (e.g. %TEMP% on C:), so every
    /// location is verified separately.
    /// </summary>
    internal static bool HasFreeSpace(string directory, long requiredBytes, out string detail)
    {
        detail = "";
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(directory));
            if (string.IsNullOrEmpty(root)) return true;

            var drive = new DriveInfo(root);
            const long safetyMargin = 50L * 1024 * 1024;
            var available = drive.AvailableFreeSpace;
            // REL-18: saturating add. Estimate*Bytes returns long.MaxValue on
            // overflow, and a wrapped negative requirement would pass the
            // "available >= required" check by accident.
            var required = requiredBytes >= long.MaxValue - safetyMargin
                ? long.MaxValue
                : requiredBytes + safetyMargin;
            detail = LocalizationService.T("settings.dialog.low_disk_stats",
                ("path", root),
                ("required", MegabytesNumber(required)),
                ("available", MegabytesNumber(available)));
            return available >= required;
        }
        catch (Exception ex)
        {
            // A failed free-space probe must not block the start.
            LogService.Error("Free space check failed", ex);
            return true;
        }
    }

    /// <summary>
    /// LOC-11: digits only. The unit belongs to the localized template
    /// (<c>Required: {required} MB</c>), so appending it here produced
    /// "Required: 5120 MB MB" / "Требуется: 5120 МБ МБ" in both locales.
    /// </summary>
    private static string MegabytesNumber(long bytes)
        => (bytes / (1024.0 * 1024)).ToString("0", CultureInfo.InvariantCulture);

    private bool TryCollectSettings(bool showErrors, out AppSettings settings)
    {
        if (_inlineAiLayout)
            AiInlinePanel.ApplyTo(_settings);

        settings = _settings;
        var errors = new List<string>();

        var width = _settings.MinWidth;
        if (!int.TryParse(WidthBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out width) || width < 1)
        {
            errors.Add(LocalizationService.T("settings.dialog.positive_size"));
            width = _settings.MinWidth;
        }

        var height = _settings.MinHeight;
        if (!int.TryParse(HeightBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out height) || height < 1)
        {
            errors.Add(LocalizationService.T("settings.dialog.positive_size"));
            height = _settings.MinHeight;
        }

        var quality = _settings.JpegQuality;
        if (!int.TryParse(QualityBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out quality) || quality is < 1 or > 100)
        {
            errors.Add(LocalizationService.T("settings.dialog.quality_range"));
            quality = _settings.JpegQuality;
        }

        var workers = _settings.MaxWorkers;
        if (!int.TryParse(WorkersCombo.SelectedItem?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out workers) || workers < 1)
        {
            errors.Add(LocalizationService.T("settings.dialog.workers_positive"));
            workers = _settings.MaxWorkers;
        }

        if (errors.Count > 0 && showErrors)
        {
            AppDialog.Show(this, string.Join(Environment.NewLine, errors.Distinct()),
                LocalizationService.T("common.error"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        settings.MinWidth = width;
        settings.MinHeight = height;
        settings.JpegQuality = quality;
        settings.OutputFormat = (FormatCombo.SelectedItem as FormatOption)?.Id ?? "jpg";
        settings.OutputFolderName = OutputFolderBox.Text.Trim();
        settings.KeepOriginalIfNoResize = KeepOriginalCheck.IsChecked == true;
        settings.OverwriteFiles = OverwriteCheck.IsChecked == true;
        settings.AdvancedMonitoring = AdvancedMonitoringCheck.IsChecked == true;
        settings.SaveSettings = SaveSettingsCheck.IsChecked == true;
        settings.UseAi = AiModeRadio.IsChecked == true;
        settings.UseThreads = ThreadsModeRadio.IsChecked == true && !settings.UseAi;
        settings.MaxWorkers = settings.UseAi
            ? workers
            : (settings.UseThreads ? workers : 1);
        settings.Language = LocalizationService.Instance.CurrentLanguage;
        settings.SourceMode = FilesModeRadio.IsChecked == true ? "files" : "folder";
        settings.SizePresetId = (PresetCombo.SelectedItem as SizePreset)?.Id ?? "custom";
        settings.LastFolder = FolderBox.Text.Trim();
        settings.OutputBaseDir = null;
        return true;
    }

    private void SaveSettingsToDisk()
    {
        if (!TryCollectSettings(showErrors: false, out var settings)) return;
        try
        {
            SettingsStorage.SaveSettings(settings, saveProcessing: settings.SaveSettings);
        }
        catch (Exception ex)
        {
            LogService.Error("Failed to save settings", ex);
            AppDialog.Show(this, LocalizationService.T("settings.dialog.save_warning_message",
                    ("error", ErrorLocalizer.Describe(ex))),
                LocalizationService.T("settings.dialog.save_warning"), MessageBoxButton.OK, MessageBoxImage.Error,
                ErrorLocalizer.TechnicalDetails(ex));
        }
    }

    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        try
        {
            var bounds = WindowState == WindowState.Normal
                ? new Rect(Left, Top, ActualWidth, ActualHeight)
                : RestoreBounds;
            if (bounds.Width > 0 && bounds.Height > 0)
            {
                _settings.WindowLeft = bounds.Left;
                _settings.WindowTop = bounds.Top;
                _settings.WindowWidth = bounds.Width;
                _settings.WindowHeight = bounds.Height;
            }
            _settings.WindowMaximized = WindowState == WindowState.Maximized;

            // Collect may fail on invalid fields; still persist program settings
            // (window placement, language, theme) — never lose them on close.
            TryCollectSettings(showErrors: false, out var settings);
            SettingsStorage.SaveSettings(settings, saveProcessing: settings.SaveSettings);
        }
        catch (Exception ex)
        {
            LogService.Error("Failed to save settings on close", ex);
            try
            {
                // Last resort: persist placement only.
                SettingsStorage.SaveSettings(_settings, saveProcessing: false);
            }
            catch (Exception saveEx)
            {
                LogService.Error("Failed to save window placement on close", saveEx);
            }
        }
    }
}
