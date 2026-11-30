using System.Windows.Controls;
using System.Windows.Input;

namespace WallLift.Controls;

/// <summary>
/// Compact ComboBox used by the app. A click anywhere on the control opens the
/// drop-down, not only on the chevron button.
/// </summary>
public class AppComboBox : ComboBox
{
    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (IsEnabled && !IsDropDownOpen)
        {
            IsDropDownOpen = true;
            e.Handled = true;
            return;
        }

        base.OnPreviewMouseLeftButtonDown(e);
    }
}
