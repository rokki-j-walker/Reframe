using System;
using System.Windows;
using WallLift.Services;

namespace WallLift;

public partial class DesignWindow : Window
{
    private readonly string _originalMode;
    private bool _saved;
    private bool _initializing = true;

    public DesignWindow(string currentMode)
    {
        InitializeComponent();
        WindowChromeHelper.Attach(this, fixedSize: true);
        // VIS-29: NoResize dialog - shrink to the monitor's work area so the
        // button row never falls off-screen (1366x768 @200% = 683x360 DIP).
        SourceInitialized += (_, _) => WindowPlacement.FitToWorkArea(this);
        _originalMode = currentMode is "Dark" or "Light" or "System" ? currentMode : "System";

        SystemOption.IsChecked = _originalMode == "System";
        LightOption.IsChecked = _originalMode == "Light";
        DarkOption.IsChecked = _originalMode == "Dark";

        _initializing = false;
        Closing += (_, _) =>
        {
            if (!_saved) ThemeManager.Apply(_originalMode);
        };
    }

    public string SelectedMode { get; private set; } = "System";

    private string CurrentSelection()
    {
        if (DarkOption.IsChecked == true) return "Dark";
        if (LightOption.IsChecked == true) return "Light";
        return "System";
    }

    private void Appearance_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        ThemeManager.Apply(CurrentSelection());
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        SelectedMode = CurrentSelection();
        ThemeManager.Apply(SelectedMode);
        try
        {
            SettingsStorage.SetValue("appearance_mode", SelectedMode);
        }
        catch (Exception ex)
        {
            LogService.Error("Failed to save the appearance mode", ex);
        }
        _saved = true;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (!_saved) ThemeManager.Apply(_originalMode);
        DialogResult = false;
    }
}
