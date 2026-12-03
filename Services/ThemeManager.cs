using System;
using System.Linq;
using System.Windows;
using MaterialDesignThemes.Wpf;
using Microsoft.Win32;

namespace WallLift.Services;

public static class ThemeManager
{
    public static string CurrentMode { get; private set; } = "System";
    public static string ActualMode { get; private set; } = "Light";

    /// <summary>
    /// Keys written into Application.Resources by <see cref="ApplyHighContrast"/>.
    /// They sit above the merged palettes, so they must be removed again when
    /// high contrast is off (VIS-21). Only touched on the UI thread.
    /// </summary>
    private static readonly HashSet<string> AppliedHighContrastKeys = new(StringComparer.Ordinal);

    public static string ResolveActual(string mode)
    {
        if (string.Equals(mode, "Dark", StringComparison.OrdinalIgnoreCase)) return "Dark";
        if (string.Equals(mode, "Light", StringComparison.OrdinalIgnoreCase)) return "Light";

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var value = key?.GetValue("AppsUseLightTheme");
            if (value is int i) return i == 0 ? "Dark" : "Light";
        }
        catch (Exception ex)
        {
            LogService.Error("Failed to read the Windows theme", ex);
        }
        return "Light";
    }

    public static void Apply(string mode)
    {
        var actual = ResolveActual(mode);
        CurrentMode = mode is "Dark" or "Light" or "System" ? mode : "System";
        ActualMode = actual;

        try
        {
            var paletteHelper = new PaletteHelper();
            var theme = paletteHelper.GetTheme();
            theme.SetBaseTheme(actual == "Dark" ? BaseTheme.Dark : BaseTheme.Light);
            paletteHelper.SetTheme(theme);

            var app = System.Windows.Application.Current;
            if (app is null) return;

            var dictionaries = app.Resources.MergedDictionaries;
            var oldPalettes = dictionaries
                .Where(d => d.Source is not null &&
                            (d.Source.OriginalString.Contains("DarkTheme.xaml", StringComparison.OrdinalIgnoreCase) ||
                             d.Source.OriginalString.Contains("LightTheme.xaml", StringComparison.OrdinalIgnoreCase)))
                .ToList();
            foreach (var dictionary in oldPalettes)
                dictionaries.Remove(dictionary);

            var uri = actual == "Dark" ? "Themes/DarkTheme.xaml" : "Themes/LightTheme.xaml";
            dictionaries.Add(new ResourceDictionary { Source = new Uri(uri, UriKind.Relative) });

            // VIS-21: high contrast overrides the palette — apply it whenever
            // the OS is in HC, and roll the overrides back when it is not, so
            // Light/Dark/System all converge to the correct brushes without
            // a restart.
            if (SystemParameters.HighContrast)
                ApplyHighContrast(app);
            else
                RemoveHighContrast(app);
        }
        catch (Exception ex)
        {
            LogService.Error("Failed to apply theme", ex);
        }
    }

    private static void ApplyHighContrast(System.Windows.Application app)
    {
        void Set(string key, System.Windows.Media.Brush brush)
        {
            app.Resources[key] = brush;
            AppliedHighContrastKeys.Add(key);
        }

        Set("AppWindowBackgroundBrush", SystemColors.WindowBrush);
        Set("AppSurfaceBrush", SystemColors.WindowBrush);
        Set("AppSurfaceAltBrush", SystemColors.ControlBrush);
        Set("AppTitleBarBrush", SystemColors.WindowBrush);
        Set("AppInputBrush", SystemColors.WindowBrush);
        Set("AppOnSurfaceBrush", SystemColors.WindowTextBrush);
        Set("AppOnSurfaceVariantBrush", SystemColors.GrayTextBrush);
        Set("AppOutlineBrush", SystemColors.ControlDarkBrush);
        Set("AppOutlineStrongBrush", SystemColors.ControlDarkDarkBrush);
        Set("AppHoverBrush", SystemColors.HighlightBrush);
        Set("AppPressedBrush", SystemColors.HighlightBrush);
        Set("AppSelectionBrush", SystemColors.HighlightBrush);
        Set("AppPrimaryBrush", SystemColors.HighlightBrush);
        Set("AppErrorBrush", SystemColors.WindowTextBrush);
        Set("AppSuccessBrush", SystemColors.WindowTextBrush);
        Set("AppWarningBrush", SystemColors.WindowTextBrush);
        Set("AppDisabledBrush", SystemColors.GrayTextBrush);

        Set("MaterialDesign.Brush.Background", SystemColors.WindowBrush);
        Set("MaterialDesign.Brush.Foreground", SystemColors.WindowTextBrush);
        Set("MaterialDesign.Brush.ForegroundLight", SystemColors.GrayTextBrush);
        Set("MaterialDesign.Brush.Card.Background", SystemColors.WindowBrush);
        Set("MaterialDesign.Brush.Card.Border", SystemColors.ControlDarkBrush);
        Set("MaterialDesign.Brush.TextBox.OutlineBorder", SystemColors.ControlDarkBrush);
        Set("MaterialDesign.Brush.ComboBox.OutlineBorder", SystemColors.ControlDarkBrush);
        Set("MaterialDesign.Brush.ToolTip.Background", SystemColors.InfoBrush);
    }

    /// <summary>Rolls back every key written by <see cref="ApplyHighContrast"/> (VIS-21).</summary>
    private static void RemoveHighContrast(System.Windows.Application app)
    {
        if (AppliedHighContrastKeys.Count == 0) return;
        foreach (var key in AppliedHighContrastKeys)
            app.Resources.Remove(key);
        AppliedHighContrastKeys.Clear();
    }

    public static void ListenForSystemThemeChanges(Func<string> currentMode)
    {
        try
        {
            SystemEvents.UserPreferenceChanged += (_, args) =>
            {
                if (args.Category is UserPreferenceCategory.General or UserPreferenceCategory.VisualStyle)
                {
                    // VIS-21: HC transitions matter in *every* appearance mode
                    // (entering HC with Light/Dark selected, or leaving it in
                    // System mode), so the palette is re-evaluated always.
                    // REL-29: the handler runs on a SystemEvents thread during
                    // app shutdown — never let it throw, and skip the work
                    // once the dispatcher is going down.
                    try
                    {
                        var app = System.Windows.Application.Current;
                        if (app is null || app.Dispatcher.HasShutdownStarted ||
                            app.Dispatcher.HasShutdownFinished)
                            return;

                        var mode = currentMode();
                        app.Dispatcher.BeginInvoke(new Action(() => Apply(mode)));
                    }
                    catch (Exception ex)
                    {
                        LogService.Error("Failed to react to a system theme change", ex);
                    }
                }
            };
        }
        catch (Exception ex)
        {
            LogService.Error("Failed to listen for system theme changes", ex);
        }
    }
}
