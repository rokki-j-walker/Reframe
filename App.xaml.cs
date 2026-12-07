using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using WallLift.Models;
using WallLift.Services;
using WallLift.Views;

namespace WallLift;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;

    /// <summary>
    /// SEC-18: only the owner may call <c>ReleaseMutex</c> — a second
    /// instance holds the handle but never the ownership, and releasing
    /// anyway threw (and used to be swallowed by an empty catch).
    /// </summary>
    private bool _ownsSingleInstanceMutex;

    private CancellationTokenSource? _pipeCts;
    private AppSettings? _settings;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        ProcessErrorMode.SuppressDialogs();

        LogService.Init();
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            LogService.Error("Unhandled AppDomain exception", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            LogService.Error("Unobserved task exception", args.Exception);
            args.SetObserved();
        };

        // SEC-18: the claim (explicit DACL, reclaim of an unowned name and
        // the conflict log) lives in SingleInstanceService so it is covered
        // by SingleInstanceSquatTests instead of being an untested branch.
        _singleInstanceMutex = SingleInstanceService.ClaimInstanceMutex(
            SingleInstanceService.MutexName, out var createdNew);
        _ownsSingleInstanceMutex = createdNew;
        if (!createdNew)
        {
            // PERF-11: never block the dispatcher on the pipe connect. The
            // notification finishes in the background and the second instance
            // exits only afterwards, so the activation is not cut off either.
            var notify = Task.Run(() =>
                SingleInstanceService.NotifyExistingAsync(e.Args, CancellationToken.None));
            _ = notify.ContinueWith(task =>
            {
                if (task.IsFaulted)
                    LogService.Error("Single-instance notification failed", task.Exception);
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    // REL-28: a running instance that could not be reached is
                    // an expected race — tell the user instead of vanishing.
                    if (task.Status == TaskStatus.RanToCompletion && !task.Result)
                        ShowAlreadyRunningNotice();
                    Shutdown();
                }));
            }, TaskScheduler.Default);
            return;
        }

        // REL-28: start listening *before* the (potentially long) first-launch
        // dialog. A second instance connects within 2.5 s and used to give up
        // while this one was still asking for the language — the activation
        // and its arguments were silently lost.
        _pipeCts = new CancellationTokenSource();
        _ = SingleInstanceService.RunServerAsync(OnInstanceActivated, _pipeCts.Token);

        _settings = SettingsStorage.LoadSettings();
        var firstLaunch = !File.Exists(SettingsStorage.SettingsFile);
        if (firstLaunch)
        {
            var osLanguage = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            if (string.Equals(osLanguage, "ru", StringComparison.OrdinalIgnoreCase))
                _settings.Language = "ru";
        }

        LocalizationService.Load(_settings.Language);
        ThemeManager.Apply(_settings.AppearanceMode);

        // PERF-12: warm the GPU list (WMI) off the UI thread so the first
        // open of the AI settings never blocks on it.
        GpuService.Prefetch();

        if (firstLaunch)
        {
            var dialog = new FirstLaunchWindow();
            if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.SelectedLanguage))
            {
                _settings.Language = dialog.SelectedLanguage;
                LocalizationService.Load(_settings.Language);
            }
            try { SettingsStorage.SetValue("language", _settings.Language); }
            catch (Exception ex) { LogService.Error("Failed to save the first-launch language", ex); }
        }

        ThemeManager.ListenForSystemThemeChanges(() => _settings?.AppearanceMode ?? "System");

        var window = new MainWindow(_settings);
        MainWindow = window;
        window.Show();
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        _mainWindowReady = true;

        // FUN-29: the cold-started instance must honour its own command line.
        // Previously e.Args was only ever forwarded to a *running* instance
        // through the pipe, so `WallLift.exe "D:\Photos"` on a cold start was
        // silently ignored. Apply it before the pending pipe activation: that
        // one arrived later in time, so on a conflict the newer intent wins.
        if (e.Args.Length > 0)
            window.ApplyExternalArguments(e.Args);

        // REL-28: an activation that arrived while the window did not exist
        // yet (first-launch dialog) is applied now.
        if (_pendingActivation is { } pending)
        {
            _pendingActivation = null;
            window.ApplyExternalArguments(pending);
        }
    }

    /// <summary>Activation args received before the main window existed (REL-28).</summary>
    private string[]? _pendingActivation;

    /// <summary>True once the main window is shown — see REL-30.</summary>
    private bool _mainWindowReady;

    private void OnInstanceActivated(string[] args)
    {
        // REL-28: BeginInvoke never blocks the pipe listener, and the first
        // instance may still be inside the modal first-launch dialog.
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (MainWindow is MainWindow main)
                main.ApplyExternalArguments(args);
            else
                _pendingActivation = args;
        }));
    }

    private void ShowAlreadyRunningNotice()
    {
        try
        {
            // The second instance exits before localization is loaded — read
            // the language (read-only) so the notice is not a raw key.
            var settings = SettingsStorage.LoadSettings();
            LocalizationService.Load(settings.Language);
            MessageBox.Show(null,
                LocalizationService.T("app.already_running"),
                LocalizationService.T("app.brand"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            LogService.Warning("Failed to show the already-running notice: " + ex.Message);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _pipeCts?.Cancel();
        _pipeCts?.Dispose();
        if (_ownsSingleInstanceMutex)
        {
            try { _singleInstanceMutex?.ReleaseMutex(); }
            catch (Exception ex)
            {
                LogService.Warning("Failed to release the single-instance mutex: " + ex.Message);
            }
        }
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogService.Error("Unhandled UI exception", e.Exception);
        try
        {
            // LOC-03: the dialog gets a localized summary; the raw English
            // text stays in the details pane and in the log.
            AppDialog.Show(null,
                LocalizationService.T("app.unexpected_error",
                    ("error", ErrorLocalizer.Summary(e.Exception)),
                    ("log", LogService.LogDir)),
                LocalizationService.T("app.brand"),
                MessageBoxButton.OK,
                MessageBoxImage.Error,
                ErrorLocalizer.TechnicalDetails(e.Exception));
        }
        catch { }
        e.Handled = true;

        // REL-30: before the main window exists the app runs with
        // OnExplicitShutdown — swallowing the exception here would leave an
        // invisible process with no window and no way to exit. Finish it.
        if (!_mainWindowReady)
            Shutdown(1);
    }
}
