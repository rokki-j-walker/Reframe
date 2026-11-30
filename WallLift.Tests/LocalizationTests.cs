using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

public class LocalizationTests
{
    private static Dictionary<string, string> Load(string code)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "lang", code + ".json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.EnumerateObject()
            .Where(p => p.Value.ValueKind == JsonValueKind.String)
            .ToDictionary(p => p.Name, p => p.Value.GetString() ?? "", StringComparer.Ordinal);
    }

    [Fact]
    public void EnglishAndRussianHaveSameKeys()
    {
        var en = Load("en");
        var ru = Load("ru");
        Assert.Equal(en.Keys.OrderBy(x => x), ru.Keys.OrderBy(x => x));
        Assert.All(en, pair => Assert.False(string.IsNullOrWhiteSpace(pair.Value), pair.Key));
        Assert.All(ru, pair => Assert.False(string.IsNullOrWhiteSpace(pair.Value), pair.Key));
    }

    [Fact]
    public void PlaceholdersMatch()
    {
        var en = Load("en");
        var ru = Load("ru");
        foreach (var pair in en)
        {
            var enPlaceholders = Placeholders(pair.Value);
            var ruPlaceholders = Placeholders(ru[pair.Key]);
            Assert.Equal(enPlaceholders, ruPlaceholders);
        }
    }

    [Fact]
    public void MissingLanguageFallsBackToEnglish()
    {
        LocalizationService.Load("__missing__");
        Assert.Equal("en", LocalizationService.Instance.CurrentLanguage);
        Assert.False(string.IsNullOrWhiteSpace(LocalizationService.T("common.close")));
    }

    private static string[] Placeholders(string value)
        => Regex.Matches(value, @"\{([a-zA-Z0-9_]+)\}")
            .Select(m => m.Groups[1].Value)
            .OrderBy(x => x)
            .ToArray();
}
