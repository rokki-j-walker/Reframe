using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Markup;

namespace WallLift.Services;

public sealed class LanguageOption
{
    public string Code { get; init; } = "en";
    public string Name { get; init; } = "English";
    public string Display => $"{Name} ({Code})";

    public override string ToString() => Display;
}

public sealed class LocalizationService : INotifyPropertyChanged
{
    public static LocalizationService Instance { get; } = new();

    private readonly Dictionary<string, string> _messages = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, string> BuiltInFallback = new(StringComparer.Ordinal)
    {
        ["app.settings_title"] = "WallLift - Settings",
        ["common.close"] = "Close",
        ["common.cancel"] = "Cancel",
        ["common.error"] = "Error",
    };

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? LanguageChanged;

    public string CurrentLanguage { get; private set; } = "en";
    public string this[string key] => T(key);

    private LocalizationService() { }

    public static string T(string key, params (string Key, object? Value)[] args)
    {
        // LOC-07: workers (ErrorLocalizer) read while the UI may be swapping
        // the pack — the dictionary is guarded by one lock everywhere.
        string text;
        lock (Instance)
        {
            text = Instance._messages.TryGetValue(key, out var value)
                ? value
                : BuiltInFallback.TryGetValue(key, out var fallback)
                    ? fallback
                    : key;
        }

        foreach (var (name, replacement) in args)
            text = text.Replace("{" + name + "}", replacement?.ToString() ?? "", StringComparison.Ordinal);

        return text;
    }

    public static string Plural(int count, string oneKey, string fewKey, string manyKey)
    {
        var abs = Math.Abs(count);
        var mod100 = abs % 100;
        var mod10 = abs % 10;
        var key = mod10 == 1 && mod100 != 11
            ? oneKey
            : mod10 is >= 2 and <= 4 && (mod100 < 12 || mod100 > 14)
                ? fewKey
                : manyKey;
        return T(key, ("count", count));
    }

    public static void Load(string languageCode)
    {
        var code = string.IsNullOrWhiteSpace(languageCode) ? "en" : languageCode.Trim();
        var messages = ReadFile(code);
        if (messages is null)
        {
            code = "en";
            messages = ReadFile("en") ?? new Dictionary<string, string>(BuiltInFallback);
        }

        // LOC-07: swap the pack under the same lock T()/IsKnownMessage use —
        // a language switch during processing must not race the workers.
        lock (Instance)
        {
            Instance._messages.Clear();
            foreach (var (key, value) in messages)
                Instance._messages[key] = value;

            Instance.CurrentLanguage = code;
        }

        Instance.PropertyChanged?.Invoke(Instance, new PropertyChangedEventArgs("Item[]"));
        Instance.PropertyChanged?.Invoke(Instance, new PropertyChangedEventArgs(nameof(CurrentLanguage)));
        Instance.LanguageChanged?.Invoke();
    }

    public static List<LanguageOption> ListLanguages()
    {
        var result = new List<LanguageOption>();
        try
        {
            if (!Directory.Exists(LangDir)) return result;
            foreach (var path in Directory.GetFiles(LangDir, "*.json"))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(path));
                    var root = doc.RootElement;
                    var code = root.TryGetProperty("language.code", out var c)
                        ? c.GetString() ?? Path.GetFileNameWithoutExtension(path)
                        : Path.GetFileNameWithoutExtension(path);
                    var name = root.TryGetProperty("language.name", out var n)
                        ? n.GetString() ?? code
                        : code;
                    result.Add(new LanguageOption { Code = code, Name = name });
                }
                catch (Exception ex)
                {
                    LogService.Error($"Failed to read language file {path}", ex);
                }
            }
        }
        catch (Exception ex)
        {
            LogService.Error("Failed to enumerate language files", ex);
        }

        return result
            .GroupBy(x => x.Code, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static string LangDir => Path.Combine(AppContext.BaseDirectory, "lang");

    /// <summary>
    /// True when <paramref name="text"/> is a message produced by WallLift's
    /// own localization for the current language (LOC-03). Used to tell an
    /// already-localized exception message apart from a raw framework one.
    /// </summary>
    public static bool IsKnownMessage(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        lock (Instance)
        {
            foreach (var value in Instance._messages.Values)
                if (string.Equals(value, text, StringComparison.Ordinal)) return true;
            foreach (var value in BuiltInFallback.Values)
                if (string.Equals(value, text, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    private static Dictionary<string, string>? ReadFile(string code)
    {
        try
        {
            var path = Path.Combine(LangDir, code + ".json");
            if (!File.Exists(path)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var property in doc.RootElement.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.String)
                    result[property.Name] = property.Value.GetString() ?? "";
            }
            return result;
        }
        catch (Exception ex)
        {
            LogService.Error($"Failed to load language pack {code}", ex);
            return null;
        }
    }
}

/// <summary>
/// XAML markup extension that binds a text property to the live localization
/// indexer, so every label updates immediately when the language changes.
/// </summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class LocExtension : MarkupExtension
{
    public LocExtension() { }
    public LocExtension(string key) => Key = key;

    public string Key { get; set; } = "";

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new System.Windows.Data.Binding($"[{Key}]")
        {
            Source = LocalizationService.Instance,
            Mode = System.Windows.Data.BindingMode.OneWay,
        };
        return binding.ProvideValue(serviceProvider);
    }
}
