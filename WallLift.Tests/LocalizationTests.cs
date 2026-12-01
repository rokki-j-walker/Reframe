using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

[Collection(LocalizationCollection.Name)]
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

    [Fact]
    public void RussianUiHasNoTechnicalOkErrorPrefixes()
    {
        var ru = Load("ru");
        foreach (var pair in ru)
        {
            Assert.DoesNotContain("OK:", pair.Value);
            Assert.DoesNotContain("ERROR:", pair.Value);
        }
    }

    [Fact]
    public void AssetAndErrorKeysExistInBothLanguages()
    {
        var en = Load("en");
        var ru = Load("ru");
        string[] required =
        {
            "common.error_unexpected", "common.network_error",
            "update.check_failed", "update.error.empty", "update.error.incomplete",
            "assets.check.realesrgan_exe_ok", "assets.check.realesrgan_exe_missing",
            "assets.check.clip_ok", "assets.check.style_version_mismatch",
            "assets.error.verify_failed", "assets.error.download_empty",
            "assets.error.archive_corrupt", "assets.error.archive_unsafe",
        };
        foreach (var key in required)
        {
            Assert.True(en.ContainsKey(key), "missing in en: " + key);
            Assert.True(ru.ContainsKey(key), "missing in ru: " + key);
        }
    }

    [Fact]
    public void UserMessageExceptionRendersLocalized()
    {
        LocalizationService.Load("ru");
        var ex = new UserMessageException("assets.error.download_empty");
        Assert.Equal(LocalizationService.T("assets.error.download_empty"), ex.LocalizedMessage);
        LocalizationService.Load("en");
    }

    private static string[] Placeholders(string value)
        => Regex.Matches(value, @"\{([a-zA-Z0-9_]+)\}")
            .Select(m => m.Groups[1].Value)
            .OrderBy(x => x)
            .ToArray();
}
