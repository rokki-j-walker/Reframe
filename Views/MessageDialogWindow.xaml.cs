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
