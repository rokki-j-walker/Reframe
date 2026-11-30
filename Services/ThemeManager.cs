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

            if (SystemParameters.HighContrast)
                ApplyHighContrast(app);
        }
        catch (Exception ex)
        {
            LogService.Error("Failed to apply theme", ex);
        }
    }

    private static void ApplyHighContrast(System.Windows.Application app)
    {
        void Set(string key, System.Windows.Media.Brush brush) => app.Resources[key] = brush;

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

    public static void ListenForSystemThemeChanges(Func<string> currentMode)
    {
        try
        {
            SystemEvents.UserPreferenceChanged += (_, args) =>
            {
                if (args.Category is UserPreferenceCategory.General or UserPreferenceCategory.VisualStyle)
                {
                    if (currentMode() == "System")
                    {
                        System.Windows.Application.Current?.Dispatcher.Invoke(() => Apply("System"));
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
