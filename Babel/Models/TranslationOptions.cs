namespace Babel.Models;

public enum TranslationTone
{
    Casual = 0,
    Friendly = 1,
    Polite = 2,
    Raid = 3,
    Literal = 4,
}

public sealed record ToneOption(
    TranslationTone Tone,
    string Label,
    string Tooltip);

public sealed record SourceLanguageOption(
    string Id,
    string Name,
    string ShortTag,
    string Group);

public sealed record TargetLanguageOption(
    string Value,
    string Label,
    string ShortTag);

public sealed record SendChannelOption(
    string Command,
    string Label);

public static class TranslationOptions
{
    public static readonly IReadOnlyList<ToneOption> Tones =
    [
        new(TranslationTone.Casual, "Casual (in-game)", "Close to the original meaning, just relaxed everyday chat wording."),
        new(TranslationTone.Friendly, "Friendly", "Close to the original meaning, just warm and natural instead of clinical."),
        new(TranslationTone.Polite, "Polite / Keigo", "Close to the original meaning, phrased politely (good for JP PF or tells)."),
        new(TranslationTone.Raid, "Raid shorthand", "Close to the original meaning using short callout terms (tb, mit, kb, spread, stack)."),
        new(TranslationTone.Literal, "Direct / Literal", "Closest word-for-word translation."),
    ];

    public static readonly IReadOnlyList<SourceLanguageOption> SourceLanguages =
    [
        // East Asian
        new("ja", "Japanese", "JP", "East Asian"),
        new("zh-hans", "Chinese (Simplified)", "CN-S", "East Asian"),
        new("zh-hant", "Chinese (Traditional)", "CN-T", "East Asian"),
        new("ko", "Korean", "KR", "East Asian"),

        // European
        new("en", "English", "EN", "European"),
        new("fr", "French", "FR", "European"),
        new("de", "German", "DE", "European"),
        new("es", "Spanish", "ES", "European"),
        new("pt", "Portuguese", "PT", "European"),
        new("it", "Italian", "IT", "European"),
        new("ru", "Russian", "RU", "European"),
        new("pl", "Polish", "PL", "European"),
        new("nl", "Dutch", "NL", "European"),

        // SEA & Other
        new("th", "Thai", "TH", "SEA & Other"),
        new("vi", "Vietnamese", "VI", "SEA & Other"),
        new("id", "Indonesian / Malay", "ID", "SEA & Other"),
        new("tl", "Tagalog / Filipino", "TL", "SEA & Other"),
        new("other", "Other non-Latin", "Other", "SEA & Other"),
    ];

    public static readonly IReadOnlyList<TargetLanguageOption> TargetLanguages =
    [
        new("English", "English", "EN"),
        new("Japanese", "Japanese", "JP"),
        new("Chinese (Simplified)", "Chinese (Simplified)", "CN-S"),
        new("Chinese (Traditional)", "Chinese (Traditional)", "CN-T"),
        new("Korean", "Korean", "KR"),
        new("German", "German", "DE"),
        new("French", "French", "FR"),
        new("Spanish", "Spanish", "ES"),
        new("Portuguese", "Portuguese", "PT"),
        new("Italian", "Italian", "IT"),
        new("Russian", "Russian", "RU"),
        new("Indonesian", "Indonesian", "ID"),
        new("Thai", "Thai", "TH"),
        new("Vietnamese", "Vietnamese", "VI"),
    ];

    public static readonly IReadOnlyList<SendChannelOption> SendChannels =
    [
        new("/p", "Party (/p)"),
        new("/s", "Say (/s)"),
        new("/fc", "FC (/fc)"),
        new("/a", "Alliance (/a)"),
        new("/y", "Yell (/y)"),
        new("/sh", "Shout (/sh)"),
        new("/r", "Reply (/r)"),
        new("/cwl1", "CWLS 1"),
        new("/cwl2", "CWLS 2"),
        new("/cwl3", "CWLS 3"),
        new("/cwl4", "CWLS 4"),
        new("/cwl5", "CWLS 5"),
        new("/cwl6", "CWLS 6"),
        new("/cwl7", "CWLS 7"),
        new("/cwl8", "CWLS 8"),
        new("/l1", "LS 1"),
        new("/l2", "LS 2"),
        new("/l3", "LS 3"),
        new("/l4", "LS 4"),
        new("/l5", "LS 5"),
        new("/l6", "LS 6"),
        new("/l7", "LS 7"),
        new("/l8", "LS 8"),
        new("", "Plain text"),
    ];

    public static readonly string[] DefaultForeignLanguages =
    [
        "ja", "zh-hans", "zh-hant", "ko",
        "fr", "de", "es", "pt", "it", "ru", "pl", "nl",
        "th", "vi", "id", "tl", "other",
    ];

    public static readonly string[] CjkLanguages = ["ja", "zh-hans", "zh-hant", "ko"];

    public static readonly string[] EuropeanLanguages = ["fr", "de", "es", "pt", "it", "ru", "pl", "nl"];

    public static readonly string[] NonAsciiLanguages =
    [
        "ja", "zh-hans", "zh-hant", "ko", "ru", "th", "vi", "pl", "fr", "de", "es", "pt", "it", "other",
    ];

    public static ToneOption GetTone(TranslationTone tone)
        => Tones.FirstOrDefault(t => t.Tone == tone) ?? Tones[0];

    public static string NormalizeTargetCode(string targetLanguage)
    {
        if (string.IsNullOrWhiteSpace(targetLanguage))
            return "en";
        var t = targetLanguage.Trim().ToLowerInvariant();
        if (t is "english" or "en") return "en";
        if (t is "japanese" or "jp" or "ja") return "ja";
        if (t.Contains("simplified") || t.Contains("简体") || t.Contains("簡體") || t is "zh-hans" or "zh-cn" or "cn-s") return "zh-hans";
        if (t.Contains("traditional") || t.Contains("繁体") || t.Contains("繁體") || t.Contains("正體") || t is "zh-hant" or "zh-tw" or "zh-hk" or "zh-mo" or "cn-t") return "zh-hant";
        if (t.Contains("chinese") || t is "zh" or "cn") return "zh-hans";
        if (t is "korean" or "kr" or "ko") return "ko";
        if (t is "french" or "fr") return "fr";
        if (t is "german" or "de") return "de";
        if (t is "spanish" or "es") return "es";
        if (t is "portuguese" or "pt") return "pt";
        if (t is "italian" or "it") return "it";
        if (t is "russian" or "ru") return "ru";
        if (t is "polish" or "pl") return "pl";
        if (t is "dutch" or "nl") return "nl";
        if (t is "thai" or "th") return "th";
        if (t is "vietnamese" or "vi") return "vi";
        if (t is "indonesian" or "malay" or "id") return "id";
        if (t is "tagalog" or "filipino" or "tl") return "tl";
        return t;
    }

    public static string FormatSelectedSummary(IReadOnlyCollection<string> selectedIds)
    {
        if (selectedIds.Count == 0)
            return "None";
        if (selectedIds.Count == SourceLanguages.Count)
            return "All languages";

        var tags = SourceLanguages
            .Where(l => selectedIds.Contains(l.Id))
            .Select(l => l.ShortTag)
            .ToList();

        if (tags.Count <= 4)
            return string.Join(", ", tags);
        return $"{string.Join(", ", tags.Take(3))} (+{tags.Count - 3})";
    }
}
