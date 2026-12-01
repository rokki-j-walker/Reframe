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

        _singleInstanceMutex = new Mutex(true, SingleInstanceService.MutexName, out var createdNew);
        if (!createdNew)
        {
            try
            {
                Task.Run(() => SingleInstanceService.NotifyExistingAsync(e.Args, CancellationToken.None))
                    .GetAwaiter().GetResult();
            }
            catch { }
            Shutdown();
            return;
        }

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

        _pipeCts = new CancellationTokenSource();
        _ = SingleInstanceService.RunServerAsync(args =>
        {
            Dispatcher.Invoke(() =>
            {
                if (MainWindow is MainWindow main)
                    main.ApplyExternalArguments(args);
            });
        }, _pipeCts.Token);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _pipeCts?.Cancel();
        _pipeCts?.Dispose();
        try { _singleInstanceMutex?.ReleaseMutex(); } catch { }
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
    }
}
