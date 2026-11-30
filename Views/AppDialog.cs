using System.Windows;

namespace WallLift.Views;

public static class AppDialog
{
    public static MessageBoxResult Show(
        Window? owner,
        string message,
        string title,
        MessageBoxButton buttons = MessageBoxButton.OK,
        MessageBoxImage image = MessageBoxImage.None,
        string? details = null)
    {
        var dialog = new MessageDialogWindow(message, title, buttons, image, details);
        if (owner is not null) dialog.Owner = owner;
        dialog.ShowDialog();
        return dialog.Result;
    }
}
