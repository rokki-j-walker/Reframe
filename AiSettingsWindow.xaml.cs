using System;
using System.Windows;
using WallLift.Models;
using WallLift.Services;

namespace WallLift;

public partial class AiSettingsWindow : Window
{
    public AiSettingsWindow(AppSettings settings)
    {
        InitializeComponent();
        WindowChromeHelper.Attach(this, fixedSize: true);
        // VIS-16: 560×580 DIP does not fit on a 1366×768 screen at 150%.
        SourceInitialized += (_, _) => WindowPlacement.FitToWorkArea(this);
        Panel.IsInline = false;
        Panel.LoadSettings(settings);
    }

    public AppSettings Result => Panel.Result;

    private void Panel_Saved(object? sender, EventArgs e)
    {
        DialogResult = true;
    }

    private void Panel_Cancelled(object? sender, EventArgs e)
    {
        DialogResult = false;
    }
}
