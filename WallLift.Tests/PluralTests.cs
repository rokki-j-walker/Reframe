using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

[Collection(LocalizationCollection.Name)]
public class PluralTests
{
    [Theory]
    [InlineData(1, "1 файл выбран")]
    [InlineData(2, "2 файла выбрано")]
    [InlineData(5, "5 файлов выбрано")]
    [InlineData(11, "11 файлов выбрано")]
    [InlineData(21, "21 файл выбран")]
    public void RussianPluralForms(int count, string expected)
    {
        // LOC-10: Plural is wired into MainWindow.RefreshFilesCount with the
        // settings.folder.files_* keys (the old common.threads.* pair was
        // never shown anywhere and has been removed).
        LocalizationService.Load("ru");
        var text = LocalizationService.Plural(count,
            "settings.folder.files_one", "settings.folder.files_few", "settings.folder.files_many");
        Assert.Equal(expected, text);
    }
}
