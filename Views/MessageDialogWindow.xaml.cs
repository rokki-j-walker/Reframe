using System;
using System.Windows;
using System.Windows.Controls;
using MaterialDesignThemes.Wpf;
using WallLift.Models;
using WallLift.Services;

namespace WallLift.Views;

public partial class MessageDialogWindow : Window
{
    public MessageDialogWindow(
        string message,
        string title,
        MessageBoxButton buttons,
        MessageBoxImage image,
        string? details)
    {
        InitializeComponent();
        WindowChromeHelper.Attach(this, fixedSize: true, lockMaxSize: false);
        // VIS-16: bound the scrollable body so the dialog (SizeToContent=Height)
        // never grows taller than the monitor's work area at 150%.
        SourceInitialized += (_, _) => ApplyBodyHeightLimit();
        Loaded += (_, _) => ApplyBodyHeightLimit();

        CloseButton.ToolTip = LocalizationService.T("common.close");
        System.Windows.Automation.AutomationProperties.SetName(CloseButton, LocalizationService.T("common.close"));

        Title = title;
        DialogTitle.Text = title;
        MessageText.Text = message;

        if (!string.IsNullOrWhiteSpace(details))
        {
            DetailsBorder.Visibility = Visibility.Visible;
            DetailsText.Text = details.Trim();
        }

        ConfigureIcon(image);
        BuildButtons(buttons);
    }

    public MessageBoxResult Result { get; private set; } = MessageBoxResult.OK;

    /// <summary>
    /// VIS-16: the dialog sizes to content, so a long Verify report could grow
    /// taller than the monitor. Cap the scrollable body to the work area minus
    /// the fixed title bar and button row.
    /// </summary>
    private void ApplyBodyHeightLimit()
    {
        try
        {
            var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero) return;

            var work = WindowPlacement.GetWorkAreaDip(handle);
            if (work.Height <= 0) return;

            const double margin = 12;
            const double titleBar = 40;
            var buttons = Math.Max(40, ButtonsPanel.ActualHeight) + 28; // margins 12+16
            var bodyMax = work.Height - margin - titleBar - buttons;

            if (bodyMax >= 160)
            {
                BodyScroll.MaxHeight = bodyMax;
                MaxHeight = work.Height - margin;
            }
        }
        catch (Exception ex)
        {
            LogService.Error("Failed to limit the dialog height to the work area", ex);
        }
    }

    private void ConfigureIcon(MessageBoxImage image)
    {
        switch (image)
        {
            case MessageBoxImage.Error:
                DialogIcon.Kind = PackIconKind.ErrorOutline;
                DialogIcon.Foreground = (System.Windows.Media.Brush)FindResource("AppErrorBrush");
                break;
            case MessageBoxImage.Warning:
                DialogIcon.Kind = PackIconKind.AlertOutline;
                DialogIcon.Foreground = (System.Windows.Media.Brush)FindResource("AppWarningBrush");
                break;
            case MessageBoxImage.Question:
                DialogIcon.Kind = PackIconKind.HelpCircleOutline;
                DialogIcon.Foreground = (System.Windows.Media.Brush)FindResource("AppPrimaryBrush");
                break;
            case MessageBoxImage.Information:
                DialogIcon.Kind = PackIconKind.InformationOutline;
                DialogIcon.Foreground = (System.Windows.Media.Brush)FindResource("AppPrimaryBrush");
                break;
            default:
                DialogIcon.Kind = PackIconKind.InformationOutline;
                break;
        }
    }

    private void BuildButtons(MessageBoxButton buttons)
    {
        switch (buttons)
        {
            case MessageBoxButton.OKCancel:
                AddButton("common.cancel", MessageBoxResult.Cancel, primary: false, isDefault: false);
                AddButton("common.ok", MessageBoxResult.OK, primary: true, isDefault: true);
                break;
            case MessageBoxButton.YesNoCancel:
                AddButton("common.cancel", MessageBoxResult.Cancel, primary: false, isDefault: false);
                AddButton("common.no", MessageBoxResult.No, primary: false, isDefault: false);
                AddButton("common.yes", MessageBoxResult.Yes, primary: true, isDefault: true);
                break;
            case MessageBoxButton.YesNo:
                AddButton("common.no", MessageBoxResult.No, primary: false, isDefault: false);
                AddButton("common.yes", MessageBoxResult.Yes, primary: true, isDefault: true);
                break;
            default:
                AddButton("common.ok", MessageBoxResult.OK, primary: true, isDefault: true);
                break;
        }

        if (ButtonsPanel.Children.Count > 0 && ButtonsPanel.Children[0] is Button first)
            first.IsCancel = true;
    }

    private void AddButton(string key, MessageBoxResult result, bool primary, bool isDefault)
    {
        var button = new Button
        {
            Content = LocalizationService.T(key),
            Style = (Style)FindResource(primary ? "PrimaryButton" : "SecondaryButton"),
            Margin = new Thickness(8, 0, 0, 0),
            MinWidth = 96,
            IsDefault = isDefault,
        };
        button.Click += (_, _) =>
        {
            Result = result;
            DialogResult = true;
        };
        ButtonsPanel.Children.Add(button);
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Result = MessageDialogDefaultResult();
        DialogResult = false;
    }

    private MessageBoxResult MessageDialogDefaultResult()
    {
        // Closing the window is equivalent to the least destructive choice.
        if (ButtonsPanel.Children.Count == 1) return MessageBoxResult.OK;
        var text = (ButtonsPanel.Children[0] as Button)?.Content?.ToString() ?? "";
        if (text == LocalizationService.T("common.no")) return MessageBoxResult.No;
        return MessageBoxResult.Cancel;
    }
}
