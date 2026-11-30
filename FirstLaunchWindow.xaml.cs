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
