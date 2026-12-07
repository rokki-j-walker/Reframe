using System.Linq;
using System.Windows;
using WallLift.Services;

namespace WallLift;

public partial class FirstLaunchWindow : Window
{
    public FirstLaunchWindow()
    {
        InitializeComponent();
        WindowChromeHelper.Attach(this, fixedSize: true);
        // VIS-29: NoResize dialog - shrink to the monitor's work area so the
        // language list and the Continue button stay visible.
        SourceInitialized += (_, _) => WindowPlacement.FitToWorkArea(this);
        // VIS-19: CenterScreen anchors to the primary monitor deliberately -
        // MainWindow has no saved position yet, so primary is the predictable
        // choice. In test mode the window is moved to the secondary screen.
        WindowPlacement.ApplyTestScreenIfRequested(this);
        var languages = LocalizationService.ListLanguages();
        LanguageCombo.ItemsSource = languages;
        LanguageCombo.SelectedItem =
            languages.FirstOrDefault(x => x.Code == LocalizationService.Instance.CurrentLanguage)
            ?? languages.FirstOrDefault();
    }

    public string SelectedLanguage { get; private set; } = "en";

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (LanguageCombo.SelectedItem is LanguageOption option)
            SelectedLanguage = option.Code;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
