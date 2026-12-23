using System.Collections.Generic;
using System.Globalization;

namespace UniversalHost.Localization;

public static partial class LanguageCatalog
{
    private sealed record Selection(string Language, string Fallback, IReadOnlyDictionary<string, string> Text);
    private static volatile Selection? _selection;

    public static string Language => _selection?.Language ?? "en-US";
    public static IReadOnlyDictionary<string, string> Current => _selection?.Text ?? English;

    public static void Select(string? preference, CultureInfo system)
    {
        string fallback = system.TwoLetterISOLanguageName == "zh" ? "zh-CN" : "en-US";
        string language = preference is "zh-CN" or "en-US" ? preference : fallback;
        if (_selection is { } current && current.Language == language && current.Fallback == fallback) return;
        var selected = language == "zh-CN" ? Chinese : English;
        var systemText = fallback == "zh-CN" ? Chinese : English;

        // Resolve missing entries once per switch, including an explicit English selection on a Chinese system.
        var text = new Dictionary<string, string>(English);
        foreach (var pair in systemText) text[pair.Key] = pair.Value;
        foreach (var pair in selected) text[pair.Key] = pair.Value;
        _selection = new(language, fallback, text.AsReadOnly());
    }
}
