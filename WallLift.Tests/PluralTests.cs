using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

[Collection(LocalizationCollection.Name)]
public class PluralTests
{
    [Theory]
    [InlineData(1, "1 поток")]
    [InlineData(2, "2 потока")]
    [InlineData(5, "5 потоков")]
    [InlineData(11, "11 потоков")]
    [InlineData(21, "21 поток")]
    public void RussianPluralForms(int count, string expected)
    {
        LocalizationService.Load("ru");
        var text = LocalizationService.Plural(count,
            "common.threads.one", "common.threads.few", "common.threads.many");
        Assert.Equal(expected, text);
    }
}
